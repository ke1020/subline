namespace Subline.Core;

/// <summary>
/// 发行版 tag 的归一化与比较：Gitee / GitHub 的 tag 有 <c>v1.2.3</c>、<c>1.2.3-beta</c> 等多种写法，
/// 界面只需要「是否比当前版本新」这一个结论，解析规则集中在这里便于单测。
/// </summary>
public static class ReleaseVersion
{
    /// <summary>去掉 <c>v</c> 前缀与 <c>-</c> / <c>+</c> 之后的附加信息，只留数字段。</summary>
    public static string Normalize(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag))
        {
            return string.Empty;
        }

        var text = tag.Trim().TrimStart('v', 'V');
        var cut = text.IndexOfAny(['-', '+']);
        return (cut >= 0 ? text[..cut] : text).Trim();
    }

    /// <summary>
    /// 候选版本是否比当前版本新。任一侧解析失败都返回 <c>false</c>：
    /// tag 五花八门，宁可漏报「有新版本」也不要误报。
    /// </summary>
    public static bool IsNewer(string? candidate, string current)
        => TryParse(candidate, out var latest) && TryParse(current, out var installed) && latest > installed;

    /// <summary>把 tag 解析成 <see cref="Version"/>；只写了主版本号时补一段再解析。</summary>
    public static bool TryParse(string? value, out Version version)
    {
        version = new Version(0, 0, 0);

        var text = Normalize(value);
        if (text.Length == 0)
        {
            return false;
        }

        // Version.TryParse 至少要求两段（"1.0"），"1" 这种补成 "1.0"。
        if (!Version.TryParse(text.Contains('.') ? text : $"{text}.0", out var parsed) || parsed is null)
        {
            return false;
        }

        version = parsed;
        return true;
    }
}
