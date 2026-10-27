namespace Subline.Core;

public enum BatchFileType
{
    Video,
    Audio,
    Subtitle
}

public enum BatchStatus
{
    Pending,
    Running,
    Done,
    Failed,
    Stale,

    /// <summary>用户主动取消了正在执行的任务，需要重试或重新入队才能继续。</summary>
    Cancelled
}

public sealed class SegmentRange
{
    public SegmentRange(string start, string end)
    {
        Start = start;
        End = end;
    }

    public string Start { get; set; }
    public string End { get; set; }

    public SegmentRange Clone() => new(Start, End);
}