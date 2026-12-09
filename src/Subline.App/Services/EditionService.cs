using System.Text.Json;

using Subline.Ai.Downloads;
using Subline.Core;
using Subline.Localization;

namespace Subline.Services;

/// <summary>
/// 发行配置：只决定「能不能在线安装」与「首次启动的默认语言」，
/// 不绑定界面语言本身 —— 用户仍可在首选项里切换到任意受支持语言。
/// 版本由加载的文件名决定：读到 <c>subline.cn.json</c> 即国内版，读到 <c>subline.intl.json</c> 即国际版。
/// </summary>
public sealed class EditionProfile
{
    /// <summary>功能开关（当前只有在线安装总开关）。</summary>
    public EditionFeatures? Features { get; set; }

    /// <summary>下载相关设置（GitHub 加速）。</summary>
    public EditionDownloads? Downloads { get; set; }

    /// <summary>外部链接（官网 / 模型下载页 / 更新地址等），国内版与国际版各写一份。</summary>
    public EditionLinks? Links { get; set; }
}

/// <summary>发行配置的 features 段。</summary>
public sealed class EditionFeatures
{
    /// <summary>启用在线安装与下载；为 false 时只保留离线包导入 / 导出。null 表示未配置，国内版默认关闭。</summary>
    public bool? EnableInstall { get; set; }
}

/// <summary>发行配置的 downloads 段。</summary>
public sealed class EditionDownloads
{
    /// <summary>是否给 GitHub 下载地址套镜像前缀；null 表示未配置，国内版默认开启。</summary>
    public bool? EnableGithubProxy { get; set; }

    /// <summary>GitHub 加速前缀（如 <c>https://gh-proxy.org/</c>）；开关关闭时不生效。</summary>
    public string? GithubProxy { get; set; }
}

public interface IEditionService
{
    EditionProfile Profile { get; }

    /// <summary>发行版本标识：<c>cn</c> 或 <c>intl</c>，由加载的配置文件名决定。</summary>
    string Edition { get; }

    /// <summary>国内版：默认禁止在线下载与安装，只允许导入、导出离线包；总开关开启后放开。</summary>
    bool IsDomestic { get; }

    /// <summary>模型与运行时共用的下载 / 安装开关。</summary>
    bool AllowsDownloads { get; }

    /// <summary>GitHub 加速开关；关闭时 <see cref="GitHubMirrorPrefix"/> 为 null，走原网址。</summary>
    bool GitHubMirrorEnabled { get; }

    /// <summary>实际生效的 GitHub 下载镜像前缀；开关关闭或前缀为空时为 null。</summary>
    string? GitHubMirrorPrefix { get; }

    AppLanguage DefaultLanguage { get; }

    /// <summary>生效的外部链接；配置缺项时用内置默认值补齐，GitHub / 模型下载页为空则不展示入口。</summary>
    EditionLinks Links { get; }

    /// <summary>
    /// 已保存的语言是否属于当前版本。旧配置没有版本标记、或语言是在另一版本里选的，
    /// 都返回 false，启动时改用 <see cref="DefaultLanguage"/>。
    /// </summary>
    bool ShouldUseStoredLanguage(string? savedEdition);
}

/// <summary>
/// 从应用目录读取 <c>subline.cn.json</c> / <c>subline.intl.json</c>。
/// 发布包按版本只携带其中一份；两份同时存在时以国内版为准（宁可收紧功能，也不误放开下载）。
/// 两份都不存在（开发环境直接 run 未构建配置）时按国际版处理。
/// </summary>
public sealed class EditionService : IEditionService
{
    public const string DomesticEdition = "cn";
    public const string InternationalEdition = "intl";
    public const string DomesticFileName = "subline.cn.json";
    public const string InternationalFileName = "subline.intl.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
        // 发行配置允许注释与尾逗号，便于随包说明每一项的含义。
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>国内版兜底配置：即使文件损坏也保持「不可下载」，镜像默认开启。</summary>
    private static readonly EditionProfile DomesticFallback = new()
    {
        Features = new EditionFeatures { EnableInstall = false },
        Downloads = new EditionDownloads
        {
            EnableGithubProxy = true,
            GithubProxy = "https://gh-proxy.org/"
        }
    };

