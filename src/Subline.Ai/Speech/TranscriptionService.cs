using System.Diagnostics;
using System.Text;
using Subline.Core;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Speech;

public sealed class TranscriptionService : ITranscriptionService, IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, IAsrEngine> _engines = new(StringComparer.OrdinalIgnoreCase);
    private readonly PunctuationRestorer _punctuation;
    private readonly SpeechEnhancer _enhancer;

    public TranscriptionService(PunctuationRestorer punctuation, SpeechEnhancer enhancer)
    {
        _punctuation = punctuation;
        _enhancer = enhancer;
    }

    public bool IsModelAvailable(string modelDirectory) =>
        Directory.Exists(modelDirectory)
        && (SenseVoiceEngine.ResolveModelPath(modelDirectory) is not null
            || TransducerEngine.ResolveModelPaths(modelDirectory) is not null);

    public bool IsModelAvailable(string modelDirectory, string modelId)
    {
        if (!Directory.Exists(modelDirectory))
        {
            return false;
        }

        return AsrModelCatalog.ResolveEngineKind(modelId) == AsrEngineKind.Transducer
            ? TransducerEngine.ResolveModelPaths(modelDirectory) is not null
            : SenseVoiceEngine.ResolveModelPath(modelDirectory) is not null;
    }

    public async Task<TranscriptionResult> TranscribeAsync(TranscriptionRequest request,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (!File.Exists(request.SourcePath))
        {
            throw new FileNotFoundException("源文件不存在。", request.SourcePath);
        }

        if (!IsModelAvailable(request.ModelDirectory, request.ModelId))
        {
            throw new DirectoryNotFoundException($"未找到 ASR 模型目录：{request.ModelDirectory}");
        }

        if (string.IsNullOrWhiteSpace(request.FfmpegPath) || !File.Exists(request.FfmpegPath))
        {
            throw new FileNotFoundException("未找到 ffmpeg，无法解码音频。", request.FfmpegPath ?? string.Empty);
        }

        var trace = request.Trace;
        var stopwatch = Stopwatch.StartNew();

        trace?.Section("语音识别");
        trace?.Write($"源文件：{request.SourcePath}");
        trace?.Write($"模型：{request.ModelId} · 目录：{request.ModelDirectory}");
        trace?.Write($"语言：{request.Language} · VAD：{request.UseVad} · 语音增强：{request.EnhanceSpeech}"
            + $" · 每行字数上限：{request.MaxCharsPerLine} · 标点写入正文：{request.PunctuationWriteToText}");

        var decodeProgress = new Progress<double>(value => progress?.Report(value * 28));
        var audio = await FfmpegPcmDecoder.DecodeAsync(request.SourcePath, request.FfmpegPath,
            decodeProgress, cancellationToken, trace).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(30);
        trace?.Write($"音频就绪：{audio.Duration}（解码累计 {stopwatch.Elapsed.TotalSeconds:0.00}s）");

        if (request.EnhanceSpeech)
        {
            progress?.Report(32);
            var enhanced = await Task.Run(
                    () => _enhancer.Enhance(audio.Samples, audio.SampleRate, cancellationToken),
                    cancellationToken)
                .ConfigureAwait(false);
            audio = new DecodedAudio(enhanced.Samples, enhanced.SampleRate);
            progress?.Report(38);
            trace?.Write($"语音增强完成（累计 {stopwatch.Elapsed.TotalSeconds:0.00}s）");
        }

        var (segmenter, vadMode) = SpeechSegmenterFactory.Create(request.UseVad);
        IReadOnlyList<SpeechRange> ranges;
        try
        {
            ranges = segmenter.Segment(audio.Samples, audio.SampleRate);
        }
        finally
        {
            (segmenter as IDisposable)?.Dispose();
        }

        if (ranges.Count == 0)
        {
            vadMode = "off";
            ranges = new[] { new SpeechRange(0, audio.Duration.TotalSeconds) };
        }

        progress?.Report(40);
        trace?.Write($"分段：{vadMode} · {ranges.Count} 段（累计 {stopwatch.Elapsed.TotalSeconds:0.00}s）");

        var engine = GetEngine(request.ModelDirectory, request.ModelId, request.Language);
        var recognized = new List<RecognizedSegment>(ranges.Count);
        var recognizeStarted = stopwatch.Elapsed;

        for (var i = 0; i < ranges.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var range = ranges[i];
            var offset = Math.Clamp((int)(range.StartSeconds * audio.SampleRate), 0, audio.Samples.Length);
            var length = Math.Clamp((int)(range.Duration * audio.SampleRate), 0, audio.Samples.Length - offset);
            if (length <= 0)
            {
                continue;
            }

            var slice = new float[length];
            Array.Copy(audio.Samples, offset, slice, 0, length);

            var segmentStarted = stopwatch.Elapsed;
            var text = engine.Recognize(slice, audio.SampleRate);
            trace?.Write($"[{i + 1}/{ranges.Count}] {range.StartSeconds:0.00}-{range.EndSeconds:0.00}s"
                + $" ({(stopwatch.Elapsed - segmentStarted).TotalMilliseconds:0}ms) {text}");

            if (!string.IsNullOrWhiteSpace(text))
            {
                recognized.Add(new RecognizedSegment(range.StartSeconds, range.EndSeconds, text));
            }

            progress?.Report(40 + 50d * (i + 1) / ranges.Count);
        }

        progress?.Report(90);
        trace?.Write($"识别完成：{recognized.Count} 条有效片段"
            + $"（识别耗时 {(stopwatch.Elapsed - recognizeStarted).TotalSeconds:0.00}s）");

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
        var subtitlePath = Path.Combine(request.OutputDirectory, stem + ".srt");
        var textPath = Path.Combine(request.OutputDirectory, stem + ".txt");

        await SubtitleWriter.WriteAsync(subtitlePath, textPath, cues, cancellationToken).ConfigureAwait(false);

        progress?.Report(100);
        trace?.Write($"字幕已写出：{subtitlePath}（{cues.Count} 条，总计 {stopwatch.Elapsed.TotalSeconds:0.00}s）");

        return new TranscriptionResult(subtitlePath, textPath, cues.Count, audio.Duration, vadMode, cues);
    }

    private PunctuationSource ResolvePunctuationSource(string modelId)
    {
        if (AsrModelCatalog.SupportsNativePunctuation(modelId))
        {
            return PunctuationSource.Native;
        }

        return _punctuation.ModelFileExists ? PunctuationSource.External : PunctuationSource.None;
    }

    private IAsrEngine GetEngine(string modelDirectory, string modelId, string language)
    {
        var key = $"{modelId}|{modelDirectory}|{language}";
        lock (_gate)
        {
            if (_engines.TryGetValue(key, out var existing))
            {
                return existing;
            }

            IAsrEngine created = AsrModelCatalog.ResolveEngineKind(modelId) == AsrEngineKind.Transducer
                ? new TransducerEngine(modelDirectory, AsrModelCatalog.ResolveModelType(modelId))
                : new SenseVoiceEngine(modelDirectory, language);
            _engines[key] = created;
            return created;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            foreach (var engine in _engines.Values)
            {
                (engine as IDisposable)?.Dispose();
            }

            _engines.Clear();
        }
    }
}