namespace Subline.Core;

public sealed class FfmpegOptions
{
    public string? FfmpegPath { get; set; }
    public string? FfprobePath { get; set; }
    public TimeSpan VersionProbeTimeout { get; set; } = TimeSpan.FromSeconds(5);
    public TimeSpan CancellationGracePeriod { get; set; } = TimeSpan.FromSeconds(3);
    public int ErrorTailLines { get; set; } = 200;
}