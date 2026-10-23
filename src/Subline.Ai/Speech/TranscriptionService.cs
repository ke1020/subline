using System.Text;
using Subline.Core;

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

        var decodeProgress = new Progress<double>(value => progress?.Report(value * 28));
        var audio = await FfmpegPcmDecoder.DecodeAsync(request.SourcePath, request.FfmpegPath,
            decodeProgress, cancellationToken).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(30);

        if (request.EnhanceSpeech)
        {
            progress?.Report(32);
            var enhanced = await Task.Run(
                    () => _enhancer.Enhance(audio.Samples, audio.SampleRate, cancellationToken),
                    cancellationToken)
                .ConfigureAwait(false);
            audio = new DecodedAudio(enhanced.Samples, enhanced.SampleRate);
            progress?.Report(38);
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

        var engine = GetEngine(request.ModelDirectory, request.ModelId, request.Language);
        var recognized = new List<RecognizedSegment>(ranges.Count);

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

            var text = engine.Recognize(slice, audio.SampleRate);
            if (!string.IsNullOrWhiteSpace(text))
            {
                recognized.Add(new RecognizedSegment(range.StartSeconds, range.EndSeconds, text));
            }

            progress?.Report(40 + 50d * (i + 1) / ranges.Count);
        }

        progress?.Report(90);

        var punctuation = request.Punctuation ?? ResolvePunctuationSource(request.ModelId);
        var restored = punctuation switch
        {
            PunctuationSource.Native => _punctuation.ProcessNative(
                recognized, request.Language, request.PunctuationWriteToText),
            PunctuationSource.External => _punctuation.Restore(
                recognized, request.Language, request.PunctuationWriteToText),
            _ => recognized
        };

        var cues = SubtitleWriter.BuildCues(restored, request.MaxCharsPerLine, request.Language);
        Directory.CreateDirectory(request.OutputDirectory);

        var stem = Path.GetFileNameWithoutExtension(request.SourcePath);
        var subtitlePath = Path.Combine(request.OutputDirectory, stem + ".srt");
        var textPath = Path.Combine(request.OutputDirectory, stem + ".txt");

        await SubtitleWriter.WriteAsync(subtitlePath, textPath, cues, cancellationToken).ConfigureAwait(false);

        progress?.Report(100);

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