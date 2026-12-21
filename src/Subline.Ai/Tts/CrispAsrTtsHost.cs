using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Subline.Ai.Engine;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Tts;

/// <summary>一个已就绪的 TTS server 会话。</summary>
/// <param name="Engine">提供该会话的引擎 id；合成时据此把请求路由到对应宿主。</param>
public sealed record TtsSession(string BaseUrl, string Key, string Engine = EngineSpecs.CrispAsrId);

/// <summary>常驻 TTS 服务的运行状态快照，供 UI 展示。</summary>
public sealed record TtsServiceStatus(
    bool IsRunning,
    string? BaseUrl,
    string? ModelDisplayName,
    string? ModelFileName,
    string? ModelPath,
    string? VoicePath,
    string? ReferenceText,
    DateTimeOffset StartedAt,
    bool UseGpu = true,
    bool Crashed = false,
    int? ExitCode = null,
    string? Engine = null,
    string? Language = null)
{
    public static TtsServiceStatus Stopped { get; } =
        new(false, null, null, null, null, null, null, DateTimeOffset.MinValue);

    /// <summary>服务进程异常退出（非用户主动停止）。</summary>
    public static TtsServiceStatus CrashedWith(int? exitCode) =>
        Stopped with { Crashed = true, ExitCode = exitCode };
}

public interface ICrispAsrTtsHost : IDisposable
{
    /// <summary>
    /// 确保目标模型的服务已启动；模型、可执行文件、参考音色、参考文本或推理设备变化时自动重启。
    /// <paramref name="referenceText"/> 仅 qwen3-tts 这类需要音色克隆文本的后端使用。
    /// <paramref name="useGpu"/> 为 false 时加 <c>--no-gpu</c> 强制走 CPU。
    /// <paramref name="ffmpegPath"/> 用于把参考音频转成引擎要求的 WAV（含 24 kHz 要求），缺失且需要转换时报错。
    /// <paramref name="language"/> 仅 audio.cpp 这类需要显式语言选项的引擎使用；crispasr 忽略。
    /// </summary>
    Task<TtsSession> EnsureAsync(string executablePath, TtsModelInfo model, string voicePath,
        string? referenceText, bool useGpu, IDebugTrace? trace, CancellationToken cancellationToken,
        string? ffmpegPath = null, string? language = null);

    Task SynthesizeAsync(TtsSession session, string text, string outputPath, IDebugTrace? trace,
        CancellationToken cancellationToken);

    /// <summary>当前常驻服务的状态；未启动时为 <see cref="TtsServiceStatus.Stopped"/>。</summary>
    TtsServiceStatus Status { get; }

    /// <summary>已就绪的会话；服务未运行时为 null。合成前必须自行确认服务已启动。</summary>
    TtsSession? Session { get; }

    /// <summary>最近一次启动服务用的命令行（调试日志用）；尚未启动过为 null。</summary>
    string? LastCommandLine { get; }

    /// <summary>引擎最近的输出尾部（启动失败或合成报错时最有用）。</summary>
    string? LastEngineOutput { get; }

    /// <summary>状态变化（启动完成、停止、进程退出）时触发，可能在后台线程。</summary>
    event EventHandler? StatusChanged;

    /// <summary>停止常驻服务并释放模型内存。</summary>
    Task StopAsync(IDebugTrace? trace);

    /// <summary>查询服务支持的模型后端与当前激活的后端（不是计算设备）。</summary>
    Task<TtsBackends> GetBackendsAsync(TtsSession session, CancellationToken cancellationToken);
}

/// <summary>
/// crispasr server 的进程宿主：常驻加载模型，通过 <c>POST /v1/audio/speech</c> 逐句合成。
/// 同一时刻只保留一个会话；切换模型/音色目录时终止旧进程。
/// </summary>
public sealed class CrispAsrTtsHost : ICrispAsrTtsHost
{
    private const string ConsentAttestation =
        "I have the consent of the speaker whose voice is being cloned, or this is my own voice.";

    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(300);

    private readonly IHttpClientFactory _httpFactory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<string> _errorTail = new(64);

