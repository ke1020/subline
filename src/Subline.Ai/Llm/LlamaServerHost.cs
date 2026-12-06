using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Subline.Core;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Llm;

/// <summary>一个已就绪的本地 llama-server 会话。</summary>
public sealed record LocalLlmSession(string BaseUrl, string ModelPath, string ModelName);

public interface ILocalLlmHost : IDisposable
{
    /// <summary>确保目标模型的服务已启动；模型或推理设备变化时自动重启。</summary>
    Task<LocalLlmSession> EnsureAsync(string executablePath, LocalTranslateModel model, bool useGpu,
        IDebugTrace? trace, CancellationToken cancellationToken);

    /// <summary>按 OpenAI Chat Completions 语义提交一次对话请求。</summary>
    Task<LlmResponse> CompleteAsync(LocalLlmSession session, LlmRequest request,
        CancellationToken cancellationToken);

    Task StopAsync(IDebugTrace? trace);

    /// <summary>最近一次启动服务用的命令行（调试日志用）；尚未启动过为 null。</summary>
    string? LastCommandLine { get; }

    /// <summary>引擎最近的输出尾部（启动失败时最有用）。</summary>
    string? LastEngineOutput { get; }
}

/// <summary>
/// llama.cpp <c>llama-server</c> 的进程宿主：常驻加载一个 GGUF，通过
/// <c>POST /v1/chat/completions</c> 提供 OpenAI 兼容的本地推理接口。
/// 同一时刻只保留一个会话；切换模型或推理设备时终止旧进程。
/// </summary>
public sealed class LlamaServerHost : ILocalLlmHost
{
    /// <summary>
    /// 上下文长度：字幕按 4000 字符分批，翻译后长度可能接近原文，16k 才留得住输入 + 输出；
    /// 1.8B 模型的 KV cache 在这个长度上约 1 GB，端侧可接受。
    /// </summary>
    private const int ContextSize = 16384;

    private static readonly TimeSpan StartupTimeout = TimeSpan.FromMinutes(3);

    private readonly IHttpClientFactory _httpFactory;
    private readonly LlmOptions _options;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<string> _outputTail = new(64);

    private Process? _process;
    private LocalLlmSession? _session;
    private string? _sessionKey;
    private bool _disposed;

    public LlamaServerHost(IHttpClientFactory httpFactory, LlmOptions options)
    {
        _httpFactory = httpFactory;
        _options = options;
    }

    public string? LastCommandLine { get; private set; }

    public string? LastEngineOutput
    {
        get
        {
            lock (_outputTail)
            {
                return _outputTail.Count == 0
                    ? null
                    : string.Join(" / ", _outputTail.TakeLast(20));
            }
        }
    }

    public async Task<LocalLlmSession> EnsureAsync(string executablePath, LocalTranslateModel model, bool useGpu,
        IDebugTrace? trace, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            throw new FileNotFoundException("未找到 llama-server 可执行文件。", executablePath);
        }

        if (!File.Exists(model.ModelPath))
        {
            throw new FileNotFoundException("未找到本地翻译模型文件。", model.ModelPath);
        }

