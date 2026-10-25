using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Subline.Core;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Speech;

/// <summary>一次 crispasr 转写调用所需的输入。</summary>
public sealed record CrispAsrTranscribeRequest(
    string ExecutablePath,
    string ModelPath,
    string AudioPath,
    string OutputBasePath,
    string Language,
    bool UseVad,
    TimeSpan AudioDuration,
    AsrInferenceDevice Device = default,
    string? AlignerPath = null,
    IDebugTrace? Trace = null);

/// <summary>
/// crispasr 的整段识别封装：一次进程调用完成 VAD 分片、解码与时间戳输出，
/// 结果以 SRT 文本回读（后续再走应用自己的标点与断行处理）。
/// <para>
/// 进度来源按可靠性排序：<c>--flush-after 1</c> 实时打印的分片时间码（真实位置）→
/// 引擎输出的百分比行（仅 whisper 等少数后端有）→ 按音频时长估算的兜底曲线。
/// </para>
/// </summary>
public static partial class CrispAsrTranscriber
{
    private const int ErrorTailLines = 24;

    /// <summary>估算曲线的假设吞吐：按「音频时长 / 该倍数」作为大致耗时，指数逼近。</summary>
    private const double EstimateRealtimeFactor = 6;

    /// <summary>等待真实进度的宽限期；期间有分片时间码就不启用估算。</summary>
    private const int EstimateGraceMilliseconds = 3000;

    private const int EstimateCeiling = 95;

    /// <summary>在模型目录里挑主模型文件：跳过对齐器/分词器等辅助权重，量化优先 q4_k。</summary>
    public static string? ResolveModelFile(string modelDirectory)
    {
        if (string.IsNullOrWhiteSpace(modelDirectory) || !Directory.Exists(modelDirectory))
        {
            return null;
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(modelDirectory, "*.gguf", SearchOption.TopDirectoryOnly);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (files.Length == 0)
        {
            return null;
        }

        return files
                   .Where(file => !IsAuxiliaryFile(Path.GetFileName(file)))
                   .OrderBy(file => QuantizationRank(Path.GetFileName(file)))
                   .ThenByDescending(file => new FileInfo(file).Length)
                   .FirstOrDefault()
               ?? files.OrderByDescending(file => new FileInfo(file).Length).First();
    }

    public static async Task<string> TranscribeAsync(CrispAsrTranscribeRequest request,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (!File.Exists(request.ExecutablePath))
        {
            throw new FileNotFoundException("未找到 crispasr 可执行文件。", request.ExecutablePath);
        }

        if (!File.Exists(request.ModelPath))
        {
            throw new FileNotFoundException("未找到 ASR 模型文件。", request.ModelPath);
        }

        if (!File.Exists(request.AudioPath))
        {
            throw new FileNotFoundException("未找到待识别的音频文件。", request.AudioPath);
        }

        var arguments = BuildArguments(request);
        var trace = request.Trace;
        var commandLine = request.ExecutablePath + " " + string.Join(' ', arguments.Select(Quote));
        trace?.Section("crispasr 识别");
        trace?.Write($"command: {commandLine}");

        var startInfo = new ProcessStartInfo(request.ExecutablePath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var stopwatch = Stopwatch.StartNew();
        var errorTail = new Queue<string>(ErrorTailLines);
        var reporter = new ProgressReporter(progress);
        var totalSeconds = Math.Max(1d, request.AudioDuration.TotalSeconds);

        using var tickerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var ticker = RunEstimateTickerAsync(reporter, totalSeconds, tickerCts.Token);

        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };

        // --flush-after 1 会把每条分片 SRT 打印到标准输出；这里同时留存一份，
        // 万一引擎没写出 .srt 文件（或退出码非 0）也能用这些分片兜底。
        var streamed = new List<StreamedSegment>();
        StreamedSegment? current = null;

        void HandleLine(string? line, bool isError)
        {
            if (string.IsNullOrWhiteSpace(line))
            {
                return;
            }

            trace?.Write(line);

            if (isError)
            {
                lock (errorTail)
                {
                    if (errorTail.Count == ErrorTailLines)
                    {
                        errorTail.Dequeue();
                    }

                    errorTail.Enqueue(line);
                }
            }

            // 真实进度优先：分片时间码最准，其次是百分比行；两者都没有时只靠估算曲线。
            if (TryMatchTimecodeLine(line, out var startText, out var endText))
            {
                current = new StreamedSegment(startText, endText);
                streamed.Add(current);
                reporter.ReportReal(ParseTimecode(endText) / totalSeconds * 100);
                return;
            }

            if (int.TryParse(line.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out _))
            {
                current = null;
                return;
            }

            if (current is not null && !IsEngineLogLine(line))
            {
                current.Append(line);
                return;
            }

            if (TryParsePercent(line) is { } percent)
            {
                reporter.ReportReal(percent);
            }
        }

        process.OutputDataReceived += (_, e) => HandleLine(e.Data, isError: false);
        process.ErrorDataReceived += (_, e) => HandleLine(e.Data, isError: true);

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var registration = cancellationToken.Register(() => TryKill(process));

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            TryKill(process);
            throw;
        }
        finally
        {
            tickerCts.Cancel();
            try
            {
                await ticker.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
            }
        }

        var subtitlePath = request.OutputBasePath + ".srt";
        string? content = null;
        if (File.Exists(subtitlePath))
        {
            content = await File.ReadAllTextAsync(subtitlePath, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(content))
            {
                content = null;
            }
        }

        if (content is null)
        {
            content = BuildSrtFromStreamed(streamed);
            if (content is not null)
            {
                trace?.Write($"未取得 {subtitlePath}，改用标准输出中的 {streamed.Count} 条分片");
            }
        }

        trace?.Write($"exit={process.ExitCode} 识别耗时 {stopwatch.Elapsed.TotalSeconds:0.00}s"
                     + (content is null ? " 无可用结果" : $" 结果来源：{(File.Exists(subtitlePath) ? "字幕文件" : "标准输出")}"));

        if (content is null)
        {
            if (process.ExitCode == 0)
            {
                // 整段无人声（例如纯音乐）时引擎会写出空字幕：按空结果处理，与 sherpa 分支保持一致。
                trace?.Write("未识别到语音内容，按空字幕处理");
                reporter.Complete();
                return string.Empty;
            }

            throw new InvalidOperationException(
                $"crispasr 识别失败（退出码 {process.ExitCode}）：{ErrorTail(errorTail)}");
        }

        if (process.ExitCode != 0)
        {
            // 已经有了完整分片时，非零退出码多半来自收尾阶段的告警（对齐、写文件等），不必整体失败。
            trace?.Write($"crispasr 退出码 {process.ExitCode}，但已拿到识别结果，继续处理");
        }

        reporter.Complete();
        return content;
    }