    private Process? _process;
    private TtsSession? _session;
    private bool _disposed;
    private volatile bool _referenceLoadFailed;
    private TtsServiceStatus _status = TtsServiceStatus.Stopped;
    private string? _lastCommandLine;

    public CrispAsrTtsHost(IHttpClientFactory httpFactory)
    {
        _httpFactory = httpFactory;
    }

    public TtsServiceStatus Status => _status;

    public TtsSession? Session => _session;

    public string? LastCommandLine => _lastCommandLine;

    public string? LastEngineOutput => EngineTail(20);

    public event EventHandler? StatusChanged;

    public async Task<TtsSession> EnsureAsync(string executablePath, TtsModelInfo model, string voicePath,
        string? referenceText, bool useGpu, IDebugTrace? trace, CancellationToken cancellationToken,
        string? ffmpegPath = null, string? language = null)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            throw new FileNotFoundException("未找到 crispasr 可执行文件。", executablePath);
        }

        if (!File.Exists(model.ModelPath))
        {
            throw new FileNotFoundException("未找到 TTS 模型文件。", model.ModelPath);
        }

        // CustomVoice 系列：--voice 收的是内置音色名（如 ryan），不是文件路径。
        var speakerMode = TtsModelLocator.UsesBuiltInSpeaker(model.Backend);

        if (speakerMode)
        {
            if (string.IsNullOrWhiteSpace(voicePath))
            {
                throw new InvalidOperationException(
                    $"{model.DisplayName} 需要先选择内置音色（首选项 · 配音引擎 · 音色）。");
            }
        }
        else if (string.IsNullOrWhiteSpace(voicePath) || !File.Exists(voicePath))
        {
            throw new FileNotFoundException("参考音色文件不存在。", voicePath);
        }

        // crispasr 用窄字符 API 打开参考音频：路径含非 ASCII（如中文目录）时会静默失败，
        // 只打印 "failed to load reference audio"，随后用默认音色合成（时长异常且不像参考音色）。
        // 内置音色只是名字，没有路径问题，也不需要暂存。
        // qwen3-tts 还要求参考音频为 24 kHz，采样率不符时引擎只在合成阶段报错（HTTP 500 空音频），
        // 且引擎只认 WAV；因此启动前先按需转换（结果进缓存）。
        var voiceArgument = speakerMode
            ? voicePath.Trim()
            : await PrepareVoiceAsync(model, voicePath, ffmpegPath, trace, cancellationToken).ConfigureAwait(false);

        // qwen3-tts 用「参考音频 + 逐字转写」做音色克隆，缺 --ref-text 会直接报错退出。
        // 判断以实际传给 --voice 的文件为准：mp3 等非 WAV 已在上面转成 WAV，同样需要参考文本；
        // .gguf 音色包不需要。
        var voiceIsWav = voiceArgument.EndsWith(".wav", StringComparison.OrdinalIgnoreCase);
        var needsReferenceText = TtsModelLocator.RequiresReferenceText(model.Backend) && voiceIsWav;
        var refText = (referenceText ?? string.Empty).Trim();
        if (needsReferenceText && refText.Length == 0)
        {
            throw new InvalidOperationException(
                $"{model.DisplayName} 需要先填写参考音频的逐字转写（首选项 · 配音引擎 · 参考文本），否则无法启动服务。");
        }

        // 会话键带上实际传给 --voice 的路径：参考音频被替换（缓存副本换名）时会重启服务，
        // 避免继续用旧音色提示合成。
        var key = $"{executablePath}|{model.ModelPath}|{voiceArgument}|{refText}|{(useGpu ? "gpu" : "cpu")}";

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (_session is not null
                && string.Equals(_session.Key, key, StringComparison.OrdinalIgnoreCase)
                && _process is { HasExited: false })
            {
                return _session;
            }

            StopServer(trace);

            var port = GetFreePort();
            var baseUrl = $"http://127.0.0.1:{port}";

            var arguments = new List<string>
            {
                "--backend", model.Backend,
                "-m", model.ModelPath,
                "--voice", voiceArgument,
                "--server",
                "--host", "127.0.0.1",
                "--port", port.ToString(),
                "--threads", Math.Max(4, Environment.ProcessorCount / 2).ToString(),
                // 默认去掉可听的 AI 声明前缀，但保留水印与 C2PA 溯源。
                "--i-have-rights",
                "--no-spoken-disclaimer",
                "--accept-marking-responsibility",
                // indextts 后端会自动启用标点恢复，并在启动阶段同步从 huggingface 下载
                // fireredpunc 模型；外网不通时这一步会一直挂在下载上，服务永远不就绪
                // （表现为「启动服务失败」）。配音输入已是成句文本，标点无需二次恢复。
                "--no-punctuation"
            };

            if (!string.IsNullOrWhiteSpace(model.CodecPath))
            {
                arguments.Add("--codec-model");
                arguments.Add(model.CodecPath);
            }

            // 设备由用户在首选项手动选择：CPU 时显式禁用 GPU，GPU 时交给引擎选择设备。
            if (!useGpu)
            {
                arguments.Add("--no-gpu");
            }

            if (needsReferenceText)
            {
                arguments.Add("--ref-text");
                arguments.Add(refText);
            }

            var commandLine = executablePath + " " + string.Join(' ', arguments.Select(Quote));
            _lastCommandLine = commandLine;
            trace?.Section("TTS 服务");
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

            lock (_errorTail)
            {
                _errorTail.Clear();
            }

            _referenceLoadFailed = false;

            // 上次崩溃遗留的进程仍占着端口/显存，先按 PID 文件清理。
            CleanupOrphan(trace);

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, args) => CaptureLine(args.Data, trace);
            process.ErrorDataReceived += (_, args) => CaptureLine(args.Data, trace);

            var stopwatch = Stopwatch.StartNew();
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            trace?.Write($"server 启动中，等待模型就绪（最多 {StartupTimeout.TotalSeconds:0}s）…");

            var client = _httpFactory.CreateClient(nameof(CrispAsrTtsHost));
            var healthy = await WaitHealthyAsync(client, baseUrl, process, cancellationToken).ConfigureAwait(false);
            if (!healthy)
            {
                var tail = ErrorTail();
                StopProcess(process);
                _process = null;
                _session = null;

                cancellationToken.ThrowIfCancellationRequested();

                var detail = string.IsNullOrWhiteSpace(tail) ? "服务未在超时内就绪。" : tail;
                throw new InvalidOperationException($"TTS 服务启动失败：{detail}");
            }

            stopwatch.Stop();
            trace?.Write($"server 就绪：{baseUrl}（{stopwatch.Elapsed.TotalSeconds:0.0}s）");

            _process = process;
            _session = new TtsSession(baseUrl, key, EngineSpecs.CrispAsrId);
            process.Exited += (_, _) => HandleProcessExit(process);
            WritePidFile(process.Id, executablePath);
            SetStatus(new TtsServiceStatus(true, baseUrl, model.DisplayName,
                Path.GetFileName(model.ModelPath), model.ModelPath, voicePath,
                needsReferenceText ? refText : null, DateTimeOffset.Now, useGpu,
                Engine: EngineSpecs.CrispAsrId));
            return _session;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task StopAsync(IDebugTrace? trace)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            StopServer(trace);
        }
        finally
        {
            _gate.Release();
        }
    }

    private void HandleProcessExit(Process process)
    {
        if (!ReferenceEquals(_process, process))
        {
            return;
        }

        _process = null;
        _session = null;
        DeletePidFile();

        // 走到这里说明不是主动停止（StopServer 会先摘掉 _process 引用），保留退出码供 UI 展示。
        int? exitCode = null;
        try
        {
            if (process.HasExited)
            {
                exitCode = process.ExitCode;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException)
        {
        }
        finally
        {
            process.Dispose();
        }

        SetStatus(TtsServiceStatus.CrashedWith(exitCode));
    }

    /// <summary>PID 文件位置：应用崩溃后据此清理残留的 crispasr。</summary>
    private static string PidFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Subline", "tts", "service.pid");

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

    /// <summary>上次异常退出遗留的 crispasr 会占着端口和显存，启动前按 PID 文件清理一次。</summary>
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
                if (stale.ProcessName.Contains("crispasr", StringComparison.OrdinalIgnoreCase))
                {
                    trace?.Write($"清理上次残留的 TTS 服务进程 {processId}");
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

    private void SetStatus(TtsServiceStatus status)
    {
        _status = status;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>读取 <c>/backends</c> 的后端信息；解析失败返回空（不视为致命错误）。</summary>
    public async Task<TtsBackends> GetBackendsAsync(TtsSession session, CancellationToken cancellationToken)
    {
        try
        {
            var client = _httpFactory.CreateClient(nameof(CrispAsrTtsHost));
            using var response = await client
                .GetAsync(session.BaseUrl + "/backends", cancellationToken)
                .ConfigureAwait(false);

            if (!response.IsSuccessStatusCode)
            {
                return TtsBackends.Empty;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var document = JsonDocument.Parse(json);
            return ParseBackends(document.RootElement);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or OperationCanceledException)
        {
            return TtsBackends.Empty;
        }
    }

    private static TtsBackends ParseBackends(JsonElement root)
    {
        var names = new List<string>();
        string? active = null;

        void Collect(JsonElement element)
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.Array:
                    foreach (var item in element.EnumerateArray())
                    {
                        Collect(item);
                    }

                    break;
                case JsonValueKind.String:
                    var text = element.GetString();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        names.Add(text.Trim());
                    }

                    break;
                case JsonValueKind.Object:
                    foreach (var property in element.EnumerateObject())
                    {
                        if (property.NameEquals("backends") || property.NameEquals("available")
                            || property.NameEquals("items"))
                        {
                            Collect(property.Value);
                        }
                        else if (property.NameEquals("active") && property.Value.ValueKind == JsonValueKind.String)
                        {
                            var current = property.Value.GetString();
                            if (!string.IsNullOrWhiteSpace(current))
                            {
                                active = current.Trim();
                            }
                        }
                        else if (property.NameEquals("name") && property.Value.ValueKind == JsonValueKind.String)
                        {
                            var backendName = property.Value.GetString();
                            if (!string.IsNullOrWhiteSpace(backendName))
                            {
                                names.Add(backendName.Trim());
                            }
                        }
                    }

                    break;
            }
        }

        Collect(root);
        return new TtsBackends(names, active);
    }

    public async Task SynthesizeAsync(TtsSession session, string text, string outputPath,
        IDebugTrace? trace, CancellationToken cancellationToken)
    {
        var client = _httpFactory.CreateClient(nameof(CrispAsrTtsHost));

        // 请求不带 voice：音色由启动参数 --voice 固定。
        // 实测本版 crispasr 的 --voice-dir 只用于 /v1/voices 列表与合规审计，IndexTTS 并不会加载所选的
        // 参考音频（日志无 "loaded reference audio"，prefill 条件与无参考时完全一致）；且命中 profile 时会
        // 强制前置 6 秒 AI 口播声明（--no-spoken-disclaimer 无效），导致音频异常偏长。
        var payload = new Dictionary<string, string>
        {
            ["input"] = text,
            ["response_format"] = "wav",
            ["consent_attestation"] = ConsentAttestation
        };

        var json = JsonSerializer.Serialize(payload);
        var stopwatch = Stopwatch.StartNew();

        using var content = new StringContent(json, Encoding.UTF8, "application/json");
        using var response = await client
            .PostAsync(session.BaseUrl + "/v1/audio/speech", content, cancellationToken)
            .ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            var detail = ExtractError(body);

            // 服务端的 JSON 往往只说「backend returned empty audio」这种概括性结论，
            // 真正可操作的原因（例如 "--voice is a WAV but --ref-text was not set"）只在引擎输出里。
            var engineTail = EngineTail(3);
            if (!string.IsNullOrWhiteSpace(engineTail))
            {
                detail += "（引擎输出：" + engineTail + "）";
            }

            throw new InvalidOperationException(
                $"TTS 合成失败（HTTP {(int)response.StatusCode}）：{detail}");
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (bytes.Length == 0)
        {
            throw new InvalidOperationException("TTS 合成返回了空音频。");
        }

        if (_referenceLoadFailed)
        {
            throw new InvalidOperationException(
                "crispasr 未能加载参考音色（日志含 \"failed to load reference audio\"），本次合成会退回默认音色。");
        }

        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await File.WriteAllBytesAsync(outputPath, bytes, cancellationToken).ConfigureAwait(false);
        stopwatch.Stop();

        trace?.Write($"合成完成：{text.Length} 字符 → {bytes.Length} 字节（{stopwatch.Elapsed.TotalSeconds:0.00}s）");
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

    /// <summary>把参考音频转成引擎可读的 WAV（必要时校正采样率）并确保路径为 ASCII，结果都落在缓存目录。</summary>
    private static async Task<string> PrepareVoiceAsync(TtsModelInfo model, string voicePath, string? ffmpegPath,
        IDebugTrace? trace, CancellationToken cancellationToken)
    {
        var compatible = await TtsVoiceNormalizer
            .EnsureCompatibleAsync(voicePath, model.Backend, ffmpegPath, trace, cancellationToken)
            .ConfigureAwait(false);

        return StageVoiceForAsciiPath(compatible, trace);
    }

    /// <summary>
    /// crispasr 打不开含非 ASCII 字符的路径；此类路径先复制到纯 ASCII 的缓存目录再传入 --voice。
    /// </summary>
    private static string StageVoiceForAsciiPath(string voicePath, IDebugTrace? trace)
    {
        if (IsAsciiPath(voicePath))
        {
            return voicePath;
        }

        var info = new FileInfo(voicePath);
        var fingerprint = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)))[..16]
            .ToLowerInvariant();
        var extension = IsAsciiPath(info.Extension) ? info.Extension.ToLowerInvariant() : ".wav";

        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Subline", "cache", "tts-voice");
        Directory.CreateDirectory(directory);

        var staged = Path.Combine(directory, hash + extension);
        if (!File.Exists(staged))
        {
            File.Copy(voicePath, staged, overwrite: true);
        }

        trace?.Write($"参考音色路径含非 ASCII 字符，已暂存到：{staged}");
        return staged;
    }

    private static bool IsAsciiPath(string path)
    {
        foreach (var ch in path)
        {
            if (ch > 127)
            {
                return false;
            }
        }

        return true;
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

    private void CaptureLine(string? line, IDebugTrace? trace)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        if (line.Contains("failed to load reference audio", StringComparison.OrdinalIgnoreCase))
        {
            _referenceLoadFailed = true;
        }

        lock (_errorTail)
        {
            if (_errorTail.Count == 64)
            {
                _errorTail.RemoveAt(0);
            }

            _errorTail.Add(line);
        }

        trace?.Write("[crispasr] " + line);
    }

    /// <summary>引擎最近 <paramref name="count"/> 行输出，按行用 " / " 连接。</summary>
    private string EngineTail(int count)
    {
        lock (_errorTail)
        {
            return _errorTail.Count == 0
                ? string.Empty
                : string.Join(" / ", _errorTail.TakeLast(Math.Max(1, count)));
        }
    }

    private string ErrorTail() => EngineTail(3);

    private static string ExtractError(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "服务未返回错误详情。";
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("error", out var error)
                && error.TryGetProperty("message", out var message))
            {
                return message.GetString() ?? body;
            }
        }
        catch (JsonException)
        {
        }

        return body.Length > 300 ? body[..300] : body;
    }

    private static string Quote(string value)
        => value.Length == 0 || value.IndexOfAny(new[] { ' ', '\t', '"' }) >= 0
            ? "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : value;

    private void StopServer(IDebugTrace? trace)
    {
        var process = _process;
        if (process is null)
        {
            _session = null;
            return;
        }

        var wasRunning = _session is not null;

        // 先摘掉引用：Exited 回调据此判定「主动停止」，不会把 kill 记成异常退出。
        _process = null;
        _session = null;

        trace?.Write("停止旧的 TTS 服务进程");
        StopProcess(process);
        DeletePidFile();

        if (wasRunning)
        {
            SetStatus(TtsServiceStatus.Stopped);
        }
    }

    private static void StopProcess(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(5000);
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
}
