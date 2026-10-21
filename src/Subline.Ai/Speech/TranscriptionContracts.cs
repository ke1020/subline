namespace Subline.Ai.Speech;

public sealed record TranscriptionRequest(
    string SourcePath,
    string ModelDirectory,
    string OutputDirectory,
    string Language = "auto",
    bool UseVad = true,
    int MaxCharsPerLine = 22,
    string? FfmpegPath = null);

public sealed record TranscriptionResult(
    string SubtitlePath,
    string TextPath,
    int CueCount,
    TimeSpan Duration,
    string VadMode);

public interface ITranscriptionService
{
    bool IsModelAvailable(string modelDirectory);

    Task<TranscriptionResult> TranscribeAsync(
        TranscriptionRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken);
}