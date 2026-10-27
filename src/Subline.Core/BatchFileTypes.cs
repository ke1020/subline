namespace Subline.Core;

public static class BatchFileTypes
{
    private static readonly string[] VideoList =
    {
        ".mp4", ".mkv", ".mov", ".avi", ".webm", ".m4v", ".ts", ".flv", ".wmv"
    };

    private static readonly string[] AudioList =
    {
        ".wav", ".mp3", ".m4a", ".flac", ".aac", ".ogg", ".opus", ".wma"
    };

    private static readonly string[] SubtitleList =
    {
        ".ass", ".srt", ".ssa", ".vtt"
    };

    private static readonly HashSet<string> VideoExtensions = new(VideoList, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> AudioExtensions = new(AudioList, StringComparer.OrdinalIgnoreCase);
    private static readonly HashSet<string> SubtitleExtensions = new(SubtitleList, StringComparer.OrdinalIgnoreCase);

    /// <summary>视频扩展名（含点，按展示顺序）；界面上的「支持格式」说明直接取它。</summary>
    public static IReadOnlyList<string> VideoExtensionsOrdered { get; } = VideoList;

    public static IReadOnlyList<string> AudioExtensionsOrdered { get; } = AudioList;

    public static IReadOnlyList<string> SubtitleExtensionsOrdered { get; } = SubtitleList;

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