using System.Globalization;
using System.Text;

namespace Subline.Ai.Speech;

public sealed record RecognizedSegment(double StartSeconds, double EndSeconds, string Text);

public sealed record SubtitleCue(TimeSpan Start, TimeSpan End, string Text);

public static class SubtitleWriter
{
    private const double SentenceGapSeconds = 0.8;
    private const double StretchFactor = 1.2;
    private const double MinTailFactor = 0.4;
    private const double MaxMergeFactor = 1.6;
    private const string StrongBreaks = "。！？!?…；;";
    private const string WeakBreaks = "，、,；;：: ";

    private static readonly char[] ClosingChars = { '"', '”', '’', '」', '』', '）', ')', '】', '》', '〉' };

    public static IReadOnlyList<SubtitleCue> BuildCues(IReadOnlyList<RecognizedSegment> segments, int maxChars)
    {
        maxChars = Math.Clamp(maxChars, 8, 120);
        var cues = new List<SubtitleCue>();

        foreach (var block in MergeToSentences(segments))
        {
            AppendBlockCues(cues, block, maxChars);
        }

        return cues;
    }

    public static string ToSrt(IReadOnlyList<SubtitleCue> cues)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < cues.Count; i++)
        {
            var cue = cues[i];
            builder.Append(i + 1).Append('\n');
            builder.Append(FormatTime(cue.Start)).Append(" --> ").Append(FormatTime(cue.End)).Append('\n');
            builder.Append(cue.Text).Append("\n\n");
        }

        return builder.ToString();
    }

    public static string ToPlainText(IReadOnlyList<SubtitleCue> cues)
    {
        var builder = new StringBuilder();
        foreach (var cue in cues)
        {
            builder.AppendLine(cue.Text);
        }

        return builder.ToString();
    }

    private static void AppendBlockCues(List<SubtitleCue> cues, SentenceBlock block, int maxChars)
    {
        if (block.Text.Length <= SoftLimit(maxChars))
        {
            AddCue(cues, block.StartSeconds, block.EndSeconds, block.Text);
            return;
        }

        var buffer = new List<RecognizedSegment>();
        var bufferChars = 0;

        foreach (var part in block.Parts)
        {
            if (buffer.Count > 0 && bufferChars + part.Text.Length > maxChars)
            {
                AppendPartCues(cues, buffer, maxChars);
                buffer.Clear();
                bufferChars = 0;
            }

            buffer.Add(part);
            bufferChars += part.Text.Length;
        }

        if (buffer.Count > 0)
        {
            AppendPartCues(cues, buffer, maxChars);
        }
    }

    private static void AppendPartCues(List<SubtitleCue> cues, IReadOnlyList<RecognizedSegment> parts, int maxChars)
    {
        var text = JoinParts(parts);
        if (text.Length == 0)
        {
            return;
        }

        var start = parts[0].StartSeconds;
        var end = parts[^1].EndSeconds;
        if (end <= start)
        {
            end = start + 0.1;
        }

        var chunks = SplitText(text, maxChars);
        var totalChars = chunks.Sum(c => c.Length);
        if (totalChars == 0)
        {
            return;
        }

        var duration = Math.Max(0.1, end - start);
        var cursor = start;
        foreach (var chunk in chunks)
        {
            var next = cursor + duration * chunk.Length / totalChars;
            AddCue(cues, cursor, next, chunk);
            cursor = next;
        }
    }

    private static void AddCue(List<SubtitleCue> cues, double start, double end, string text)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        start = Math.Max(0, start);
        end = Math.Max(start + 0.1, end);
        cues.Add(new SubtitleCue(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), text));
    }

    private static IEnumerable<SentenceBlock> MergeToSentences(IReadOnlyList<RecognizedSegment> segments)
    {
        var parts = new List<RecognizedSegment>();

        foreach (var segment in segments)
        {
            if (string.IsNullOrWhiteSpace(segment.Text))
            {
                continue;
            }

            if (parts.Count > 0)
            {
                var current = parts[^1];
                var gap = segment.StartSeconds - current.EndSeconds;
                if (gap > SentenceGapSeconds || EndsSentence(current.Text))
                {
                    yield return CreateBlock(parts);
                    parts.Clear();
                }
            }

            parts.Add(segment);
        }

        if (parts.Count > 0)
        {
            yield return CreateBlock(parts);
        }
    }

    private static SentenceBlock CreateBlock(List<RecognizedSegment> parts)
    {
        var snapshot = parts.ToArray();
        var end = snapshot[0].EndSeconds;
        foreach (var part in snapshot)
        {
            end = Math.Max(end, part.EndSeconds);
        }

        return new SentenceBlock(snapshot[0].StartSeconds, end, JoinParts(snapshot), snapshot);
    }

    private static string JoinParts(IReadOnlyList<RecognizedSegment> parts)
    {
        var text = parts[0].Text;
        for (var i = 1; i < parts.Count; i++)
        {
            text = JoinText(text, parts[i].Text);
        }

        return text.Trim();
    }

    private static bool EndsSentence(string text)
    {
        var trimmed = text.TrimEnd(ClosingChars);
        if (trimmed.Length == 0)
        {
            return false;
        }

        return StrongBreaks.Contains(trimmed[^1]);
    }

    private static string JoinText(string left, string right)
    {
        left = left.TrimEnd();
        right = right.TrimStart();
        if (left.Length == 0)
        {
            return right;
        }

        if (right.Length == 0)
        {
            return left;
        }

        return IsAsciiWord(left[^1]) && IsAsciiWord(right[0]) ? left + " " + right : left + right;
    }

    private static bool IsAsciiWord(char value) =>
        value < 128 && (char.IsLetterOrDigit(value) || value is '\'' or '-');

    private static string FormatTime(TimeSpan value)
    {
        var totalMilliseconds = (long)Math.Round(value.TotalMilliseconds);
        if (totalMilliseconds < 0)
        {
            totalMilliseconds = 0;
        }

        var time = TimeSpan.FromMilliseconds(totalMilliseconds);
        return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00},{3:000}",
            (int)time.TotalHours, time.Minutes, time.Seconds, time.Milliseconds);
    }

    private static int SoftLimit(int maxChars) => Math.Max(maxChars, (int)Math.Ceiling(maxChars * StretchFactor));

    private static List<string> SplitText(string text, int maxChars)
    {
        var chunks = new List<string>();
        foreach (var sentence in SplitSentences(text))
        {
            AppendChunks(chunks, sentence, maxChars);
        }

        return chunks;
    }

    private static IEnumerable<string> SplitSentences(string text)
    {
        var builder = new StringBuilder();
        foreach (var character in text.Trim())
        {
            builder.Append(character);
            if (StrongBreaks.Contains(character))
            {
                yield return builder.ToString();
                builder.Clear();
            }
        }

        if (builder.Length > 0)
        {
            yield return builder.ToString();
        }
    }

    private static void AppendChunks(List<string> chunks, string text, int maxChars)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        var softLimit = SoftLimit(maxChars);
        if (text.Length <= softLimit)
        {
            chunks.Add(text);
            return;
        }

        var cut = FindBreak(text, Math.Max(1, (int)(maxChars * 0.6)), softLimit);
        if (cut <= 0)
        {
            cut = text.Length <= maxChars * 2
                ? (int)Math.Ceiling(text.Length / 2.0)
                : Math.Min(text.Length, maxChars);
        }

        var tail = text[cut..].Trim();
        if (tail.Length > 0 && tail.Length < maxChars * MinTailFactor && text.Length <= maxChars * MaxMergeFactor)
        {
            chunks.Add(text);
            return;
        }

        var head = text[..cut].Trim();
        if (head.Length > 0)
        {
            chunks.Add(head);
        }

        if (tail.Length > 0)
        {
            AppendChunks(chunks, tail, maxChars);
        }
    }

    private static int FindBreak(string text, int minCut, int maxCut)
    {
        for (var i = Math.Min(maxCut, text.Length) - 1; i >= minCut; i--)
        {
            if (WeakBreaks.Contains(text[i]))
            {
                return i + 1;
            }
        }

        return 0;
    }

    private sealed record SentenceBlock(double StartSeconds, double EndSeconds, string Text,
        IReadOnlyList<RecognizedSegment> Parts);
}