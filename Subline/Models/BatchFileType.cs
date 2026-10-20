namespace Subline.Models;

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
    Stale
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