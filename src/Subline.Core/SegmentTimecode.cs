using System;
using System.Collections.Generic;

namespace Subline.Core;

public static class SegmentTimecode
{
    private static readonly char[] RangeSeparators = { '-', '–', '—', '~', '→', ',', '，' };
    private static readonly char[] ListSeparators = { ';', '；', '\n', '\r' };

    public static string Format(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
        {
            value = TimeSpan.Zero;
        }

        var hours = (int)value.TotalHours;
        return value.Milliseconds > 0
            ? $"{hours:00}:{value.Minutes:00}:{value.Seconds:00}.{value.Milliseconds:000}"
            : $"{hours:00}:{value.Minutes:00}:{value.Seconds:00}";
    }

    public static bool TryParseRanges(string? text, out List<(TimeSpan Start, TimeSpan End)> ranges)
    {
        ranges = new List<(TimeSpan Start, TimeSpan End)>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var groups = text.Split(ListSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var group in groups)
        {
            if (!TryParseRange(group, out var start, out var end))
            {
                ranges.Clear();
                return false;
            }

            ranges.Add((start, end));
        }

        return ranges.Count > 0;
    }

    public static bool TryParseRange(string? text, out TimeSpan start, out TimeSpan end)
    {
        start = TimeSpan.Zero;
        end = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Split(RangeSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 2 &&
            MediaParameterResolver.TryParseTimecode(parts[0], out start) &&
            MediaParameterResolver.TryParseTimecode(parts[1], out end))
        {
            return true;
        }

        var tokens = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return tokens.Length == 2 &&
               MediaParameterResolver.TryParseTimecode(tokens[0], out start) &&
               MediaParameterResolver.TryParseTimecode(tokens[1], out end);
    }
}