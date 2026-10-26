using Subline.Core;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Speech;

public enum PunctuationSource
{
    None,
    Native,
    External
}

public sealed record TranscriptionRequest(
    string SourcePath,
    string ModelDirectory,
    string OutputDirectory,
    string Language = "auto",
    bool UseVad = true,
    int MaxCharsPerLine = 0,
    string? FfmpegPath = null,
    bool PunctuationWriteToText = false,
    string ModelId = "",
    PunctuationSource? Punctuation = null,
    bool EnhanceSpeech = false,
    IDebugTrace? Trace = null,
    string?     EnginePath = null,
    string? AlignerPath = null,
    AsrInferenceDevice Device = default,
    SubtitleFormat Format = SubtitleFormat.Srt,
    SubtitleStyle? Style = null);

public sealed record TranscriptionResult(
    string SubtitlePath,
    string TextPath,
    int CueCount,
    TimeSpan Duration,
    string VadMode,
    IReadOnlyList<SubtitleCue> Cues);

public interface IAsrEngine
{
    string Recognize(float[] samples, int sampleRate);
}

public interface ITranscriptionService
{
    bool IsModelAvailable(string modelDirectory);

    bool IsModelAvailable(string modelDirectory, string modelId);

    Task<TranscriptionResult> TranscribeAsync(
        TranscriptionRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken);
}