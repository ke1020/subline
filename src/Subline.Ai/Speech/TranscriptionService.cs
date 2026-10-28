using System.Diagnostics;
using Subline.Ai.Subtitles;
using Subline.Ai.Tts;
using Subline.Core;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Speech;

public sealed class TranscriptionService : ITranscriptionService
{
    private readonly PunctuationRestorer _punctuation;
    private readonly IAudioNormalizer _audio;

    public TranscriptionService(PunctuationRestorer punctuation, IAudioNormalizer audio)
    {
        _punctuation = punctuation;
        _audio = audio;
    }

    public bool IsModelAvailable(string modelDirectory) =>
        Directory.Exists(modelDirectory)
        && CrispAsrTranscriber.ResolveModelFile(modelDirectory) is not null;

    public async Task<TranscriptionResult> TranscribeAsync(TranscriptionRequest request,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (!File.Exists(request.SourcePath))
        {
            throw new FileNotFoundException("源文件不存在。", request.SourcePath);
        }

        if (!IsModelAvailable(request.ModelDirectory))
        {
            throw new DirectoryNotFoundException($"未找到 ASR 模型目录：{request.ModelDirectory}");
        }

        if (string.IsNullOrWhiteSpace(request.FfmpegPath) || !File.Exists(request.FfmpegPath))
        {
            throw new FileNotFoundException("未找到 ffmpeg，无法解码音频。", request.FfmpegPath ?? string.Empty);
        }

        return await TranscribeWithCrispAsrAsync(request, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// crispasr 分支：整段音频解码成 16 kHz 单声道 WAV，一次进程调用拿到带时间戳的 SRT，
    /// 再走标点、断行与输出流程。
    /// </summary>
    private async Task<TranscriptionResult> TranscribeWithCrispAsrAsync(TranscriptionRequest request,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var trace = request.Trace;
        var stopwatch = Stopwatch.StartNew();

        if (string.IsNullOrWhiteSpace(request.EnginePath) || !File.Exists(request.EnginePath))
        {
            throw new FileNotFoundException(
                "未找到 crispasr 可执行文件，请先在首选项 → 通用 → 配音引擎中指定路径。",
                request.EnginePath ?? string.Empty);
        }

        var modelFile = CrispAsrTranscriber.ResolveModelFile(request.ModelDirectory)
            ?? throw new DirectoryNotFoundException($"模型目录中没有 gguf 权重：{request.ModelDirectory}");

        trace?.Section("语音识别");
        trace?.Write($"源文件：{request.SourcePath}");
        trace?.Write($"引擎：{request.EnginePath}");
        trace?.Write($"模型：{request.ModelId} · 权重：{modelFile}");
        var deviceText = request.Device.ForceCpu
            ? "CPU"
            : request.Device.GpuIndex is { } gpuIndex ? $"GPU {gpuIndex}" : "自动";

        trace?.Write($"语言：{request.Language} · VAD：{request.UseVad} · 语音增强：{request.EnhanceSpeech}"
                     + $" · 推理设备：{deviceText}");

        var tempRoot = Path.Combine(Path.GetTempPath(), "Subline", "asr", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            var normalizeProgress = new Progress<double>(value => progress?.Report(value * 30));
            var audio = await _audio.NormalizeAsync(request.SourcePath, request.FfmpegPath!, request.EnhanceSpeech,
                normalizeProgress, cancellationToken, trace).ConfigureAwait(false);

            progress?.Report(30);
            trace?.Write($"音频就绪：{audio.Duration}（规整累计 {stopwatch.Elapsed.TotalSeconds:0.00}s）");
            var wavPath = Path.Combine(tempRoot, "input.wav");
            WavFile.Write(wavPath, new WavAudio(FfmpegPcmDecoder.TargetSampleRate, 1, 16,
                ToPcm16(audio.Samples)));

            var subtitlePath = Path.Combine(tempRoot, "result");
            var recognizeProgress = new Progress<double>(value => progress?.Report(30 + value * 0.6));
            var srt = await CrispAsrTranscriber.TranscribeAsync(
                    new CrispAsrTranscribeRequest(request.EnginePath, modelFile, wavPath, subtitlePath,
                        request.Language, request.UseVad, audio.Duration, request.Device, request.AlignerPath,
                        trace),
                    recognizeProgress, cancellationToken)
                .ConfigureAwait(false);

            var cues = SubtitleDocumentReader.Parse(subtitlePath + ".srt", srt);
            var recognized = cues
                .Select(cue => new RecognizedSegment(cue.Start.TotalSeconds, cue.End.TotalSeconds, cue.Text))
                .ToList();

            progress?.Report(92);
            trace?.Write($"识别完成：{recognized.Count} 条片段（累计 {stopwatch.Elapsed.TotalSeconds:0.00}s）");

            return await CompleteAsync(request, recognized, audio.Duration, "crispasr", progress, trace,
                stopwatch, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            TryDeleteDirectory(tempRoot);
        }
    }

    /// <summary>标点处理 + 断行 + 写出 srt/txt。</summary>
    private async Task<TranscriptionResult> CompleteAsync(TranscriptionRequest request,
        IReadOnlyList<RecognizedSegment> recognized, TimeSpan duration, string vadMode,
        IProgress<double>? progress, IDebugTrace? trace, Stopwatch stopwatch, CancellationToken cancellationToken)
    {
        var punctuation = request.Punctuation ?? ResolvePunctuationSource(request.ModelId);
        var restored = punctuation switch
        {
            PunctuationSource.Native => _punctuation.ProcessNative(
                recognized, request.Language, request.PunctuationWriteToText),
            PunctuationSource.External => _punctuation.Restore(
                recognized, request.Language, request.PunctuationWriteToText),
            _ => recognized
        };

        trace?.Write($"标点来源：{punctuation}");

        var cues = SubtitleWriter.BuildCues(restored, request.MaxCharsPerLine, request.Language);
        Directory.CreateDirectory(request.OutputDirectory);

        var stem = Path.GetFileNameWithoutExtension(request.SourcePath);
        var subtitlePath = Path.Combine(request.OutputDirectory, stem + request.Format.Extension());
        var textPath = Path.Combine(request.OutputDirectory, stem + ".txt");

        await SubtitleWriter.WriteAsync(subtitlePath, textPath, cues, request.Format, cancellationToken,
                request.Style, request.FrameWidth, request.FrameHeight)
            .ConfigureAwait(false);

        progress?.Report(100);
        trace?.Write($"字幕已写出：{subtitlePath}（{cues.Count} 条，总计 {stopwatch.Elapsed.TotalSeconds:0.00}s）");

        return new TranscriptionResult(subtitlePath, textPath, cues.Count, duration, vadMode, cues);
    }

    /// <summary>float 采样（-1..1）转 16-bit PCM。</summary>
    private static byte[] ToPcm16(float[] samples)
    {
        var bytes = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var value = (int)Math.Round(Math.Clamp(samples[i], -1f, 1f) * 32767f);
            bytes[i * 2] = (byte)(value & 0xFF);
            bytes[i * 2 + 1] = (byte)((value >> 8) & 0xFF);
        }

        return bytes;
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private PunctuationSource ResolvePunctuationSource(string modelId)
    {
        if (AsrModelCatalog.SupportsNativePunctuation(modelId))
        {
            return PunctuationSource.Native;
        }

        return _punctuation.ModelFileExists ? PunctuationSource.External : PunctuationSource.None;
    }
}
