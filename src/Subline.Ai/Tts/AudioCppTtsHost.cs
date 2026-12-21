using System.Diagnostics;
using System.Globalization;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Subline.Ai.Engine;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Tts;

/// <summary>
/// audio.cpp（<c>audiocpp_server</c>）的进程宿主：常驻加载模型，通过 <c>POST /v1/audio/speech</c> 逐句合成。
/// <para>
/// 与 crispasr 的差别：
/// 启动不用命令行参数描述模型，而是写一份 server 配置（模型 id / family / 路径 / task），
/// 请求时用 <c>model</c> 引用该条目；音色与语言放在请求体里传递。
/// </para>
/// <para>
/// 目前用于 Ming 3.0 TTS：单 GGUF 自包含（无独立 codec），输出 44.1 kHz mono，
/// 支持 <c>tts</c>（默认音色）/ <c>clon</c>（参考音频克隆）两种任务。
/// </para>
/// </summary>
public sealed class AudioCppTtsHost : ICrispAsrTtsHost
{
    /// <summary>配置里给模型起的 id；每次启动只有一个模型，所以固定。</summary>
    private const string ServerModelId = "tts";

    private static readonly TimeSpan StartupTimeout = TimeSpan.FromSeconds(90);

    /// <summary>与 Ming 3.0 文档一致的显式语言集合；不在名单里的值不下发，交给模型默认。</summary>
    private static readonly HashSet<string> SupportedLanguages = new(StringComparer.OrdinalIgnoreCase)
    {
        "zh", "en", "ja", "ko", "de", "fr", "es"
    };

    private readonly IHttpClientFactory _httpFactory;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly List<string> _outputTail = new(64);

    private Process? _process;
    private TtsSession? _session;
    private TtsServiceStatus _status = TtsServiceStatus.Stopped;
    private string? _lastCommandLine;
    private string? _voiceRef;
    private string? _referenceText;
    private string? _language;
    private string? _ffmpegPath;
    private bool _disposed;

    public AudioCppTtsHost(IHttpClientFactory httpFactory)
    {
        _httpFactory = httpFactory;
    }

    public TtsServiceStatus Status => _status;

    public TtsSession? Session => _session;

    public string? LastCommandLine => _lastCommandLine;

    public string? LastEngineOutput => Tail(20);

    public event EventHandler? StatusChanged;

