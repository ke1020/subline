using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Subline.Ai.Speech;
using Subline.Ai.Subtitles;
using Subline.Core;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Tts;

/// <summary>
/// 配音合成：
/// 1) 逐条字幕调用 crispasr 合成，得到独立音频与真实时长；
/// 2) 按语速统一变速（后端不支持语速参数，用 ffmpeg atempo 后处理）；
/// 3) 按对齐策略贴合字幕时间轴或回写时间轴；
/// 4) 拼接为 <c>{stem}.dub.wav</c>，时间轴被回写时另存 <c>{stem}.dub.srt</c>。
/// </summary>
public sealed class TtsSynthesisService : ITtsService
{
    private const double HybridTolerance = 0.15;
    private const double MinTempo = 0.5;
    private const double MaxTempo = 2.0;

    private static readonly Regex AssTagPattern = new(@"\{[^}]*\}", RegexOptions.Compiled);
    private static readonly Regex HtmlTagPattern = new("<[^>]*>", RegexOptions.Compiled);
    private static readonly Regex WhitespacePattern = new(@"\s+", RegexOptions.Compiled);

    private readonly ICrispAsrTtsHost _host;

    public TtsSynthesisService(ICrispAsrTtsHost host)
    {
        _host = host;
    }

    public async Task<TtsResult> SynthesizeAsync(TtsRequest request, IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(request.SourcePath))
        {
            throw new FileNotFoundException("字幕源文件不存在。", request.SourcePath);
        }

        if (!SubtitleDocumentReader.Supports(request.SourcePath))
        {
            throw new NotSupportedException($"不支持的字幕格式：{Path.GetExtension(request.SourcePath)}");
        }

        if (string.IsNullOrWhiteSpace(request.VoicePath))
        {
            throw new InvalidOperationException("未配置参考音色，请在「配音 → 音色」中选择参考音频。");
        }

        var cues = await SubtitleDocumentReader.ReadAsync(request.SourcePath, cancellationToken)
            .ConfigureAwait(false);
        if (cues.Count == 0)
        {
            throw new InvalidOperationException($"未能从字幕文件中解析出任何字幕行：{request.SourcePath}");
        }

        var trace = request.Trace;
        var stem = Path.GetFileNameWithoutExtension(request.SourcePath);
        var outputDirectory = request.OutputDirectory;
        Directory.CreateDirectory(outputDirectory);

        // 临时目录留到「服务确认可用」之后再建：此前任何一条校验失败都不应该留下空目录。
        var tempDirectory = Path.Combine(outputDirectory, ".tts", stem);

        var ffmpeg = request.FfmpegPath;
        var canTempo = !string.IsNullOrWhiteSpace(ffmpeg) && File.Exists(ffmpeg);

        trace?.Section("TTS 配音");
        trace?.Write($"源字幕：{request.SourcePath}（{cues.Count} 条）");
        trace?.Write($"模型：{request.Model.DisplayName} · backend={request.Model.Backend}");
        trace?.Write($"模型文件：{request.Model.ModelPath}");
        trace?.Write($"音色：{request.VoicePath}");
        trace?.Write($"语速：{request.SpeedRatio:0.00} · 对齐策略：{request.AlignMode}");
        trace?.Write($"变速工具：{(canTempo ? ffmpeg! : "不可用（全部按音频驱动回写时间轴）")}");

        // 降级必须留痕：任务结束的提示与任务日志都靠它判断是否要告诉用户「和所选模式不一致」。
        if (!canTempo && request.AlignMode != TtsAlignMode.Audio)
        {
            trace?.Write($"警告：未找到 ffmpeg，「{request.AlignMode}」无法变速贴合字幕槽位，"
                + "已按音频驱动回写时间轴（将另存 .dub.srt）。");
        }

        // 服务是独立进程、按需常驻，出问题时必须能回溯它是用什么参数、哪个模型拉起来的。
        var startupCommand = _host.LastCommandLine;
        if (!string.IsNullOrWhiteSpace(startupCommand))
        {
            trace?.Write($"服务启动命令：{startupCommand}");
        }

        var engineOutput = _host.LastEngineOutput;
        if (!string.IsNullOrWhiteSpace(engineOutput))
        {
            trace?.Write($"引擎输出：{engineOutput}");
        }

