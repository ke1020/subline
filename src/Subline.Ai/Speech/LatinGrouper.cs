namespace Subline.Ai.Speech;

internal static class LatinGrouper
{
    private const double GroupWeight = 4.0;
    private const double OverLimitWeight = 1.6;
    private const double ShortGroupPenalty = 2.5;
    private const double CutBase = 0.55;
    private const double GapWeight = 1.4;
    private const double WeakEndingPenalty = 2.0;
    private const double BadLeadingPenalty = 2.4;
    private const double VerbObjectPenalty = 2.6;

    public static List<List<RecognizedSegment>> Group(IReadOnlyList<RecognizedSegment> parts, int maxChars)
    {
        var groups = new List<List<RecognizedSegment>>();
        var count = parts.Count;
        if (count == 0)
        {
            return groups;
        }

        if (count == 1)
        {
            groups.Add(new List<RecognizedSegment> { parts[0] });
            return groups;
        }

        var softLimit = SubtitleLineBreakers.SoftLimit(maxChars);
        var totalChars = new int[count + 1];
        for (var i = 0; i < count; i++)
        {
            totalChars[i + 1] = totalChars[i] + parts[i].Text.Trim().Length;
        }

        var cost = new double[count + 1];
        var previous = new int[count + 1];
        for (var i = 1; i <= count; i++)
        {
            cost[i] = double.MaxValue;
            previous[i] = -1;
        }

        for (var end = 1; end <= count; end++)
        {
            for (var start = end - 1; start >= 0; start--)
            {
                var chars = totalChars[end] - totalChars[start] + (end - start - 1);
                if (chars > softLimit && end - start > 1)
                {
                    break;
                }

                if (cost[start] == double.MaxValue)
                {
                    continue;
                }

                var candidate = cost[start] + GroupCost(chars, maxChars) + (start > 0 ? CutCost(parts, start) : 0);
                if (candidate < cost[end])
                {
                    cost[end] = candidate;
                    previous[end] = start;
                }
            }
        }

        var starts = new List<int>();
        for (var index = count; index > 0; index = previous[index])
        {
            starts.Add(previous[index]);
        }

        starts.Reverse();
        for (var i = 0; i < starts.Count; i++)
        {
            var from = starts[i];
            var to = i + 1 < starts.Count ? starts[i + 1] : count;
            var group = new List<RecognizedSegment>(to - from);
            for (var index = from; index < to; index++)
            {
                group.Add(parts[index]);
            }

            groups.Add(group);
        }

        return groups;
    }

    private static double GroupCost(int chars, int maxChars)
    {
        if (chars <= maxChars)
        {
            var deficit = (double)(maxChars - chars) / maxChars;
            var cost = GroupWeight * deficit * deficit;
            if (chars < maxChars * 0.6)
            {
                cost += ShortGroupPenalty;
            }

            return cost;
        }

        var excess = (double)(chars - maxChars) / maxChars;
        return OverLimitWeight * excess;
    }

    private static double CutCost(IReadOnlyList<RecognizedSegment> parts, int index)
    {
        var previous = parts[index - 1];
        var next = parts[index];
        var gap = Math.Max(0, next.StartSeconds - previous.EndSeconds);
        var cost = CutBase - Math.Min(gap, 1.2) * GapWeight;

        if (LatinLineBreaker.EndsWithWeakWord(previous.Text))
        {
            cost += WeakEndingPenalty;
        }

        if (LatinLineBreaker.StartsWithBadLeading(next.Text))
        {
            cost += BadLeadingPenalty;
        }

        if (LatinLineBreaker.IsVerbObjectBreak(
                LatinLineBreaker.LastWordOf(previous.Text), LatinLineBreaker.FirstWordOf(next.Text)))
        {
            cost += VerbObjectPenalty;
        }

        return cost;
    }
}