    /// <summary>把标准输出里收到的分片重建成 SRT 文本。</summary>
    private static string? BuildSrtFromStreamed(List<StreamedSegment> segments)
    {
        var usable = segments.Where(segment => !string.IsNullOrWhiteSpace(segment.Text)).ToList();
        if (usable.Count == 0)
        {
            return null;
        }

        var builder = new StringBuilder();
        for (var i = 0; i < usable.Count; i++)
        {
            builder.Append(i + 1).Append('\n')
                .Append(usable[i].Start).Append(" --> ").Append(usable[i].End).Append('\n')
                .Append(usable[i].Text.Trim()).Append("\n\n");
        }

        return builder.ToString();
    }

    /// <summary>crispasr 自身的日志行，不能当成字幕正文。</summary>
    private static bool IsEngineLogLine(string line)
    {
        var trimmed = line.TrimStart();
        return trimmed.StartsWith("crispasr", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("qwen3_asr", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("crisp_audio", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("ggml_", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("ggml_vulkan", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("curl", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("wget", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith("system_info", StringComparison.OrdinalIgnoreCase)
               || trimmed.StartsWith('[')
               || line.Contains("progress =", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>分片 SRT 条目：标准输出里的时间码与正文。</summary>
    private sealed class StreamedSegment(string start, string end)
    {
        private readonly StringBuilder _text = new();

        public string Start { get; } = start;

        public string End { get; } = end;

        public string Text => _text.ToString();

        public void Append(string line) => _text.AppendLine(line);
    }

    /// <summary>
    /// 进程没有进度输出时的兜底：按音频时长指数逼近，保证进度条持续前进但不会提前满格。
    /// 宽限期内出现了真实进度（分片时间码/百分比）就立即退出，避免估算值跑到真实值前面。
    /// </summary>
    private static async Task RunEstimateTickerAsync(ProgressReporter reporter, double totalSeconds,
        CancellationToken cancellationToken)
    {
        var expected = Math.Clamp(totalSeconds / EstimateRealtimeFactor, 4, 120);

        try
        {
            await Task.Delay(EstimateGraceMilliseconds, cancellationToken).ConfigureAwait(false);

            var stopwatch = Stopwatch.StartNew();
            while (!reporter.HasRealProgress)
            {
                var ratio = 1 - Math.Exp(-stopwatch.Elapsed.TotalSeconds / expected);
                reporter.ReportEstimate(Math.Min(EstimateCeiling, ratio * 100));

                await Task.Delay(400, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private static List<string> BuildArguments(CrispAsrTranscribeRequest request)
    {
        // 不传 --backend：crispasr 会按 gguf 元数据自动识别，避免后端 id 与版本漂移。
        var arguments = new List<string>
        {
            "-m", request.ModelPath,
            "-f", request.AudioPath,
            "-l", string.IsNullOrWhiteSpace(request.Language) ? "auto" : request.Language,
            "-osrt",
            "-of", request.OutputBasePath,
            // 每个 VAD 分片转写完立刻打印该条 SRT：既是实时消费格式，也提供真实进度位置。
            "--flush-after", "1",
            "-pp"
        };

        if (request.UseVad)
        {
            arguments.Add("--vad");
        }

        // 设备：默认不传，交给 crispasr 自选（有 GPU 时优先 Vulkan/CUDA）。
        if (request.Device.ForceCpu)
        {
            arguments.Add("--no-gpu");
        }
        else if (request.Device.GpuIndex is { } gpuIndex)
        {
            arguments.Add("-dev");
            arguments.Add(gpuIndex.ToString(CultureInfo.InvariantCulture));
        }

        if (!string.IsNullOrWhiteSpace(request.AlignerPath) && File.Exists(request.AlignerPath))
        {
            arguments.Add("-am");
            arguments.Add(request.AlignerPath);
        }

        return arguments;
    }

    /// <summary>解析形如 <c>[00:00:07.940 --&gt; 00:00:10.760]</c> 的分片时间码。</summary>
    private static bool TryMatchTimecodeLine(string line, out string start, out string end)
    {
        var match = TimecodeLinePattern().Match(line);
        if (!match.Success)
        {
            start = string.Empty;
            end = string.Empty;
            return false;
        }

        start = match.Groups["start"].Value;
        end = match.Groups["end"].Value;
        return true;
    }

    /// <summary>hh:mm:ss[,.]fff 转秒。</summary>
    private static double ParseTimecode(string value)
    {
        var parts = value.Replace(',', '.').Split(':');
        if (parts.Length != 3)
        {
            return 0;
        }

        var hours = int.Parse(parts[0], CultureInfo.InvariantCulture);
        var minutes = int.Parse(parts[1], CultureInfo.InvariantCulture);
        var seconds = double.Parse(parts[2], CultureInfo.InvariantCulture);
        return hours * 3600d + minutes * 60d + seconds;
    }

    private static int? TryParsePercent(string line)
    {
        var match = PercentPattern().Match(line);
        if (!match.Success)
        {
            return null;
        }

        return int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static bool IsAuxiliaryFile(string fileName)
    {
        var name = fileName.ToLowerInvariant();
        return name.Contains("aligner", StringComparison.Ordinal)
               || name.Contains("tokenizer", StringComparison.Ordinal)
               || name.Contains("imatrix", StringComparison.Ordinal)
               || name.Contains("vad", StringComparison.Ordinal);
    }

    private static int QuantizationRank(string fileName)
    {
        var name = fileName.ToLowerInvariant();
        return name.Contains("q4_k", StringComparison.Ordinal) ? 0
            : name.Contains("q5_k", StringComparison.Ordinal) ? 1
            : name.Contains("q5_0", StringComparison.Ordinal) ? 2
            : name.Contains("q6_k", StringComparison.Ordinal) ? 3
            : name.Contains("q8_0", StringComparison.Ordinal) ? 4
            : 5;
    }

    private static string ErrorTail(Queue<string> errorTail)
    {
        lock (errorTail)
        {
            return errorTail.Count == 0
                ? "无错误输出。"
                : string.Join(" | ", errorTail);
        }
    }

    private static string Quote(string value)
        => value.Contains(' ', StringComparison.Ordinal) ? $"\"{value}\"" : value;

    private static void TryKill(Process process)
    {
        try
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
        }
    }

    /// <summary>单调递增的进度上报：估算曲线与真实进度混用时只前进不后退。</summary>
    private sealed class ProgressReporter(IProgress<double>? progress)
    {
        private readonly object _gate = new();
        private double _last = -1;
        private bool _hasReal;

        /// <summary>是否已经收到过引擎给出的真实进度（分片时间码或百分比）。</summary>
        public bool HasRealProgress
        {
            get
            {
                lock (_gate)
                {
                    return _hasReal;
                }
            }
        }

        public void ReportReal(double percent)
        {
            lock (_gate)
            {
                _hasReal = true;
            }

            Report(percent);
        }

        public void ReportEstimate(double percent)
        {
            if (HasRealProgress)
            {
                return;
            }

            Report(percent);
        }

        public void Complete()
        {
            lock (_gate)
            {
                if (_last >= 100)
                {
                    return;
                }

                _last = 100;
            }

            progress?.Report(100);
        }

        private void Report(double percent)
        {
            var value = Math.Clamp(percent, 0, 99);
            if (double.IsNaN(value))
            {
                return;
            }

            lock (_gate)
            {
                if (value <= _last + 0.5)
                {
                    return;
                }

                _last = value;
            }

            progress?.Report(value);
        }
    }

    [GeneratedRegex(@"(\d{1,3})\s*%", RegexOptions.CultureInvariant)]
    private static partial Regex PercentPattern();

    [GeneratedRegex(@"(?<start>\d{1,2}:\d{2}:\d{2}[,.]\d{1,3})\s*-+>\s*(?<end>\d{1,2}:\d{2}:\d{2}[,.]\d{1,3})",
        RegexOptions.CultureInvariant)]
    private static partial Regex TimecodeLinePattern();
}