    private static readonly EditionProfile InternationalFallback = new()
    {
        Features = new EditionFeatures { EnableInstall = true },
        Downloads = new EditionDownloads { EnableGithubProxy = false }
    };

    /// <summary>配置缺项时的默认链接；GitHub / Gitee / 模型下载页故意留空，由发行配置显式提供。</summary>
    private static readonly EditionLinks DefaultLinks = new()
    {
        OfficialWebsite = AboutLinks.Site,
        UsageDocs = AboutLinks.Docs,
        UpdateManifest = AboutLinks.LatestReleaseApi
    };

    /// <summary>DI 用：读应用目录。</summary>
    public EditionService()
        : this(AppPaths.ApplicationRoot)
    {
    }

    /// <summary>单测用：读指定目录，不依赖真实安装位置。</summary>
    public EditionService(string applicationRoot)
    {
        (Profile, Edition) = Load(applicationRoot);
    }

    public EditionProfile Profile { get; }

    public string Edition { get; }

    public bool IsDomestic => string.Equals(Edition, DomesticEdition, StringComparison.OrdinalIgnoreCase);

    public bool AllowsDownloads => Profile.Features?.EnableInstall ?? !IsDomestic;

    public bool GitHubMirrorEnabled => Profile.Downloads?.EnableGithubProxy ?? IsDomestic;

    /// <summary>
    /// 开关开启时返回生效的镜像前缀：配置了 <c>githubProxy</c> 用配置值，留空回落到
    /// <see cref="GitHubMirror.DefaultPrefix"/>；开关关闭时返回 null，下载层完全走原网址。
    /// </summary>
    public string? GitHubMirrorPrefix
    {
        get
        {
            if (!GitHubMirrorEnabled)
            {
                return null;
            }

            var configured = Profile.Downloads?.GithubProxy?.Trim();
            return string.IsNullOrWhiteSpace(configured) ? GitHubMirror.DefaultPrefix : configured;
        }
    }

    public AppLanguage DefaultLanguage
        => IsDomestic ? AppLanguage.ZhHans : AppLanguage.English;

    public EditionLinks Links => Merge(Profile.Links, DefaultLinks);

    private static EditionLinks Merge(EditionLinks? configured, EditionLinks fallback) => new()
    {
        OfficialWebsite = Clean(configured?.OfficialWebsite) ?? fallback.OfficialWebsite,
        ModelPackages = Clean(configured?.ModelPackages),
        UsageDocs = Clean(configured?.UsageDocs) ?? fallback.UsageDocs,
        VideoTutorial = Clean(configured?.VideoTutorial),
        DevTutorial = Clean(configured?.DevTutorial),
        Donation = Clean(configured?.Donation),
        UpdateManifest = Clean(configured?.UpdateManifest) ?? fallback.UpdateManifest,
        Github = Clean(configured?.Github),
        Gitee = Clean(configured?.Gitee)
    };

    private static string? Clean(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public bool ShouldUseStoredLanguage(string? savedEdition)
        => !string.IsNullOrWhiteSpace(savedEdition)
           && string.Equals(savedEdition, Edition, StringComparison.OrdinalIgnoreCase);

    private static (EditionProfile Profile, string Edition) Load(string applicationRoot)
    {
        if (string.IsNullOrWhiteSpace(applicationRoot))
        {
            return (InternationalFallback, InternationalEdition);
        }

        var domestic = Path.Combine(applicationRoot, DomesticFileName);
        if (File.Exists(domestic))
        {
            return (ReadOrDefault(domestic, DomesticFallback), DomesticEdition);
        }

        var international = Path.Combine(applicationRoot, InternationalFileName);
        return File.Exists(international)
            ? (ReadOrDefault(international, InternationalFallback), InternationalEdition)
            : (InternationalFallback, InternationalEdition);
    }

    private static EditionProfile ReadOrDefault(string path, EditionProfile fallback)
    {
        try
        {
            var json = File.ReadAllText(path).TrimStart('\uFEFF');
            return JsonSerializer.Deserialize<EditionProfile>(json, JsonOptions) ?? fallback;
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            // 配置读坏时不能放开功能：国内版直接按受限兜底，国际版按默认可下载。
            return fallback;
        }
    }
}
