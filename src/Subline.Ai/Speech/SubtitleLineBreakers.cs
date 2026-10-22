using System.Text;

namespace Subline.Ai.Speech;

public enum SubtitleLineBreakMode
{
    Cjk,
    Latin
}

public interface ISubtitleLineBreaker
{
    IReadOnlyList<string> Split(string text, int maxChars);
}

public static class SubtitleLineBreakers
{
    public const double StretchFactor = 1.2;

    internal const string StrongBreaks = "。！？!?…；;";

    private static readonly char[] ClosingChars = { '"', '”', '’', '」', '』', '）', ')', '】', '》', '〉' };

    public static SubtitleLineBreakMode Resolve(string? language, string sampleText)
    {
        switch (language?.Trim().ToLowerInvariant())
        {
            case "zh":
            case "zh-hans":
            case "zh-cn":
            case "ja":
            case "yue":
            case "ko":
                return SubtitleLineBreakMode.Cjk;

            case "en":
            case "es":
            case "de":
            case "fr":
            case "it":
            case "pt":
            case "ru":
                return SubtitleLineBreakMode.Latin;
        }

        return DetectMode(sampleText);
    }

    public static ISubtitleLineBreaker For(SubtitleLineBreakMode mode) =>
        mode == SubtitleLineBreakMode.Latin ? LatinLineBreaker.Instance : CjkLineBreaker.Instance;

    public static int SoftLimit(int maxChars) => Math.Max(maxChars, (int)Math.Ceiling(maxChars * StretchFactor));

    internal static IEnumerable<string> SplitSentences(string text)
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

    internal static bool EndsSentence(string text)
    {
        var trimmed = text.TrimEnd(ClosingChars);
        return trimmed.Length > 0 && StrongBreaks.Contains(trimmed[^1]);
    }

    private static SubtitleLineBreakMode DetectMode(string sampleText)
    {
        if (string.IsNullOrWhiteSpace(sampleText))
        {
            return SubtitleLineBreakMode.Cjk;
        }

        var cjk = 0;
        var letters = 0;
        foreach (var character in sampleText)
        {
            if (IsCjk(character))
            {
                cjk++;
                letters++;
            }
            else if (char.IsLetter(character))
            {
                letters++;
            }
        }

        return letters > 0 && cjk * 5 >= letters ? SubtitleLineBreakMode.Cjk : SubtitleLineBreakMode.Latin;
    }

    private static bool IsCjk(char value) =>
        value is >= '\u3040' and <= '\u30ff'
            or >= '\u3400' and <= '\u4dbf'
            or >= '\u4e00' and <= '\u9fff'
            or >= '\uf900' and <= '\ufaff'
            or >= '\uac00' and <= '\ud7af';
}