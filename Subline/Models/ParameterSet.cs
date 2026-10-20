namespace Subline.Models;

public sealed class ParameterSet
{
    public Dictionary<string, bool> Ops { get; } = new();
    public Dictionary<string, string> Values { get; } = new();
    public List<SegmentRange> Segments { get; } = new();
}

public sealed class FileOverrides
{
    public Dictionary<string, bool> Ops { get; } = new();
    public Dictionary<string, string> Values { get; } = new();
    public List<SegmentRange>? Segments { get; set; }

    public bool Has(string key) => key == ParamKeys.Segments ? Segments is not null : Values.ContainsKey(key);

    public int Count => Ops.Count + Values.Count + (Segments is null ? 0 : 1);

    public void Clear()
    {
        Ops.Clear();
        Values.Clear();
        Segments = null;
    }
}

public static class ParamKeys
{
    public const string Segments = "segments";
}