namespace Subline.Ai.Speech;

public sealed class LatinLineBreaker : ISubtitleLineBreaker
{
    public static readonly LatinLineBreaker Instance = new();

    public const double MinTailFactor = 0.4;
    public const double MaxMergeFactor = 1.6;

    private static readonly HashSet<string> WeakEndings = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "and", "or", "but", "nor", "so", "yet", "for", "of", "to", "in", "on", "at",
        "by", "with", "from", "into", "onto", "upon", "about", "over", "under", "between", "through",
        "during", "before", "after", "above", "below", "across", "along", "among", "around", "against",
        "is", "are", "was", "were", "be", "been", "being", "am", "do", "does", "did", "have", "has", "had",
        "will", "would", "can", "could", "shall", "should", "may", "might", "must",
        "that", "which", "who", "whom", "whose", "if", "when", "while", "because", "although", "though",
        "than", "as", "it", "its", "this", "these", "those", "their", "our", "your", "my", "his", "her",
        "we", "they", "you", "i", "not"
    };

    private static readonly HashSet<string> Connectors = new(StringComparer.OrdinalIgnoreCase)
    {
        "and", "but", "or", "nor", "so", "yet", "because", "which", "that", "who", "whom", "whose",
        "where", "when", "while", "if", "although", "though", "then", "thus", "therefore", "however",
        "also", "plus", "instead", "otherwise", "whereas", "unless", "until", "since"
    };

    public IReadOnlyList<string> Split(string text, int maxChars)
    {
        maxChars = Math.Max(8, maxChars);
        var chunks = new List<string>();
        foreach (var sentence in SubtitleLineBreakers.SplitSentences(text))
        {
            Append(chunks, sentence, maxChars);
        }

        return chunks;
    }

    public static bool IsWeakEnding(string word)
    {
        var trimmed = word.Trim().Trim(',', '.', ';', ':', '!', '?', '…', '—', '-', '"', '\'', '”', '’');
        return trimmed.Length > 0 && WeakEndings.Contains(trimmed);
    }

    public static bool StartsWithConnector(string text)
    {
        var word = FirstWord(text);
        return word.Length > 0 && Connectors.Contains(word);
    }

    public static bool EndsWithWeakWord(string text)
    {
        var word = LastWord(text);
        return word.Length > 0 && IsWeakEnding(word);
    }

    private static bool IsBadLeading(string word)
    {
        var trimmed = word.Trim().Trim(',', '.', ';', ':', '!', '?', '…', '—', '-', '"', '\'', '”', '’');
        return trimmed.Length > 0 && (BadLeadings.Contains(trimmed) || Connectors.Contains(trimmed));
    }

    private static readonly HashSet<string> BadLeadings = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "of", "to", "in", "on", "at", "for", "with", "from", "by", "as", "that",
        "which", "who", "whom", "whose", "than", "and", "or", "but", "so", "nor", "yet", "if", "when"
    };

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

        var words = text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length <= 1)
        {
            AppendLongWord(chunks, text, maxChars);
            return;
        }

        var current = new List<string>();
        var length = 0;
        var index = 0;

        while (index < words.Length)
        {
            var extra = current.Count == 0 ? words[index].Length : words[index].Length + 1;
            if (length + extra > maxChars && current.Count > 0)
            {
                var carry = new List<string>();
                while (current.Count > 1 && IsWeakEnding(current[^1]))
                {
                    carry.Insert(0, current[^1]);
                    current.RemoveAt(current.Count - 1);
                }

                if (current.Count > 0)
                {
                    chunks.Add(string.Join(' ', current));
                }

                current = carry;
                length = current.Count == 0 ? 0 : current.Sum(w => w.Length) + current.Count - 1;
                continue;
            }

            current.Add(words[index]);
            length += extra;
            index++;
        }

        if (current.Count > 0)
        {
            chunks.Add(string.Join(' ', current));
        }

        MergeShortChunks(chunks, maxChars);
        RebalanceChunks(chunks, maxChars);
    }

    private static void RebalanceChunks(List<string> chunks, int maxChars)
    {
        for (var pass = 0; pass < 4; pass++)
        {
            var changed = false;
            for (var index = 0; index < chunks.Count; index++)
            {
                if (chunks[index].Length >= maxChars * 0.6)
                {
                    continue;
                }

                var pair = Math.Max(index, 1);
                if (pair < chunks.Count && RebalancePair(chunks, pair, maxChars))
                {
                    changed = true;
                }
            }

            if (!changed)
            {
                return;
            }
        }
    }

    private static bool RebalancePair(List<string> chunks, int index, int maxChars)
    {
        var words = (chunks[index - 1] + " " + chunks[index])
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (words.Length < 4)
        {
            return false;
        }

        var prefix = new int[words.Length + 1];
        for (var i = 0; i < words.Length; i++)
        {
            prefix[i + 1] = prefix[i] + words[i].Length + (i == 0 ? 0 : 1);
        }

        var total = prefix[^1];
        var target = total / 2;
        var softLimit = SubtitleLineBreakers.SoftLimit(maxChars);
        var currentMin = Math.Min(chunks[index - 1].Length, chunks[index].Length);
        var bestIndex = -1;
        var bestScore = double.MaxValue;

        for (var split = 1; split < words.Length; split++)
        {
            var left = prefix[split];
            var right = total - left - 1;
            if (left > softLimit || right > softLimit)
            {
                continue;
            }

            if (left < maxChars * MinTailFactor || right < maxChars * MinTailFactor)
            {
                continue;
            }

            if (Math.Min(left, right) <= currentMin)
            {
                continue;
            }

            var score = (double)Math.Abs(left - target);
            if (IsWeakEnding(words[split - 1]))
            {
                score += maxChars * 0.35;
            }

            if (IsBadLeading(words[split]))
            {
                score += maxChars * 0.35;
            }

            if (score < bestScore)
            {
                bestScore = score;
                bestIndex = split;
            }
        }

        if (bestIndex <= 0)
        {
            return false;
        }

        var head = string.Join(' ', words, 0, bestIndex);
        var tail = string.Join(' ', words, bestIndex, words.Length - bestIndex);
        if (head == chunks[index - 1] && tail == chunks[index])
        {
            return false;
        }

        chunks[index - 1] = head;
        chunks[index] = tail;
        return true;
    }

    private static void AppendLongWord(List<string> chunks, string text, int maxChars)
    {
        var cursor = 0;
        while (cursor < text.Length)
        {
            var take = Math.Min(maxChars, text.Length - cursor);
            chunks.Add(text.Substring(cursor, take));
            cursor += take;
        }
    }

    private static void MergeShortChunks(List<string> chunks, int maxChars)
    {
        var softLimit = SubtitleLineBreakers.SoftLimit(maxChars);
        for (var index = 1; index < chunks.Count; index++)
        {
            var current = chunks[index];
            if (current.Length >= maxChars * MinTailFactor)
            {
                continue;
            }

            var previous = chunks[index - 1];
            if (previous.Length + 1 + current.Length > softLimit)
            {
                continue;
            }

            chunks[index - 1] = previous + " " + current;
            chunks.RemoveAt(index);
            index--;
        }
    }

    private static string FirstWord(string text)
    {
        var trimmed = text.TrimStart();
        var end = trimmed.IndexOf(' ');
        var word = end < 0 ? trimmed : trimmed[..end];
        return word.Trim(',', '.', ';', ':', '!', '?', '…', '—', '-', '"', '\'', '“', '‘');
    }

    private static string LastWord(string text)
    {
        var trimmed = text.TrimEnd();
        var start = trimmed.LastIndexOf(' ');
        return start < 0 ? trimmed : trimmed[(start + 1)..];
    }
}