using Avalonia.Media;
using Subline.Core;

namespace Subline.ViewModels;

internal static class FileVisuals
{
    private static readonly IBrush VideoAccent = Brush("#5B8CFF");
    private static readonly IBrush AudioAccent = Brush("#3DDC97");
    private static readonly IBrush SubtitleAccent = Brush("#9D6BFF");

    private static readonly IBrush VideoIconBackground = Brush("#145B8CFF");
    private static readonly IBrush AudioIconBackground = Brush("#143DDC97");
    private static readonly IBrush SubtitleIconBackground = Brush("#149D6BFF");

    private static readonly IBrush VideoIconBorder = Brush("#555B8CFF");
    private static readonly IBrush AudioIconBorder = Brush("#553DDC97");
    private static readonly IBrush SubtitleIconBorder = Brush("#559D6BFF");

    private static readonly IBrush PendingStatus = Brush("#5D6577");
    private static readonly IBrush RunningStatus = Brush("#8FB0FF");
    private static readonly IBrush DoneStatus = Brush("#3DDC97");
    private static readonly IBrush FailedStatus = Brush("#FF6B6B");
    private static readonly IBrush StaleStatus = Brush("#F5B942");

    public static IBrush Accent(BatchFileType type) => type switch
    {
        BatchFileType.Video => VideoAccent,
        BatchFileType.Audio => AudioAccent,
        _ => SubtitleAccent
    };

    public static IBrush IconBackground(BatchFileType type) => type switch
    {
        BatchFileType.Video => VideoIconBackground,
        BatchFileType.Audio => AudioIconBackground,
        _ => SubtitleIconBackground
    };

    public static IBrush IconBorder(BatchFileType type) => type switch
    {
        BatchFileType.Video => VideoIconBorder,
        BatchFileType.Audio => AudioIconBorder,
        _ => SubtitleIconBorder
    };

    public static IBrush Status(BatchStatus status) => status switch
    {
        BatchStatus.Running => RunningStatus,
        BatchStatus.Done => DoneStatus,
        BatchStatus.Failed => FailedStatus,
        BatchStatus.Stale => StaleStatus,
        BatchStatus.Cancelled => StaleStatus,
        _ => PendingStatus
    };

    public static string LabelKey(BatchFileType type) => type switch
    {
        BatchFileType.Video => "Type.Video",
        BatchFileType.Audio => "Type.Audio",
        _ => "Type.Subtitle"
    };


    private static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));
}