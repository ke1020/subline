namespace Subline.Services;

/// <summary>
/// 「关于」页对外展示的地址集中在这里：换官网 / 文档 / 教程只改这一处常量，
/// 不用去翻 XAML 和 ViewModel。
/// </summary>
public static class AboutLinks
{
    /// <summary>官方网站。</summary>
    public const string Site = "https://gitee.com/xkpro/subline";

    /// <summary>使用文档（仓库 README）。</summary>
    public const string Docs = "https://gitee.com/xkpro/subline/blob/master/README.md";

    /// <summary>视频教程。TODO：有正式教程地址后替换这里。</summary>
    public const string Video = "https://gitee.com/xkpro/subline";

    /// <summary>全部发行版列表。</summary>
    public const string Releases = "https://gitee.com/xkpro/subline/releases";

    /// <summary>Gitee OpenAPI：最新发行版（公开仓库无需令牌）。</summary>
    public const string LatestReleaseApi = "https://gitee.com/api/v5/repos/xkpro/subline/releases/latest";

    /// <summary>由 tag 拼出对应的发行版页面，接口没返回 html_url 时兜底用。</summary>
    public static string ReleaseTag(string? tag)
        => string.IsNullOrWhiteSpace(tag)
            ? Releases
            : $"{Releases}/tag/{Uri.EscapeDataString(tag.Trim())}";
}