        var stopwatch = Stopwatch.StartNew();

        // 兜底：任务入口已按当前配置拉起/重启服务，走到这里说明服务在准备期间退出或被并发停止。
        var status = _host.Status;
        var session = _host.Session;
        if (!status.IsRunning || session is null)
        {
            throw new InvalidOperationException(
                "配音服务已退出：请重新运行任务（会自动重新拉起服务）。");
        }

        if (!string.Equals(status.ModelPath, request.Model.ModelPath, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(status.VoicePath, request.VoicePath, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                "配音服务的模型或音色与当前任务不一致：请重新运行任务（会自动重启服务）。");
        }

        var voiceName = Path.GetFileNameWithoutExtension(request.VoicePath);

        PrepareDirectory(tempDirectory);

        var bases = new List<string?>(cues.Count);
        var naturals = new List<TimeSpan>(cues.Count);

        try
        {
            var cueTotal = Math.Max(1, cues.Count);
            for (var index = 0; index < cues.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var text = NormalizeText(cues[index].Text);
                var path = Path.Combine(tempDirectory, $"{index:D4}.wav");

                // 单句合成在 GPU 上可能要几十秒，句内没有可用的进度信号。
                // 先上报本句的起点，避免长句期间进度条一直停在 0%，看起来像卡死。
                progress?.Report(2 + 88d * index / cueTotal);

                if (text.Length == 0)
                {
                    bases.Add(null);
                    naturals.Add(TimeSpan.Zero);
                    progress?.Report(2 + 88d * (index + 1) / cueTotal);
                    continue;
                }

                await _host.SynthesizeAsync(session, text, path, trace, cancellationToken)
                    .ConfigureAwait(false);

                // 模型常在首尾留下数秒静音，直接参与对齐会把整条时间轴拖长。
                var synthesized = WavFile.Read(path);
                var trimmed = TrimSilence(synthesized);
                if (trimmed.Pcm.Length != synthesized.Pcm.Length)
                {
                    WavFile.Write(path, trimmed);
                    trace?.Write($"裁剪首尾静音：{synthesized.Duration.TotalSeconds:0.00}s → "
                        + $"{trimmed.Duration.TotalSeconds:0.00}s");
                }

                var natural = trimmed.Duration;

                if (canTempo && Math.Abs(request.SpeedRatio - 1) > 0.005)
                {
                    var spedPath = Path.Combine(tempDirectory, $"{index:D4}.speed.wav");
                    if (await TryAtempoAsync(ffmpeg!, path, spedPath, request.SpeedRatio, trace, cancellationToken)
                            .ConfigureAwait(false))
                    {
                        path = spedPath;
                        natural = WavFile.Read(path).Duration;
                    }
                }

                bases.Add(path);
                naturals.Add(natural);

                progress?.Report(2 + 88d * (index + 1) / cueTotal);
            }

            progress?.Report(90);

            var plans = BuildPlan(cues, bases, naturals, request.AlignMode, canTempo);
            var placements = new List<(WavAudio Audio, TimeSpan Start)>(plans.Count);
            var total = TimeSpan.Zero;
            var stretched = 0;
            var reflowed = 0;
            var maxDrift = 0d;

            for (var index = 0; index < plans.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var plan = plans[index];
                total = Max(total, plan.Start + plan.Play);
                maxDrift = Math.Max(maxDrift, plan.Drift);

                if (plan.Stretched)
                {
                    stretched++;
                }
                else if (plan.Reflowed)
                {
                    reflowed++;
                }

                if (plan.SourcePath is null)
                {
                    continue;
                }

                WavAudio audio;

                if (plan.Stretched && Math.Abs(plan.Tempo - 1) > 0.005 && canTempo)
                {
                    var tempoPath = Path.Combine(tempDirectory, $"{index:D4}.tempo.wav");
                    audio = await TryAtempoAsync(ffmpeg!, plan.SourcePath, tempoPath, plan.Tempo, trace,
                            cancellationToken)
                        .ConfigureAwait(false)
                        ? Fit(WavFile.Read(tempoPath), plan.Play)
                        : Fit(WavFile.Read(plan.SourcePath), plan.Play);
                }
                else
                {
                    var raw = WavFile.Read(plan.SourcePath);
                    audio = plan.Stretched ? Fit(raw, plan.Play) : raw;
                }

                placements.Add((audio, plan.Start));
                progress?.Report(90 + 9d * (index + 1) / plans.Count);
            }

            if (total <= TimeSpan.Zero)
            {
                throw new InvalidOperationException("所有字幕行均为空，没有可合成的内容。");
            }

            var audioPath = Path.Combine(outputDirectory, stem + ".dub.wav");
            WavFile.WriteTimeline(audioPath, placements, total);

            string? subtitlePath = null;
            if (reflowed > 0)
            {
                subtitlePath = Path.Combine(outputDirectory, stem + ".dub.srt");
                await WriteSubtitleAsync(subtitlePath, cues, plans, cancellationToken).ConfigureAwait(false);
            }

            progress?.Report(100);
            stopwatch.Stop();

            trace?.Write($"配音完成：{audioPath}（{total:hh\\:mm\\:ss}，"
                + $"变速 {stretched} 条，回写 {reflowed} 条，最大漂移 {Math.Round(maxDrift * 100)}%）");
            trace?.Write($"总耗时：{stopwatch.Elapsed.TotalSeconds:0.00}s");

            return new TtsResult(audioPath, subtitlePath, cues.Count, total, stretched, reflowed,
                (int)Math.Round(maxDrift * 100), voiceName, canTempo);
        }
        finally
        {
            TryDeleteDirectory(tempDirectory);
        }
    }

