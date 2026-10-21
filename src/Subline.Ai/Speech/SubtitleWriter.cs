using System.Globalization;
using System.Text;

namespace Subline.Ai.Speech;

public sealed record RecognizedSegment(double StartSeconds, double EndSeconds, string Text);

public sealed record SubtitleCue(TimeSpan Start, TimeSpan End, string Text);

public static class SubtitleWriter
{
    private const string BreakCharacters = "。！？；，、.!?;, ";

    public static IReadOnlyList<SubtitleCue> BuildCues(IReadOnlyList<RecognizedSegment> segments, int maxChars)
    {
        maxChars = Math.Clamp(maxChars, 8, 120);
        var cues = new List<SubtitleCue>();

        foreach (var segment in segments)
        {
            var chunks = SplitText(segment.Text, maxChars);
            if (chunks.Count == 0)
            {
                continue;
            }

            var totalChars = chunks.Sum(c => c.Length);
            var start = segment.StartSeconds;
            var duration = Math.Max(0.1, segment.EndSeconds - segment.StartSeconds);

            foreach (var chunk in chunks)
            {
                var share = (double)chunk.Length / totalChars;
                var end = start + duration * share;
                cues.Add(new SubtitleCue(TimeSpan.FromSeconds(start), TimeSpan.FromSeconds(end), chunk));
                start = end;
            }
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

    private static List<string> SplitText(string text, int maxChars)
    {
        var chunks = new List<string>();
        var builder = new StringBuilder();

        foreach (var character in text.Trim())
        {
            builder.Append(character);

            var isBreak = BreakCharacters.Contains(character);
            var longEnough = builder.Length >= Math.Min(8, maxChars);
            if (builder.Length >= maxChars || (isBreak && longEnough))
            {
                var chunk = builder.ToString().Trim();
                if (chunk.Length > 0)
                {
                    chunks.Add(chunk);
                }

                builder.Clear();
            }
        }

        var tail = builder.ToString().Trim();
        if (tail.Length > 0)
        {
            chunks.Add(tail);
        }

        return chunks;
    }
}