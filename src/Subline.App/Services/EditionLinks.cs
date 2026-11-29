namespace Subline.Services;

/// <summary>
/// 发行配置里的外部链接。国内版 / 国际版各写一份，留空的条目在界面上不展示对应入口。
/// </summary>
public sealed class EditionLinks
{
    /// <summary>官网 / 项目主页。</summary>
    public string? Website { get; set; }

    /// <summary>GitHub 仓库；未配置时不显示「GitHub」入口。</summary>
    public string? GitHub { get; set; }

    /// <summary>模型下载页；模型页的「模型下载」按钮使用它。</summary>
    public string? Models { get; set; }

    /// <summary>使用文档。</summary>
    public string? Docs { get; set; }

    /// <summary>视频教程；为空时不显示入口。</summary>
    public string? VideoTutorial { get; set; }

    /// <summary>开发教程；为空时不显示入口。</summary>
    public string? DevTutorial { get; set; }

    /// <summary>发行版 / 更新地址。</summary>
    public string? Updates { get; set; }

    /// <summary>更新检查接口（默认 Gitee OpenAPI）；可换成自建或 GitHub API。</summary>
    public string? UpdateApi { get; set; }
}