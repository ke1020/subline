namespace Subline.Core;

public static class BatchFileTypes
{
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".avi", ".webm", ".m4v", ".ts", ".flv", ".wmv"
    };

    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".mp3", ".m4a", ".flac", ".aac", ".ogg", ".opus", ".wma"
    };

    private static readonly HashSet<string> SubtitleExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ass", ".srt", ".ssa", ".vtt"
    };

    public static IReadOnlyList<string> MediaPatterns { get; } = new[]
    {
        "*.mp4", "*.mkv", "*.mov", "*.avi", "*.webm", "*.m4v", "*.ts", "*.flv", "*.wmv",
        "*.wav", "*.mp3", "*.m4a", "*.flac", "*.aac", "*.ogg", "*.opus", "*.wma",
        "*.ass", "*.srt", "*.ssa", "*.vtt"
    };

    /// <summary>音视频扩展名（不含字幕），用于「载入媒体」这类纯媒体选择场景。</summary>
    public static IReadOnlyList<string> AudioVideoPatterns { get; } =
        VideoExtensions.Concat(AudioExtensions).Select(extension => "*" + extension).ToList();

    public static BatchFileType? FromPath(string path)
    {
        var extension = Path.GetExtension(path);
        if (string.IsNullOrEmpty(extension))
        {
            return null;
        }

        if (VideoExtensions.Contains(extension))
        {
            return BatchFileType.Video;
        }

        if (AudioExtensions.Contains(extension))
        {
            return BatchFileType.Audio;
        }

        if (SubtitleExtensions.Contains(extension))
        {
            return BatchFileType.Subtitle;
        }

        return null;
    }
}