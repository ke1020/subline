using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Subline.Ai.Speech;

namespace Subline.Ai.Subtitles;

/// <summary>读取 SRT / ASS(SSA) 字幕并归一化为 <see cref="SubtitleCue"/> 列表。</summary>
public static class SubtitleDocumentReader
{
    private const string SrtPattern =
        @"^\s*(?<sh>\d+):(?<sm>\d{1,2}):(?<ss>\d{1,2})[,.:](?<sf>\d{1,3})\s*-+>\s*" +
        @"(?<eh>\d+):(?<em>\d{1,2}):(?<es>\d{1,2})[,.:](?<ef>\d{1,3})";

    private static readonly Regex SrtTimecode = new(SrtPattern, RegexOptions.Compiled);
    private static readonly Regex AssOverrideTag = new(@"\{[^}]*\}", RegexOptions.Compiled);

    public static bool Supports(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        return Path.GetExtension(path) is { Length: > 1 } extension
               && (extension.Equals(".srt", StringComparison.OrdinalIgnoreCase)
                   || extension.Equals(".ass", StringComparison.OrdinalIgnoreCase)
                   || extension.Equals(".ssa", StringComparison.OrdinalIgnoreCase));
    }

    public static async Task<IReadOnlyList<SubtitleCue>> ReadAsync(string path, CancellationToken cancellationToken)
    {
        var content = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
        return Parse(path, content);
    }

    public static IReadOnlyList<SubtitleCue> Parse(string path, string content)
    {
        if (string.IsNullOrEmpty(content))
        {
            return Array.Empty<SubtitleCue>();
        }

        content = content.TrimStart('\uFEFF');
        var extension = Path.GetExtension(path);

        return extension.Equals(".ass", StringComparison.OrdinalIgnoreCase)
               || extension.Equals(".ssa", StringComparison.OrdinalIgnoreCase)
            ? ParseAss(content)
            : ParseSrt(content);
    }

    private static IReadOnlyList<SubtitleCue> ParseSrt(string content)
    {
        var lines = SplitLines(content);
        var cues = new List<SubtitleCue>();
        var cursor = 0;

        while (cursor < lines.Length)
        {
            var line = lines[cursor].Trim();
            if (line.Length == 0)
            {
                cursor++;
                continue;
            }

            Match match;
            if (SrtTimecode.Match(line) is { Success: true } inline)
            {
                match = inline;
                cursor++;
            }
            else if (IsIndexLine(line) && cursor + 1 < lines.Length
                                       && SrtTimecode.Match(lines[cursor + 1].Trim()) is { Success: true } next)
            {
                match = next;
                cursor += 2;
            }
            else
            {
                cursor++;
                continue;
            }

            var body = new StringBuilder();
            while (cursor < lines.Length)
            {
                var part = lines[cursor].Trim();
                if (part.Length == 0)
                {
                    cursor++;
                    break;
                }

                // 缺少空行分隔时，遇到下一条的字幕头即视为当前条结束。
                if (SrtTimecode.IsMatch(part) || (IsIndexLine(part) && cursor + 1 < lines.Length
                        && SrtTimecode.IsMatch(lines[cursor + 1].Trim())))
                {
                    break;
                }

                cursor++;
                if (body.Length > 0)
                {
                    body.Append(' ');
                }

                body.Append(part);
            }

            AddCue(cues, ReadSrtTime(match), ReadSrtTime(match, end: true), body.ToString());
        }

        return cues;
    }

    private static IReadOnlyList<SubtitleCue> ParseAss(string content)
    {
        var lines = SplitLines(content);
        var cues = new List<SubtitleCue>();
        var inEvents = false;
        string[]? format = null;

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0)
            {
                continue;
            }

            if (line.StartsWith('['))
            {
                inEvents = line.StartsWith("[Events]", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            if (!inEvents)
            {
                continue;
            }

            if (line.StartsWith("Format:", StringComparison.OrdinalIgnoreCase))
            {
                format = line[7..].Split(',').Select(part => part.Trim()).ToArray();
                continue;
            }

            if (!line.StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var fields = SplitAssFields(line[9..].Trim());
            if (fields.Length < 3)
            {
                continue;
            }

            var startIndex = FieldIndex(format, "Start", 1);
            var endIndex = FieldIndex(format, "End", 2);
            var textIndex = FieldIndex(format, "Text", 9);

            if (startIndex >= fields.Length || endIndex >= fields.Length || textIndex >= fields.Length)
            {
                continue;
            }

            if (!TryParseAssTime(fields[startIndex], out var start)
                || !TryParseAssTime(fields[endIndex], out var end))
            {
                continue;
            }

            AddCue(cues, start, end, CleanAssText(fields[textIndex]));
        }

        return cues;
    }

    private static string[] SplitAssFields(string payload)
    {
        var parts = payload.Split(',');
        if (parts.Length <= 10)
        {
            return parts;
        }

        var head = parts[..9];
        var text = string.Join(',', parts[9..]);
        return head.Append(text).ToArray();
    }

    private static int FieldIndex(string[]? format, string name, int fallback)
    {
        if (format is null)
        {
            return fallback;
        }

        for (var i = 0; i < format.Length; i++)
        {
            if (format[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return fallback;
    }

    private static string CleanAssText(string text)
    {
        text = AssOverrideTag.Replace(text, string.Empty);
        text = text.Replace("\\N", " ", StringComparison.Ordinal)
            .Replace("\\n", " ", StringComparison.Ordinal)
            .Replace("\\h", " ", StringComparison.Ordinal);
        return text.Trim();
    }

    private static bool TryParseAssTime(string text, out TimeSpan value)
    {
        value = TimeSpan.Zero;
        var parts = text.Trim().Split(':');
        if (parts.Length < 3)
        {
            return false;
        }

        if (!int.TryParse(parts[^3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var hours)
            || !int.TryParse(parts[^2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var minutes)
            || !double.TryParse(parts[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            return false;
        }

        if (hours < 0 || minutes < 0 || seconds < 0)
        {
            return false;
        }

        value = TimeSpan.FromSeconds(hours * 3600d + minutes * 60d + seconds);
        return true;
    }

    private static bool IsIndexLine(string line)
        => int.TryParse(line, NumberStyles.Integer, CultureInfo.InvariantCulture, out _);

    private static TimeSpan ReadSrtTime(Match match, bool end = false)
    {
        var prefix = end ? "e" : "s";
        var hours = int.Parse(match.Groups[prefix + "h"].Value, CultureInfo.InvariantCulture);
        var minutes = int.Parse(match.Groups[prefix + "m"].Value, CultureInfo.InvariantCulture);
        var seconds = int.Parse(match.Groups[prefix + "s"].Value, CultureInfo.InvariantCulture);
        var fraction = match.Groups[prefix + "f"].Value;
        var milliseconds = fraction.Length switch
        {
            1 => int.Parse(fraction, CultureInfo.InvariantCulture) * 100,
            2 => int.Parse(fraction, CultureInfo.InvariantCulture) * 10,
            _ => int.Parse(fraction[..3], CultureInfo.InvariantCulture)
        };

        return new TimeSpan(0, hours, minutes, seconds, milliseconds);
    }

    private static void AddCue(List<SubtitleCue> cues, TimeSpan start, TimeSpan end, string text)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        if (start < TimeSpan.Zero)
        {
            start = TimeSpan.Zero;
        }

        if (end <= start)
        {
            end = start + TimeSpan.FromMilliseconds(100);
        }

        cues.Add(new SubtitleCue(start, end, text));
    }

    private static string[] SplitLines(string content)
        => content.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Split('\n');
}
