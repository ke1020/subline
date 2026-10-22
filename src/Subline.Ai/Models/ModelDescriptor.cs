namespace Subline.Ai.Models;

public enum ModelArchiveKind
{
    TarBz2,
    Zip
}

public enum ModelKind
{
    Asr,
    Punctuation,
    Tts
}

public sealed record ModelDescriptor(
    string Id,
    string Name,
    string Priority,
    IReadOnlyList<string> Languages,
    bool IsStreaming,
    string Quantization,
    long SizeBytes,
    string FileName,
    ModelArchiveKind Archive,
    IReadOnlyList<string> DownloadUrls,
    IReadOnlyDictionary<string, string> Descriptions,
    ModelKind Kind = ModelKind.Asr,
    IReadOnlyList<string>? RequiredFiles = null)
{
    public IReadOnlyList<string> RequiredFilePatterns => RequiredFiles ?? Array.Empty<string>();

    public string GetDescription(string cultureName)
    {
        if (Descriptions.TryGetValue(cultureName, out var text))
        {
            return text;
        }

        if (Descriptions.TryGetValue("zh-Hans", out var fallback))
        {
            return fallback;
        }

        return Descriptions.Values.FirstOrDefault() ?? string.Empty;
    }
}

public sealed record InstalledModelInfo(ModelDescriptor Model, long SizeBytes, string Path);

public enum ModelInstallStage
{
    Downloading,
    Extracting
}

public sealed record ModelInstallProgress(ModelInstallStage Stage, long ReceivedBytes, long TotalBytes)
{
    public double Percent => TotalBytes <= 0
        ? 0
        : Math.Clamp(ReceivedBytes * 100d / TotalBytes, 0, 100);
}