namespace Subline.Ai.Models;

public enum ModelArchiveKind
{
    TarBz2,
    Zip
}

public sealed record ModelDescriptor(
    string Id,
    string Name,
    string Priority,
    string Languages,
    bool IsStreaming,
    string Quantization,
    long SizeBytes,
    string FileName,
    ModelArchiveKind Archive,
    string DownloadUrl);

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