using System.Text.Json;

using Subline.Core;
using Subline.Localization;

namespace Subline.Services;

/// <summary>
/// 发行版本配置：只决定「能不能在线下载」与「首次启动的默认语言」，
/// 不绑定界面语言本身 —— 用户仍可在首选项里切换到任意受支持语言。
/// </summary>
public sealed class EditionProfile
{
    public string Edition { get; set; } = EditionService.InternationalEdition;

    public string DefaultLanguage { get; set; } = "en";

    /// <summary>下载 / 安装总开关（模型与运行时共用）；null 表示旧配置未提供，国内版默认关闭。</summary>
    public bool? AllowDownloads { get; set; }

    /// <summary>是否给 GitHub 下载地址套镜像前缀；null 表示旧配置未提供，国内版默认开启。</summary>
    public bool? GitHubMirrorEnabled { get; set; }

    /// <summary>GitHub 资源镜像前缀（如 https://gh-proxy.org/）；开关关闭时不生效。</summary>
    public string? GitHubMirrorPrefix { get; set; }

    /// <summary>外部链接（官网 / GitHub / 模型下载页 / 更新地址等），国内版与国际版各写一份。</summary>
    public EditionLinks? Links { get; set; }
}

public interface IEditionService
{
    EditionProfile Profile { get; }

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
        PropertyNameCaseInsensitive = true
    };

    /// <summary>国内版兜底配置：即使文件损坏也保持「不可下载」，镜像默认开启。</summary>
    private static readonly EditionProfile DomesticFallback = new()
    {
        Edition = DomesticEdition,
        DefaultLanguage = "zh-Hans",
        AllowDownloads = false,
        GitHubMirrorEnabled = true,
        GitHubMirrorPrefix = "https://gh-proxy.org/"
    };

    private static readonly EditionProfile InternationalFallback = new()
    {
        Edition = InternationalEdition,
        DefaultLanguage = "en",
        AllowDownloads = true,
        GitHubMirrorEnabled = false
    };

    /// <summary>配置缺项时的默认链接；GitHub、模型下载页、发行版地址故意留空，由发行配置显式提供。</summary>
    private static readonly EditionLinks DefaultLinks = new()
    {
        Website = AboutLinks.Site,
        Docs = AboutLinks.Docs,
        UpdateApi = AboutLinks.LatestReleaseApi
    };

    /// <summary>DI 用：读应用目录。</summary>
    public EditionService()
        : this(AppPaths.ApplicationRoot)
    {
    }

    /// <summary>单测用：读指定目录，不依赖真实安装位置。</summary>
    public EditionService(string applicationRoot)
    {
        Profile = Load(applicationRoot);
    }

    public EditionProfile Profile { get; }

    public bool IsDomestic => string.Equals(Profile.Edition, DomesticEdition, StringComparison.OrdinalIgnoreCase);

    public bool AllowsDownloads => Profile.AllowDownloads ?? !IsDomestic;

    public bool GitHubMirrorEnabled => Profile.GitHubMirrorEnabled ?? IsDomestic;

    /// <summary>开关关闭时返回 null，下载层据此完全走原网址。</summary>
    public string? GitHubMirrorPrefix
        => !GitHubMirrorEnabled || string.IsNullOrWhiteSpace(Profile.GitHubMirrorPrefix)
            ? null
            : Profile.GitHubMirrorPrefix.Trim();

    public AppLanguage DefaultLanguage => AppLanguageExtensions.FromCulture(Profile.DefaultLanguage);

    public EditionLinks Links => Merge(Profile.Links, DefaultLinks);

    private static EditionLinks Merge(EditionLinks? configured, EditionLinks fallback) => new()
    {
        Website = Clean(configured?.Website) ?? fallback.Website,
        GitHub = Clean(configured?.GitHub),
        Models = Clean(configured?.Models),
        Docs = Clean(configured?.Docs) ?? fallback.Docs,
        VideoTutorial = Clean(configured?.VideoTutorial),
        DevTutorial = Clean(configured?.DevTutorial),
        Updates = Clean(configured?.Updates) ?? fallback.Updates,
        UpdateApi = Clean(configured?.UpdateApi) ?? fallback.UpdateApi
    };

    private static string? Clean(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    public bool ShouldUseStoredLanguage(string? savedEdition)
        => !string.IsNullOrWhiteSpace(savedEdition)
           && string.Equals(savedEdition, Profile.Edition, StringComparison.OrdinalIgnoreCase);

    private static EditionProfile Load(string applicationRoot)
    {
        if (string.IsNullOrWhiteSpace(applicationRoot))
        {
            return InternationalFallback;
        }

        var domestic = Path.Combine(applicationRoot, DomesticFileName);
        if (File.Exists(domestic))
        {
            return ReadOrDefault(domestic, DomesticFallback);
        }

        var international = Path.Combine(applicationRoot, InternationalFileName);
        return File.Exists(international)
            ? ReadOrDefault(international, InternationalFallback)
            : InternationalFallback;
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