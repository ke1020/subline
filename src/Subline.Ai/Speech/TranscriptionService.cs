using System.Text;

namespace Subline.Ai.Speech;

public sealed class TranscriptionService : ITranscriptionService, IDisposable
{
    private readonly object _gate = new();
    private readonly Dictionary<string, SenseVoiceEngine> _engines = new(StringComparer.OrdinalIgnoreCase);
    private readonly PunctuationRestorer _punctuation;

    public TranscriptionService(PunctuationRestorer punctuation)
    {
        _punctuation = punctuation;
    }

    public bool IsModelAvailable(string modelDirectory) =>
        Directory.Exists(modelDirectory) && SenseVoiceEngine.ResolveModelPath(modelDirectory) is not null;

    public async Task<TranscriptionResult> TranscribeAsync(TranscriptionRequest request,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (!File.Exists(request.SourcePath))
        {
            throw new FileNotFoundException("源文件不存在。", request.SourcePath);
        }

        if (!IsModelAvailable(request.ModelDirectory))
        {
            throw new DirectoryNotFoundException($"未找到 SenseVoice 模型目录：{request.ModelDirectory}");
        }

        if (string.IsNullOrWhiteSpace(request.FfmpegPath) || !File.Exists(request.FfmpegPath))
        {
            throw new FileNotFoundException("未找到 ffmpeg，无法解码音频。", request.FfmpegPath ?? string.Empty);
        }

        var decodeProgress = new Progress<double>(value => progress?.Report(value * 30));
        var audio = await FfmpegPcmDecoder.DecodeAsync(request.SourcePath, request.FfmpegPath,
            decodeProgress, cancellationToken).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(30);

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

        var engine = GetEngine(request.ModelDirectory, request.Language);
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

        var restored = _punctuation.Restore(recognized, request.Language);
        var cues = SubtitleWriter.BuildCues(restored, request.MaxCharsPerLine, request.Language);
        Directory.CreateDirectory(request.OutputDirectory);

        var stem = Path.GetFileNameWithoutExtension(request.SourcePath);
        var subtitlePath = Path.Combine(request.OutputDirectory, stem + ".srt");
        var textPath = Path.Combine(request.OutputDirectory, stem + ".txt");

        await File.WriteAllTextAsync(subtitlePath, SubtitleWriter.ToSrt(cues), new UTF8Encoding(false), cancellationToken)
            .ConfigureAwait(false);
        await File.WriteAllTextAsync(textPath, SubtitleWriter.ToPlainText(cues), new UTF8Encoding(false), cancellationToken)
            .ConfigureAwait(false);

        progress?.Report(100);

        return new TranscriptionResult(subtitlePath, textPath, cues.Count, audio.Duration, vadMode);
    }

    private SenseVoiceEngine GetEngine(string modelDirectory, string language)
    {
        var key = $"{modelDirectory}|{language}";
        lock (_gate)
        {
            if (_engines.TryGetValue(key, out var existing))
            {
                return existing;
            }

            var created = new SenseVoiceEngine(modelDirectory, language);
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
                engine.Dispose();
            }

            _engines.Clear();
        }
    }
}