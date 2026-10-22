namespace Subline.Ai.Speech;

public sealed class LatinLineBreaker : ISubtitleLineBreaker
{
    public static readonly LatinLineBreaker Instance = new();

    private const double ShortLineFactor = 0.6;
    private const double ShortLinePenalty = 2.0;
    private const double LineWeight = 4.0;
    private const double OverLimitWeight = 1.6;
    private const double WeakEndingPenalty = 3.0;
    private const double BadLeadingPenalty = 2.0;
    private const double PrepositionLeadPenalty = 0.8;
    private const double VerbObjectPenalty = 2.6;

    private static readonly char[] TrimChars =
        { ',', '.', ';', ':', '!', '?', '…', '—', '-', '"', '\'', '”', '’', '“', '‘' };

    private static readonly HashSet<string> TransitiveVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "add", "allow", "ask", "avoid", "become", "begin", "believe", "bring", "build", "buy",
        "call", "carry", "catch", "change", "check", "choose", "clean", "close", "collect", "compare",
        "complete", "connect", "consider", "contain", "continue", "control", "cover", "create", "cut",
        "decide", "define", "deliver", "describe", "design", "destroy", "develop", "discuss", "draw",
        "drive", "eat", "enable", "end", "enjoy", "ensure", "enter", "examine", "expect", "explain",
        "express", "extend", "feel", "fetch", "fill", "find", "finish", "fix", "follow", "forget",
        "form", "get", "give", "grow", "handle", "hear", "help", "hide", "hit", "hold", "hope",
        "identify", "ignore", "implement", "improve", "include", "increase", "introduce", "join", "keep",
        "kill", "know", "learn", "leave", "lend", "let", "like", "listen", "live", "look", "lose",
        "love", "make", "manage", "mean", "meet", "mention", "move", "need", "notice", "offer", "open",
        "order", "pass", "pay", "pick", "place", "plan", "play", "prefer", "prepare", "prevent",
        "produce", "provide", "pull", "push", "put", "reach", "read", "receive", "reduce", "remember",
        "remove", "repeat", "replace", "require", "return", "run", "save", "say", "see", "sell",
        "send", "serve", "set", "show", "sign", "sit", "speak", "spend", "stand", "start", "stay",
        "stop", "study", "support", "take", "talk", "teach", "tell", "test", "think", "throw",
        "touch", "try", "turn", "understand", "update", "use", "visit", "wait", "walk", "want",
        "watch", "wear", "win", "work", "write"
    };

    private static readonly HashSet<string> Particles = new(StringComparer.OrdinalIgnoreCase)
    {
        "up", "down", "on", "off", "in", "out", "over", "back", "away", "through", "around",
        "along", "forward", "across", "by"
    };

    private static readonly HashSet<string> WeakEndings = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "and", "or", "but", "nor", "so", "yet", "for", "of", "to", "in", "on", "at",
        "by", "with", "from", "into", "onto", "upon", "about", "over", "under", "between", "through",
        "during", "before", "after", "above", "below", "across", "along", "among", "around", "against",
        "is", "are", "was", "were", "be", "been", "being", "am", "do", "does", "did", "have", "has", "had",
        "will", "would", "can", "could", "shall", "should", "may", "might", "must",
        "that", "which", "who", "whom", "whose", "if", "when", "while", "because", "although", "though",
        "than", "as", "it", "its", "this", "these", "those", "their", "our", "your", "my", "his", "her",
        "we", "they", "you", "i", "not", "there", "here", "going", "supposed", "gonna", "wanna", "lot",
        "i'm", "i've", "i'll", "i'd", "we're", "we've", "we'll", "we'd", "you're", "you've", "you'll",
        "they're", "they've", "they'll", "he's", "she's", "it's", "that's", "there's", "here's", "let's",
        "don't", "doesn't", "didn't", "isn't", "aren't", "wasn't", "weren't", "can't", "cannot", "won't",
        "wouldn't", "couldn't", "shouldn't", "haven't", "hasn't", "hadn't"
    };

    private static readonly HashSet<string> Connectors = new(StringComparer.OrdinalIgnoreCase)
    {
        "and", "but", "or", "nor", "so", "yet", "because", "which", "that", "who", "whom", "whose",
        "where", "when", "while", "if", "although", "though", "then", "thus", "therefore", "however",
        "also", "plus", "instead", "otherwise", "whereas", "unless", "until", "since"
    };

    private static readonly HashSet<string> BadLeadings = new(StringComparer.OrdinalIgnoreCase)
    {
        "a", "an", "the", "this", "that", "these", "those", "my", "your", "his", "her", "its",
        "our", "their"
    };

    private static readonly HashSet<string> Prepositions = new(StringComparer.OrdinalIgnoreCase)
    {
        "of", "to", "in", "on", "at", "for", "with", "from", "by", "as", "than", "into", "onto",
        "upon", "about", "over", "under", "between", "through", "during", "before", "after", "above",
        "below", "across", "along", "among", "around", "against", "without", "within"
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
        var trimmed = word.Trim().Trim(TrimChars);
        return trimmed.Length > 0 && (WeakEndings.Contains(trimmed) || Connectors.Contains(trimmed));
    }

    public static bool IsVerbObjectBreak(string previous, string next)
    {
        var verb = previous.Trim().Trim(TrimChars);
        if (verb.Length == 0 || !TransitiveVerbs.Contains(verb))
        {
            return false;
        }

        var follower = next.Trim().Trim(TrimChars);
        return follower.Length > 0 && !Particles.Contains(follower);
    }

    public static bool StartsWithConnector(string text)
    {
        var word = FirstWord(text);
        return word.Length > 0 && Connectors.Contains(word);
    }

    public static bool StartsWithBadLeading(string text)
    {
        var word = FirstWord(text);
        return word.Length > 0 && IsBadLeading(word);
    }

    public static bool EndsWithWeakWord(string text)
    {
        var word = LastWord(text);
        return word.Length > 0 && IsWeakEnding(word);
    }

    internal static string FirstWordOf(string text) => FirstWord(text);

    internal static string LastWordOf(string text) => LastWord(text);

    private static bool IsBadLeading(string word)
    {
        var trimmed = word.Trim().Trim(TrimChars);
        return trimmed.Length > 0 && BadLeadings.Contains(trimmed);
    }

    private static bool IsPreposition(string word)
    {
        var trimmed = word.Trim().Trim(TrimChars);
        return trimmed.Length > 0 && Prepositions.Contains(trimmed);
    }

    private static void Append(List<string> chunks, string text, int maxChars)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            return;
        }

        if (text.Length <= SubtitleLineBreakers.SoftLimit(maxChars))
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

        var softLimit = SubtitleLineBreakers.SoftLimit(maxChars);
        var count = words.Length;
        var lengthTo = new int[count + 1];
        for (var i = 0; i < count; i++)
        {
            lengthTo[i + 1] = lengthTo[i] + words[i].Length + (i == 0 ? 0 : 1);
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
                var chars = lengthTo[end] - lengthTo[start];
                if (chars > softLimit && end - start > 1)
                {
                    break;
                }

                if (cost[start] == double.MaxValue)
                {
                    continue;
                }

                var candidate = cost[start] + LineCost(chars, maxChars) + (start > 0 ? CutCost(words, start) : 0);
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
            chunks.Add(string.Join(' ', words, from, to - from));
        }
    }

    private static double LineCost(int chars, int maxChars)
    {
        if (chars <= maxChars)
        {
            var deficit = (double)(maxChars - chars) / maxChars;
            var cost = LineWeight * deficit * deficit;
            if (chars < maxChars * ShortLineFactor)
            {
                cost += ShortLinePenalty;
            }

            return cost;
        }

        return OverLimitWeight * (double)(chars - maxChars) / maxChars;
    }

    private static double CutCost(IReadOnlyList<string> words, int index)
    {
        var ending = words[index - 1];
        var leading = words[index];
        var cost = 0.0;

        if (IsBadLeading(leading))
        {
            cost += BadLeadingPenalty;
        }
        else if (IsPreposition(leading))
        {
            cost += PrepositionLeadPenalty;
        }

        if (IsWeakEnding(ending))
        {
            cost += WeakEndingPenalty;
        }

        if (IsVerbObjectBreak(ending, leading))
        {
            cost += VerbObjectPenalty;
        }

        return cost;
    }

    private static void AppendLongWord(List<string> chunks, string text, int maxChars)
    {
        if (text.Any(char.IsDigit))
        {
            chunks.Add(text);
            return;
        }

        var cursor = 0;
        while (cursor < text.Length)
        {
            var take = Math.Min(maxChars, text.Length - cursor);
            chunks.Add(text.Substring(cursor, take));
            cursor += take;
        }
    }

    private static string FirstWord(string text)
    {
        var trimmed = text.TrimStart();
        var end = trimmed.IndexOf(' ');
        var word = end < 0 ? trimmed : trimmed[..end];
        return word.Trim(TrimChars);
    }

    private static string LastWord(string text)
    {
        var trimmed = text.TrimEnd();
        var start = trimmed.LastIndexOf(' ');
        return (start < 0 ? trimmed : trimmed[(start + 1)..]).Trim(TrimChars);
    }
}