    private static List<SegmentPlan> BuildPlan(IReadOnlyList<SubtitleCue> cues, IReadOnlyList<string?> bases,
        IReadOnlyList<TimeSpan> naturals, TtsAlignMode mode, bool canTempo)
    {
        var plans = new List<SegmentPlan>(cues.Count);
        var cursor = cues[0].Start;

        for (var index = 0; index < cues.Count; index++)
        {
            var cue = cues[index];
            var slot = cue.End > cue.Start ? cue.End - cue.Start : TimeSpan.Zero;
            var natural = naturals[index];
            var start = cue.Start > cursor ? cue.Start : cursor;
            var gap = GapAfter(cues, index);

            if (natural <= TimeSpan.Zero)
            {
                plans.Add(new SegmentPlan(start, slot, null, TimeSpan.Zero, false, 0));
                cursor = start + slot + gap;
                continue;
            }

            var drift = slot > TimeSpan.Zero
                ? Math.Abs(natural.TotalSeconds / slot.TotalSeconds - 1)
                : double.MaxValue;

            var stretch = canTempo && slot > TimeSpan.Zero && (mode switch
            {
                TtsAlignMode.Subtitle => true,
                TtsAlignMode.Audio => false,
                _ => drift <= HybridTolerance
            });

            if (stretch)
            {
                plans.Add(new SegmentPlan(start, slot, bases[index], natural, true, drift));
                cursor = start + slot + gap;
            }
            else
            {
                plans.Add(new SegmentPlan(start, natural, bases[index], natural, false, drift));
                cursor = start + natural + gap;
            }
        }

        return plans;
    }

    /// <summary>原字幕中两行之间的间隔；负间隔视为 0，避免配音越排越前。</summary>
    private static TimeSpan GapAfter(IReadOnlyList<SubtitleCue> cues, int index)
    {
        if (index + 1 >= cues.Count)
        {
            return TimeSpan.Zero;
        }

        var gap = cues[index + 1].Start - cues[index].End;
        return gap > TimeSpan.Zero ? gap : TimeSpan.Zero;
    }

    /// <summary>裁掉首尾静音，保留少量余量，避免吞掉字头与尾音。</summary>
    private static WavAudio TrimSilence(WavAudio audio, double threshold = 0.003, int headMilliseconds = 60,
        int tailMilliseconds = 120)
    {
        var blockAlign = audio.BlockAlign;
        var frames = audio.Pcm.Length / blockAlign;
        if (frames == 0)
        {
            return audio;
        }

        var limit = threshold * short.MaxValue;
        var first = -1;
        var last = -1;

        for (var frame = 0; frame < frames; frame++)
        {
            var value = BinaryPrimitives.ReadInt16LittleEndian(
                audio.Pcm.AsSpan(frame * blockAlign, sizeof(short)));
            if (Math.Abs((int)value) > limit)
            {
                if (first < 0)
                {
                    first = frame;
                }

                last = frame;
            }
        }

        if (first < 0 || last < 0)
        {
            return audio;
        }

        var head = Math.Max(0, first - headMilliseconds * audio.SampleRate / 1000);
        var tail = Math.Min(frames - 1, last + tailMilliseconds * audio.SampleRate / 1000);
        if (head == 0 && tail == frames - 1)
        {
            return audio;
        }

        var start = head * blockAlign;
        var length = (tail - head + 1) * blockAlign;
        return audio with { Pcm = audio.Pcm[start..(start + length)] };
    }

