namespace Subline.Services;

/// <summary>
/// 发行配置里的外部链接。国内版 / 国际版各写一份，留空的条目在界面上不展示对应入口。
/// </summary>
public sealed class EditionLinks
{
    /// <summary>官网 / 项目主页。</summary>
    public string? OfficialWebsite { get; set; }

    /// <summary>模型包下载地址列表页；为空时不显示「模型下载」入口。</summary>
    public string? ModelPackages { get; set; }

    /// <summary>使用文档。</summary>
    public string? UsageDocs { get; set; }

    /// <summary>视频教程；为空时不显示入口。</summary>
    public string? VideoTutorial { get; set; }

    /// <summary>开发教程；为空时不显示入口。</summary>
    public string? DevTutorial { get; set; }

    /// <summary>赞赏 / 捐助页；为空时不显示入口。</summary>
    public string? Donation { get; set; }

    /// <summary>版本清单地址：检查更新时 GET 这个 JSON。</summary>
    public string? UpdateManifest { get; set; }

    /// <summary>GitHub 仓库；未配置时不显示入口。</summary>
    public string? Github { get; set; }

    /// <summary>Gitee 仓库；未配置时不显示入口。</summary>
    public string? Gitee { get; set; }
}
