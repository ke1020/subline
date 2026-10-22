namespace Subline.Ai.Speech;

public sealed class CjkLineBreaker : ISubtitleLineBreaker
{
    public static readonly CjkLineBreaker Instance = new();

    private const string WeakBreaks = "，、,；;：: ";
    private const double MinTailFactor = 0.4;
    private const double MaxMergeFactor = 1.6;

    public IReadOnlyList<string> Split(string text, int maxChars)
    {
        maxChars = Math.Max(4, maxChars);
        var chunks = new List<string>();
        foreach (var sentence in SubtitleLineBreakers.SplitSentences(text))
        {
            Append(chunks, sentence, maxChars);
        }

        return chunks;
    }

    private static void Append(List<string> chunks, string text, int maxChars)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        var softLimit = SubtitleLineBreakers.SoftLimit(maxChars);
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
            Append(chunks, tail, maxChars);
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
}