        var key = $"{executablePath}|{model.ModelPath}|{(useGpu ? "gpu" : "cpu")}";

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_session is not null
                && _process is { HasExited: false }
                && string.Equals(_sessionKey, key, StringComparison.OrdinalIgnoreCase))
            {
                return _session;
            }

            StopServer(trace);

            var port = GetFreePort();
            var baseUrl = $"http://127.0.0.1:{port}";

            var arguments = new List<string>
            {
                "-m", model.ModelPath,
                "--host", "127.0.0.1",
                "--port", port.ToString(CultureInfo.InvariantCulture),
                // 用 GGUF 内嵌的 Jinja 模板渲染对话：Hy-MT2 这类翻译模型依赖它。
                "--jinja",
                "-c", ContextSize.ToString(CultureInfo.InvariantCulture),
                "-t", Math.Max(2, Environment.ProcessorCount / 2).ToString(CultureInfo.InvariantCulture),
                // 字幕是逐批串行请求，多 slot 只会翻倍占用 KV cache。
                "-np", "1",
                // CPU 构建传 0 即无 GPU 层；vulkan / metal 构建按需全部卸载到显存。
                "-ngl", useGpu ? "99" : "0"
            };

            var commandLine = executablePath + " " + string.Join(' ', arguments.Select(Quote));
            LastCommandLine = commandLine;
            trace?.Section("本地翻译引擎");
            trace?.Write($"command: {commandLine}");

            var startInfo = new ProcessStartInfo(executablePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8
            };

            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            lock (_outputTail)
            {
                _outputTail.Clear();
            }

            // 上次崩溃遗留的进程仍占着端口与显存，先按 PID 文件清理。
            CleanupOrphan(trace);

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, args) => CaptureLine(args.Data, trace);
            process.ErrorDataReceived += (_, args) => CaptureLine(args.Data, trace);

            var stopwatch = Stopwatch.StartNew();
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            trace?.Write($"server 启动中，等待模型就绪（最多 {StartupTimeout.TotalSeconds:0}s）…");

            var client = _httpFactory.CreateClient(nameof(LlamaServerHost));
            var healthy = await WaitHealthyAsync(client, baseUrl, process, cancellationToken).ConfigureAwait(false);
            if (!healthy)
            {
                var tail = OutputTail(3);
                StopProcess(process);
                _process = null;
                _session = null;

                cancellationToken.ThrowIfCancellationRequested();

                var detail = string.IsNullOrWhiteSpace(tail) ? "服务未在超时内就绪。" : tail;
                throw new InvalidOperationException($"本地翻译引擎启动失败：{detail}");
            }

            stopwatch.Stop();
            trace?.Write($"server 就绪：{baseUrl}（{stopwatch.Elapsed.TotalSeconds:0.0}s）");

            _process = process;
            _session = new LocalLlmSession(baseUrl, model.ModelPath, model.Name);
            _sessionKey = key;
            process.Exited += (_, _) => HandleProcessExit(process);
            WritePidFile(process.Id, executablePath);
            return _session;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<LlmResponse> CompleteAsync(LocalLlmSession session, LlmRequest request,
        CancellationToken cancellationToken)
    {
        var messages = new List<Dictionary<string, string>>();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messages.Add(new Dictionary<string, string>
            {
                ["role"] = "system",
                ["content"] = request.SystemPrompt
            });
        }

        messages.Add(new Dictionary<string, string>
        {
            ["role"] = "user",
            ["content"] = request.UserPrompt
        });

        var body = new Dictionary<string, object?>
        {
            ["model"] = "local",
            ["temperature"] = request.Temperature ?? _options.Temperature,
            ["messages"] = messages,
            ["stream"] = false
        };

        if (request.JsonMode)
        {
            body["response_format"] = new Dictionary<string, string> { ["type"] = "json_object" };
        }

        using var message = new HttpRequestMessage(HttpMethod.Post, session.BaseUrl + "/v1/chat/completions")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };

        var client = _httpFactory.CreateClient(nameof(LlamaServerHost));
        using var response = await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
        var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                $"本地翻译模型返回 {(int)response.StatusCode}：{Truncate(json)}");
        }

        return ParseResponse(json);
    }

    public async Task StopAsync(IDebugTrace? trace)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            StopServer(trace);
        }
        finally
        {
            _gate.Release();
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        StopServer(trace: null);
        _gate.Dispose();
    }

    private void StopServer(IDebugTrace? trace)
    {
        var process = _process;
        _process = null;
        _session = null;
        _sessionKey = null;
        DeletePidFile();

        if (process is null)
        {
            return;
        }

        trace?.Write("停止本地翻译引擎");
        StopProcess(process);
    }

    private void HandleProcessExit(Process process)
    {
        if (!ReferenceEquals(_process, process))
        {
            return;
        }

        _process = null;
        _session = null;
        _sessionKey = null;
        DeletePidFile();

        try
        {
            process.Dispose();
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
        }
    }

    private static void StopProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException
                                       or System.ComponentModel.Win32Exception)
        {
        }
        finally
        {
            process.Dispose();
        }
    }

    /// <summary>PID 文件位置：应用崩溃后据此清理残留的 llama-server。</summary>
    private static string PidFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Subline", "llm", "service.pid");

    private static void WritePidFile(int processId, string executablePath)
    {
        try
        {
            var path = PidFilePath;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, $"{processId}|{executablePath}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void DeletePidFile()
    {
        try
        {
            if (File.Exists(PidFilePath))
            {
                File.Delete(PidFilePath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private static void CleanupOrphan(IDebugTrace? trace)
    {
        var path = PidFilePath;
        try
        {
            if (!File.Exists(path))
            {
                return;
            }

            var parts = File.ReadAllText(path).Split('|', 2);
            if (parts.Length == 2 && int.TryParse(parts[0], out var processId))
            {
                using var stale = Process.GetProcessById(processId);
                if (stale.ProcessName.Contains("llama-server", StringComparison.OrdinalIgnoreCase))
                {
                    trace?.Write($"清理上次残留的本地翻译引擎进程 {processId}");
                    stale.Kill(entireProcessTree: true);
                    stale.WaitForExit(3000);
                }
            }

            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // 残留进程已退出或无权访问：忽略即可，不影响本次启动。
        }
    }

    private static async Task<bool> WaitHealthyAsync(HttpClient client, string baseUrl, Process process,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + StartupTimeout;

        while (DateTime.UtcNow < deadline)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (process.HasExited)
            {
                return false;
            }

            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(3));
                using var response = await client.GetAsync(baseUrl + "/health", timeout.Token)
                    .ConfigureAwait(false);
                // 模型加载中返回 503，只有 200 才表示可以接受请求。
                if (response.IsSuccessStatusCode)
                {
                    return true;
                }
            }
            catch (HttpRequestException)
            {
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
            }

            try
            {
                await Task.Delay(500, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return false;
    }

    private void CaptureLine(string? line, IDebugTrace? trace)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        lock (_outputTail)
        {
            if (_outputTail.Count == 64)
            {
                _outputTail.RemoveAt(0);
            }

            _outputTail.Add(line);
        }

        trace?.Write("[llama-server] " + line);
    }

    private string OutputTail(int count)
    {
        lock (_outputTail)
        {
            return _outputTail.Count == 0
                ? string.Empty
                : string.Join(" / ", _outputTail.TakeLast(Math.Max(1, count)));
        }
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }

    private static LlmResponse ParseResponse(string json)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        var content = root.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString()
                      ?? string.Empty;
        var model = root.TryGetProperty("model", out var modelElement) ? modelElement.GetString() : null;
        return new LlmResponse(content, model);
    }

    private static string Quote(string value)
        => value.Contains(' ', StringComparison.Ordinal) ? $"\"{value}\"" : value;

    private static string Truncate(string value, int maxLength = 400)
        => value.Length <= maxLength ? value : value[..maxLength];
}