    public async Task<TtsSession> EnsureAsync(string executablePath, TtsModelInfo model, string voicePath,
        string? referenceText, bool useGpu, IDebugTrace? trace, CancellationToken cancellationToken,
        string? ffmpegPath = null, string? language = null)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            throw new FileNotFoundException("未找到 audio.cpp 可执行文件。", executablePath);
        }

        if (!File.Exists(model.ModelPath))
        {
            throw new FileNotFoundException("未找到 TTS 模型文件。", model.ModelPath);
        }

        // 参考音频是可选的：没有就按「默认音色」合成，有就切到克隆任务。
        var hasVoice = !string.IsNullOrWhiteSpace(voicePath) && File.Exists(voicePath);
        var voiceRef = hasVoice
            ? await PrepareVoiceAsync(voicePath, model.Backend, ffmpegPath, trace, cancellationToken)
                .ConfigureAwait(false)
            : null;
        var refText = string.IsNullOrWhiteSpace(referenceText) ? null : referenceText.Trim();
        var lang = NormalizeLanguage(language);

        var key = string.Join('|',
            executablePath,
            model.ModelPath,
            voiceRef ?? "-",
            refText ?? "-",
            lang ?? "-",
            useGpu ? "gpu" : "cpu");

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
            var backend = ResolveBackend(executablePath, useGpu);
            var task = voiceRef is null ? "tts" : "clon";

            var configPath = WriteServerConfig(model, port, backend, task, lang, trace);
            var logPath = Path.ChangeExtension(configPath, ".log");

            var arguments = new List<string>
            {
                "--config", configPath,
                "--log",
                "--log-file", logPath
            };

            var commandLine = executablePath + " " + string.Join(' ', arguments.Select(Quote));
            _lastCommandLine = commandLine;
            trace?.Section("TTS 服务（audio.cpp）");
            trace?.Write($"command: {commandLine}");
            trace?.Write($"config: {File.ReadAllText(configPath)}");

            var startInfo = new ProcessStartInfo(executablePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
                WorkingDirectory = Path.GetDirectoryName(executablePath) ?? AppContext.BaseDirectory
            };

            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            lock (_outputTail)
            {
                _outputTail.Clear();
            }

            CleanupOrphan(trace);

            var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
            process.OutputDataReceived += (_, args) => CaptureLine(args.Data, trace);
            process.ErrorDataReceived += (_, args) => CaptureLine(args.Data, trace);

            var stopwatch = Stopwatch.StartNew();
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();

            var client = _httpFactory.CreateClient(nameof(AudioCppTtsHost));
            var healthy = await WaitHealthyAsync(client, baseUrl, process, cancellationToken).ConfigureAwait(false);
            if (!healthy)
            {
                var tail = Tail();
                StopProcess(process);
                cancellationToken.ThrowIfCancellationRequested();

                var detail = string.IsNullOrWhiteSpace(tail) ? "服务未在超时内就绪。" : tail;
                throw new InvalidOperationException($"TTS 服务启动失败：{detail}");
            }

            stopwatch.Stop();
            trace?.Write($"server 就绪：{baseUrl}（{stopwatch.Elapsed.TotalSeconds:0.0}s，backend={backend}，task={task}）");

            _process = process;
            _voiceRef = voiceRef;
            _referenceText = refText;
            _language = lang;
            _ffmpegPath = ffmpegPath;
            _session = new TtsSession(baseUrl, key, EngineSpecs.AudioCppId);
            process.Exited += (_, _) => HandleProcessExit(process);
            WritePidFile(process.Id, executablePath);

            // 状态里保留用户配置的原始音色路径：调用方按它判断服务是否仍是当前配置。
            SetStatus(new TtsServiceStatus(true, baseUrl, model.DisplayName,
                Path.GetFileName(model.ModelPath), model.ModelPath, hasVoice ? voicePath : null,
                refText, DateTimeOffset.Now, useGpu,
                Engine: EngineSpecs.AudioCppId, Language: lang));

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

    public Task<TtsBackends> GetBackendsAsync(TtsSession session, CancellationToken cancellationToken)
        => Task.FromResult(TtsBackends.Empty);

    public async Task SynthesizeAsync(TtsSession session, string text, string outputPath,
        IDebugTrace? trace, CancellationToken cancellationToken)
    {
        var client = _httpFactory.CreateClient(nameof(AudioCppTtsHost));

        var payload = new Dictionary<string, object>
        {
            ["model"] = ServerModelId,
            ["input"] = text,
            ["response_format"] = "wav"
        };

        if (_voiceRef is not null)
        {
            payload["voice_ref"] = _voiceRef;
            if (_referenceText is not null)
            {
                payload["reference_text"] = _referenceText;
            }
        }

        if (_language is not null)
        {
            payload["options"] = new Dictionary<string, object> { ["language"] = _language };
        }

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
            var engineTail = Tail(3);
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

        var directory = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await WriteNormalizedAsync(bytes, outputPath, session, trace, cancellationToken).ConfigureAwait(false);

        stopwatch.Stop();
        trace?.Write($"合成完成：{text.Length} 字符 → {new FileInfo(outputPath).Length} 字节" +
                     $"（{stopwatch.Elapsed.TotalSeconds:0.00}s）");
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        try
        {
            StopServer(null);
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException)
        {
        }

        _gate.Dispose();
    }

    /// <summary>
    /// audio.cpp 默认输出 16-bit PCM mono，但不同 family 的采样率/位深不完全一致；
    /// 配音链路后续按 16-bit 处理，因此这里统一转成 16-bit，必要时用 ffmpeg 重采样。
    /// </summary>
    private async Task WriteNormalizedAsync(byte[] wav, string outputPath, TtsSession session,
        IDebugTrace? trace, CancellationToken cancellationToken)
    {
        var format = WavFormat.TryParse(wav);
        if (format is null)
        {
            throw new InvalidOperationException("TTS 合成返回的不是 WAV 数据，请查看引擎日志。");
        }

        if (format is { BitsPerSample: 16, Channels: 1 })
        {
            await File.WriteAllBytesAsync(outputPath, wav, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (string.IsNullOrWhiteSpace(_ffmpegPath) || !File.Exists(_ffmpegPath))
        {
            throw new InvalidOperationException(
                $"TTS 输出为 {format.Channels} 声道 / {format.BitsPerSample} bit / {format.SampleRate} Hz，" +
                "当前设置里没有可用的 ffmpeg，无法转换成配音链路要求的 16-bit mono。");
        }

        var temp = Path.Combine(Path.GetDirectoryName(outputPath) ?? Path.GetTempPath(),
            Path.GetFileNameWithoutExtension(outputPath) + ".src.wav");
        await File.WriteAllBytesAsync(temp, wav, cancellationToken).ConfigureAwait(false);

        try
        {
            var startInfo = new ProcessStartInfo(_ffmpegPath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
                RedirectStandardOutput = true
            };

            foreach (var argument in new[]
                     {
                         "-y", "-hide_banner", "-loglevel", "error",
                         "-i", temp,
                         "-ac", "1",
                         "-ar", format.SampleRate.ToString(CultureInfo.InvariantCulture),
                         "-c:a", "pcm_s16le",
                         outputPath
                     })
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("无法启动 ffmpeg 转换 TTS 输出");
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            var message = await stderr.ConfigureAwait(false);

            if (process.ExitCode != 0 || !File.Exists(outputPath))
            {
                throw new InvalidOperationException($"TTS 输出转换失败：{message.Trim()}");
            }

            trace?.Write($"TTS 输出已转换为 16-bit mono {format.SampleRate} Hz（原 {format.Channels}ch/{format.BitsPerSample}bit）");
        }
        finally
        {
            try
            {
                if (File.Exists(temp))
                {
                    File.Delete(temp);
                }
            }
            catch (IOException)
            {
            }
        }
    }

    private static string? NormalizeLanguage(string? language)
    {
        if (string.IsNullOrWhiteSpace(language))
        {
            return null;
        }

        var value = language.Trim();
        return SupportedLanguages.Contains(value) ? value.ToLowerInvariant() : null;
    }

    /// <summary>按安装目录的变体名挑 audio.cpp 的 <c>--backend</c>；CPU 强制 cpu。</summary>
    private static string ResolveBackend(string executablePath, bool useGpu)
    {
        if (!useGpu)
        {
            return "cpu";
        }

        var variant = new DirectoryInfo(Path.GetDirectoryName(executablePath) ?? string.Empty).Name;
        if (variant.Contains("vulkan", StringComparison.OrdinalIgnoreCase))
        {
            return "vulkan";
        }

        if (variant.Contains("metal", StringComparison.OrdinalIgnoreCase))
        {
            return "metal";
        }

        if (variant.StartsWith("cuda", StringComparison.OrdinalIgnoreCase)
            || variant.StartsWith("rocm", StringComparison.OrdinalIgnoreCase))
        {
            return "cuda";
        }

        // 未知变体（手动放置）按 CPU 走，宁可慢也不要在没有 GPU 后端时启动失败。
        return "cpu";
    }

    private string WriteServerConfig(TtsModelInfo model, int port, string backend, string task,
        string? language, IDebugTrace? trace)
    {
        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Subline", "tts");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "audiocpp-server.json");

        var requestOptions = new Dictionary<string, object>();
        if (language is not null)
        {
            requestOptions["language"] = language;
        }

        var entry = new Dictionary<string, object>
        {
            ["id"] = ServerModelId,
            ["family"] = model.Backend,
            ["path"] = model.ModelPath,
            ["task"] = task,
            ["mode"] = "offline"
        };

        if (requestOptions.Count > 0)
        {
            entry["default_request_options"] = requestOptions;
        }

        var config = new Dictionary<string, object>
        {
            ["host"] = "127.0.0.1",
            ["port"] = port,
            ["backend"] = backend,
            ["threads"] = Math.Max(4, Environment.ProcessorCount / 2),
            ["lazy_load"] = true,
            ["max_loaded_models"] = 1,
            ["ui"] = false,
            ["models"] = new[] { entry }
        };

        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true });
        File.WriteAllText(path, json);
        trace?.Write($"已写入 audio.cpp server 配置：{path}");
        return path;
    }

    /// <summary>把参考音频转成引擎可读的 WAV（如 mp3 转 WAV），并确保路径为纯 ASCII。</summary>
    private static async Task<string> PrepareVoiceAsync(string voicePath, string backend, string? ffmpegPath,
        IDebugTrace? trace, CancellationToken cancellationToken)
    {
        var compatible = await TtsVoiceNormalizer
            .EnsureCompatibleAsync(voicePath, backend, ffmpegPath, trace, cancellationToken)
            .ConfigureAwait(false);

        return StageVoiceForAsciiPath(compatible);
    }

    /// <summary>
    /// audio.cpp 用 UTF-8 打开路径，理论上支持中文目录；但为了与 crispasr 的既有约定一致
    /// （引擎命令行参数/配置文件里的非 ASCII 路径最容易踩坑），这里仍把参考音频复制到纯 ASCII 缓存目录。
    /// </summary>
    private static string StageVoiceForAsciiPath(string voicePath)
    {
        if (IsAscii(voicePath))
        {
            return voicePath;
        }

        try
        {
            var directory = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Subline", "cache", "tts-voice");
            Directory.CreateDirectory(directory);

            var extension = Path.GetExtension(voicePath);
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
                Encoding.UTF8.GetBytes(voicePath)))[..12].ToLowerInvariant();
            var target = Path.Combine(directory, "voice-" + hash + extension);
            if (!File.Exists(target))
            {
                File.Copy(voicePath, target, overwrite: true);
            }

            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return voicePath;
        }
    }

    private static bool IsAscii(string value) => value.All(character => character < 128);

    private void HandleProcessExit(Process process)
    {
        if (!ReferenceEquals(_process, process))
        {
            return;
        }

        _process = null;
        _session = null;
        DeletePidFile();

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

    private void StopServer(IDebugTrace? trace)
    {
        var process = _process;
        _process = null;
        _session = null;
        _voiceRef = null;
        _referenceText = null;
        _language = null;

        if (process is not null)
        {
            StopProcess(process);
        }

        DeletePidFile();

        if (_status.IsRunning)
        {
            SetStatus(TtsServiceStatus.Stopped);
            trace?.Write("TTS 服务（audio.cpp）已停止");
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
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
                                       or NotSupportedException)
        {
        }
        finally
        {
            process.Dispose();
        }
    }

    private void SetStatus(TtsServiceStatus status)
    {
        _status = status;
        StatusChanged?.Invoke(this, EventArgs.Empty);
    }

    private void CaptureLine(string? line, IDebugTrace? trace)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        lock (_outputTail)
        {
            _outputTail.Add(line);
            if (_outputTail.Count > 200)
            {
                _outputTail.RemoveRange(0, _outputTail.Count - 200);
            }
        }

        trace?.Write("[audiocpp] " + line);
    }

    private string Tail(int count = 8)
    {
        lock (_outputTail)
        {
            return string.Join(Environment.NewLine, _outputTail.TakeLast(count));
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
                using var response = await client.GetAsync(baseUrl + "/health", timeout.Token).ConfigureAwait(false);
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
                await Task.Delay(300, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return false;
            }
        }

        return false;
    }

    private static int GetFreePort()
    {
        using var listener = new TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        return ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string Quote(string value)
        => value.Contains(' ') ? '"' + value + '"' : value;

    private static string ExtractError(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return "服务未返回错误详情";
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var name in new[] { "error", "message", "detail" })
                {
                    if (document.RootElement.TryGetProperty(name, out var value))
                    {
                        if (value.ValueKind == JsonValueKind.String)
                        {
                            return value.GetString() ?? body;
                        }

                        if (value.ValueKind == JsonValueKind.Object
                            && value.TryGetProperty("message", out var inner)
                            && inner.ValueKind == JsonValueKind.String)
                        {
                            return inner.GetString() ?? body;
                        }
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return body.Length > 500 ? body[..500] : body;
    }

    private static string PidFilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Subline", "tts", "audiocpp.pid");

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
                if (stale.ProcessName.Contains("audiocpp", StringComparison.OrdinalIgnoreCase))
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
        }
    }

    /// <summary>WAV 头里配音链路关心的三个字段。</summary>
    private sealed record WavFormat(int Channels, int BitsPerSample, int SampleRate)
    {
        public static WavFormat? TryParse(byte[] wav)
        {
            if (wav.Length < 44
                || Encoding.ASCII.GetString(wav, 0, 4) != "RIFF"
                || Encoding.ASCII.GetString(wav, 8, 4) != "WAVE")
            {
                return null;
            }

            var offset = 12;
            while (offset + 8 <= wav.Length)
            {
                var id = Encoding.ASCII.GetString(wav, offset, 4);
                var size = BitConverter.ToInt32(wav, offset + 4);
                if (size < 0)
                {
                    return null;
                }

                if (id == "fmt " && offset + 8 + 16 <= wav.Length)
                {
                    var channels = BitConverter.ToInt16(wav, offset + 10);
                    var sampleRate = BitConverter.ToInt32(wav, offset + 12);
                    var bits = BitConverter.ToInt16(wav, offset + 22);
                    return new WavFormat(channels, bits, sampleRate);
                }

                offset += 8 + size + (size % 2);
            }

            return null;
        }
    }
}