    /// <summary>裁掉尾部或补静音，使音频时长与目标槽位严格一致。</summary>
    private static WavAudio Fit(WavAudio audio, TimeSpan target)
    {
        var frames = Math.Max(0, (int)Math.Round(target.TotalSeconds * audio.SampleRate));
        var length = frames * audio.BlockAlign;
        if (length == audio.Pcm.Length)
        {
            return audio;
        }

        var pcm = new byte[length];
        Array.Copy(audio.Pcm, pcm, Math.Min(length, audio.Pcm.Length));
        return audio with { Pcm = pcm };
    }

    private static async Task<bool> TryAtempoAsync(string ffmpeg, string input, string output, double tempo,
        IDebugTrace? trace, CancellationToken cancellationToken)
    {
        var value = Math.Clamp(tempo, MinTempo, MaxTempo);

        var startInfo = new ProcessStartInfo(ffmpeg)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        // 不指定 -ar / -ac：变速段必须与未变速段保持同一采样格式，否则拼接时会因
        // 采样率不一致失败（VoxCPM2 输出 48 kHz，IndexTTS / Qwen3-TTS 输出 24 kHz）。
        foreach (var argument in new[]
                 {
                     "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
                     "-i", input,
                     "-filter:a", "atempo=" + value.ToString("0.###", CultureInfo.InvariantCulture),
                     "-c:a", "pcm_s16le",
                     output
                 })
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return false;
            }

            var error = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            if (process.ExitCode == 0 && File.Exists(output))
            {
                return true;
            }

            trace?.Write($"atempo={value:0.###} 失败（退出码 {process.ExitCode}）：{error.Trim()}");
            return false;
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            trace?.Write($"atempo 调用失败：{ex.Message}");
            return false;
        }
    }

    private static async Task WriteSubtitleAsync(string path, IReadOnlyList<SubtitleCue> cues,
        IReadOnlyList<SegmentPlan> plans, CancellationToken cancellationToken)
    {
        var builder = new StringBuilder();

        for (var index = 0; index < cues.Count; index++)
        {
            var plan = plans[index];
            var end = plan.Start + plan.Play;

            builder.Append(index + 1).Append('\n');
            builder.Append(FormatTime(plan.Start)).Append(" --> ").Append(FormatTime(end)).Append('\n');
            builder.Append(cues[index].Text.Trim()).Append("\n\n");
        }

        await File.WriteAllTextAsync(path, builder.ToString(), new UTF8Encoding(false), cancellationToken)
            .ConfigureAwait(false);
    }

    private static string FormatTime(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
        {
            value = TimeSpan.Zero;
        }

        return $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00},{value.Milliseconds:000}";
    }

    /// <summary>去掉 ASS 覆盖标签、HTML 标签与换行，避免把样式标记读进配音。</summary>
    private static string NormalizeText(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var value = AssTagPattern.Replace(text, " ");
        value = HtmlTagPattern.Replace(value, " ");
        value = value.Replace("\\N", " ", StringComparison.Ordinal)
            .Replace("\\n", " ", StringComparison.Ordinal);

        return WhitespacePattern.Replace(value, " ").Trim();
    }

    private static TimeSpan Max(TimeSpan left, TimeSpan right) => left >= right ? left : right;

    private static void PrepareDirectory(string path)
    {
        TryDeleteDirectory(path);
        Directory.CreateDirectory(path);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private sealed record SegmentPlan(
        TimeSpan Start,
        TimeSpan Play,
        string? SourcePath,
        TimeSpan Natural,
        bool Stretched,
        double Drift)
    {
        public double Tempo => Play > TimeSpan.Zero ? Natural.TotalSeconds / Play.TotalSeconds : 1;

        public bool Reflowed => !Stretched && Natural > TimeSpan.Zero;
    }
}
