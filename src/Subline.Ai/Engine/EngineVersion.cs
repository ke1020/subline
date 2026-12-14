using System.Text.RegularExpressions;

namespace Subline.Ai.Engine;

/// <summary>
/// 引擎版本号比较：引擎清单声明的是目标版本，安装目录里探测到的是已装版本。
/// 版本串有两族：语义化版本（crispasr / audio.cpp，如 <c>0.8.59</c>、<c>0.9.8-mr3-acemusic</c>）
/// 与构建号（llama.cpp，如 <c>b13171</c>）。只比较数值部分，后缀不参与比较。
/// </summary>
public static partial class EngineVersion
{
    /// <summary>候选版本是否比已安装版本新；任一方缺失或为 <c>unknown</c> 时不下结论。</summary>
    public static bool IsNewer(string? installed, string? candidate)
    {
        var current = Normalize(installed);
        var latest = Normalize(candidate);
        if (current.Length == 0 || latest.Length == 0
            || string.Equals(current, latest, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (TryParse(current, out var currentParts) && TryParse(latest, out var latestParts))
        {
            return Compare(latestParts, currentParts) > 0;
        }

        // 版本串格式不认识（如第三方构建带了自定义前缀）时，只要与清单声明不同就提示可升级：
        // 清单才是应用要匹配的版本，是否替换由用户决定。
        return true;
    }

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var trimmed = value.Trim();
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..];
        }

        return string.Equals(trimmed, "unknown", StringComparison.OrdinalIgnoreCase)
            ? string.Empty
            : trimmed;
    }

    private static bool TryParse(string value, out int[] parts)
    {
        parts = [];

        var build = BuildNumberPattern().Match(value);
        if (build.Success && int.TryParse(build.Groups[1].Value, out var number))
        {
            parts = [number];
            return true;
        }

        var semantic = SemanticPattern().Match(value);
        if (!semantic.Success)
        {
            return false;
        }

        var list = new int[3];
        for (var index = 0; index < 3; index++)
        {
            var text = semantic.Groups[index + 1].Value;
            if (text.Length == 0)
            {
                continue;
            }

            if (!int.TryParse(text, out var part))
            {
                return false;
            }

            list[index] = part;
        }

        parts = list;
        return true;
    }

    private static int Compare(int[] left, int[] right)
    {
        var length = Math.Max(left.Length, right.Length);
        for (var index = 0; index < length; index++)
        {
            var a = index < left.Length ? left[index] : 0;
            var b = index < right.Length ? right[index] : 0;
            if (a != b)
            {
                return a.CompareTo(b);
            }
        }

        return 0;
    }

    [GeneratedRegex(@"^[bB]?(\d+)$", RegexOptions.CultureInvariant)]
    private static partial Regex BuildNumberPattern();

    [GeneratedRegex(@"^(\d+)(?:\.(\d+))?(?:\.(\d+))?(?:[-+].*)?$", RegexOptions.CultureInvariant)]
    private static partial Regex SemanticPattern();
}
