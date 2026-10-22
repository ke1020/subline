using System.Globalization;
using System.Text;

namespace Subline.Ai.Speech;

public sealed record RecognizedSegment(double StartSeconds, double EndSeconds, string Text);

public sealed record SubtitleCue(TimeSpan Start, TimeSpan End, string Text);

public static class SubtitleWriter
{
    private const double CjkSentenceGapSeconds = 0.8;
    private const double LatinSentenceGapSeconds = 1.2;
    private const double LatinBridgeGapSeconds = 3.0;
    private const double LatinHardMergeFactor = 2.5;
    private const double ShortGroupFactor = 0.6;

    public const int CjkDefaultMaxChars = 22;
    public const int LatinDefaultMaxChars = 42;


    public static IReadOnlyList<SubtitleCue> BuildCues(IReadOnlyList<RecognizedSegment> segments, int maxChars = 0,
        string? language = null)
    {
        var mode = SubtitleLineBreakers.Resolve(language, JoinParts(segments));
        if (maxChars <= 0)
        {
            maxChars = mode == SubtitleLineBreakMode.Latin ? LatinDefaultMaxChars : CjkDefaultMaxChars;
        }

        maxChars = Math.Clamp(maxChars, 8, 120);
        var breaker = SubtitleLineBreakers.For(mode);
        var cues = new List<SubtitleCue>();

        foreach (var block in MergeToSentences(segments, mode))
        {
            AppendBlockCues(cues, block, maxChars, breaker, mode);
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

    private static void AppendBlockCues(List<SubtitleCue> cues, SentenceBlock block, int maxChars,
        ISubtitleLineBreaker breaker, SubtitleLineBreakMode mode)
    {
        if (block.Text.Length <= SubtitleLineBreakers.SoftLimit(maxChars))
        {
            AddCue(cues, block.StartSeconds, block.EndSeconds, block.Text);
            return;
        }

        var softLimit = SubtitleLineBreakers.SoftLimit(maxChars);
        var hardLimit = maxChars * LatinHardMergeFactor;
        var groups = new List<List<RecognizedSegment>>();
        var buffer = new List<RecognizedSegment>();
        var bufferChars = 0;

        foreach (var part in block.Parts)
        {
            if (buffer.Count > 0 && bufferChars + part.Text.Length > softLimit)
            {
                var bridged = mode == SubtitleLineBreakMode.Latin
                              && bufferChars + part.Text.Length <= hardLimit
                              && IsGrammaticallyOpen(JoinParts(buffer), part.Text);

                if (!bridged)
                {
                    groups.Add(buffer);
                    buffer = new List<RecognizedSegment>();
                    bufferChars = 0;
                }
            }

            buffer.Add(part);
            bufferChars += part.Text.Length;
        }

        if (buffer.Count > 0)
        {
            groups.Add(buffer);
        }

        if (mode == SubtitleLineBreakMode.Latin)
        {
            MergeShortGroups(groups, maxChars, hardLimit);
        }

        foreach (var group in groups)
        {
            AppendPartCues(cues, group, maxChars, breaker);
        }
    }

    private static void MergeShortGroups(List<List<RecognizedSegment>> groups, int maxChars, double hardLimit)
    {
        for (var index = 0; index < groups.Count && groups.Count > 1; index++)
        {
            var chars = JoinParts(groups[index]).Length;
            if (chars >= maxChars * ShortGroupFactor)
            {
                continue;
            }

            if (index > 0)
            {
                var headChars = JoinParts(groups[index - 1]).Length;
                if (headChars + 1 + chars > hardLimit)
                {
                    continue;
                }

                groups[index - 1].AddRange(groups[index]);
                groups.RemoveAt(index);
                index--;
                continue;
            }

            var nextChars = JoinParts(groups[1]).Length;
            if (nextChars + 1 + chars > hardLimit)
            {
                continue;
            }

            groups[1].InsertRange(0, groups[0]);
            groups.RemoveAt(0);
        }
    }

    private static bool IsGrammaticallyOpen(string left, string right) =>
        LatinLineBreaker.EndsWithWeakWord(left) || LatinLineBreaker.StartsWithConnector(right);

    private static void AppendPartCues(List<SubtitleCue> cues, IReadOnlyList<RecognizedSegment> parts, int maxChars,
        ISubtitleLineBreaker breaker)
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

        var chunks = breaker.Split(text, maxChars);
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

    private static IEnumerable<SentenceBlock> MergeToSentences(IReadOnlyList<RecognizedSegment> segments,
        SubtitleLineBreakMode mode)
    {
        var parts = new List<RecognizedSegment>();
        var sentenceGap = mode == SubtitleLineBreakMode.Latin ? LatinSentenceGapSeconds : CjkSentenceGapSeconds;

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

                var bridge = mode == SubtitleLineBreakMode.Latin
                             && gap <= LatinBridgeGapSeconds
                             && (LatinLineBreaker.EndsWithWeakWord(current.Text)
                                 || LatinLineBreaker.StartsWithConnector(segment.Text));

                if ((gap > sentenceGap && !bridge) || SubtitleLineBreakers.EndsSentence(current.Text))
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
        if (parts.Count == 0)
        {
            return string.Empty;
        }

        var text = parts[0].Text;
        for (var i = 1; i < parts.Count; i++)
        {
            text = JoinText(text, parts[i].Text);
        }

        return text.Trim();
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

    private sealed record SentenceBlock(double StartSeconds, double EndSeconds, string Text,
        IReadOnlyList<RecognizedSegment> Parts);
}