using Subline.Localization;
using Subline.Services;
using Xunit;

namespace Subline.Tests;

/// <summary>版本配置只读应用目录里的 JSON，用例全部落在临时目录，不碰真实安装位置。</summary>
public sealed class EditionServiceTests : IDisposable
{
    private const string MirrorPrefix = "https://gh-proxy.org/";

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "subline-edition-" + Guid.NewGuid().ToString("N"));

    public EditionServiceTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
            // 清理失败不影响断言结果。
        }
    }

    [Fact]
    public void Domestic_config_disables_downloads_and_enables_mirror_by_default()
    {
        Write(EditionService.DomesticFileName,
            """{"edition":"cn","defaultLanguage":"zh-Hans","allowDownloads":false,"githubMirrorEnabled":true,"githubMirrorPrefix":"https://gh-proxy.org/"}""");

        var service = new EditionService(_root);

        Assert.True(service.IsDomestic);
        Assert.False(service.AllowsDownloads);
        Assert.True(service.GitHubMirrorEnabled);
        Assert.Equal(MirrorPrefix, service.GitHubMirrorPrefix);
        Assert.Equal(AppLanguage.ZhHans, service.DefaultLanguage);
    }

    /// <summary>打开总开关后，模型与运行时共用这一项即可恢复在线下载 / 安装。</summary>
    [Fact]
    public void Domestic_downloads_follow_the_master_switch()
    {
        Write(EditionService.DomesticFileName,
            """{"edition":"cn","allowDownloads":true,"githubMirrorEnabled":true,"githubMirrorPrefix":"https://gh-proxy.org/"}""");

        var service = new EditionService(_root);

        Assert.True(service.AllowsDownloads);
        Assert.Equal(MirrorPrefix, service.GitHubMirrorPrefix);
    }

    [Fact]
    public void International_config_allows_downloads_without_mirror()
    {
        Write(EditionService.InternationalFileName,
            """{"edition":"intl","defaultLanguage":"en","allowDownloads":true,"githubMirrorEnabled":false}""");

        var service = new EditionService(_root);

        Assert.False(service.IsDomestic);
        Assert.True(service.AllowsDownloads);
        Assert.False(service.GitHubMirrorEnabled);
        Assert.Null(service.GitHubMirrorPrefix);
        Assert.Equal(AppLanguage.English, service.DefaultLanguage);
    }

    /// <summary>镜像开关关闭时即使配了前缀也不生效，下载走原网址。</summary>
    [Fact]
    public void Mirror_switch_off_ignores_the_prefix()
    {
        Write(EditionService.DomesticFileName,
            """{"edition":"cn","allowDownloads":true,"githubMirrorEnabled":false,"githubMirrorPrefix":"https://gh-proxy.org/"}""");

        var service = new EditionService(_root);

        Assert.True(service.AllowsDownloads);
        Assert.False(service.GitHubMirrorEnabled);
        Assert.Null(service.GitHubMirrorPrefix);
    }

    /// <summary>发布包理论上只会带一份；万一同时存在，以更受限的国内版为准。</summary>
    [Fact]
    public void Domestic_file_wins_when_both_exist()
    {
        Write(EditionService.InternationalFileName,
            """{"edition":"intl","allowDownloads":true}""");
        Write(EditionService.DomesticFileName,
            """{"edition":"cn","allowDownloads":false}""");

        var service = new EditionService(_root);

        Assert.True(service.IsDomestic);
        Assert.False(service.AllowsDownloads);
    }

    [Fact]
    public void Missing_config_falls_back_to_international()
    {
        var service = new EditionService(_root);

        Assert.False(service.IsDomestic);
        Assert.True(service.AllowsDownloads);
        Assert.False(service.GitHubMirrorEnabled);
        Assert.Null(service.GitHubMirrorPrefix);
        Assert.Equal(AppLanguage.English, service.DefaultLanguage);
    }

    [Fact]
    public void Broken_domestic_config_stays_restricted()
    {
        Write(EditionService.DomesticFileName, "{ not json");

        var service = new EditionService(_root);

        Assert.True(service.IsDomestic);
        Assert.False(service.AllowsDownloads);
        Assert.True(service.GitHubMirrorEnabled);
        Assert.Equal(MirrorPrefix, service.GitHubMirrorPrefix);
        Assert.Equal(AppLanguage.ZhHans, service.DefaultLanguage);
    }

    /// <summary>旧配置没有 allowDownloads：国内版按默认关闭处理，不因旧细项字段被忽略而放开。</summary>
    [Fact]
    public void Legacy_domestic_config_without_switches_stays_off()
    {
        Write(EditionService.DomesticFileName,
            """{"edition":"cn","allowModelDownload":false,"allowEngineDownload":false}""");

        var service = new EditionService(_root);

        Assert.False(service.AllowsDownloads);
    }

    [Fact]
    public void Legacy_international_config_without_switches_allows_downloads()
    {
        Write(EditionService.InternationalFileName,
            """{"edition":"intl","allowModelDownload":true,"allowEngineDownload":true}""");

        var service = new EditionService(_root);

        Assert.True(service.AllowsDownloads);
    }

    /// <summary>旧语言设置可能来自另一版本：换版本启动时不沿用，回到该版本默认语言。</summary>
    [Fact]
    public void Stored_language_is_only_reused_within_the_same_edition()
    {
        Write(EditionService.InternationalFileName,
            """{"edition":"intl","allowDownloads":true}""");

        var service = new EditionService(_root);

        Assert.True(service.ShouldUseStoredLanguage("intl"));
        Assert.False(service.ShouldUseStoredLanguage("cn"));
        Assert.False(service.ShouldUseStoredLanguage(null));
    }

    /// <summary>links 段由发行配置决定；官网 / 更新地址缺省时回退内置默认，GitHub 与模型页留空即不展示。</summary>
    [Fact]
    public void Links_are_read_from_config()
    {
        Write(EditionService.DomesticFileName,
            """{"edition":"cn","links":{"website":"https://example.com/site","github":"https://github.com/example/subline","models":"https://example.com/models","updates":"https://example.com/updates","videoTutorial":"https://example.com/video","devTutorial":"https://example.com/dev"}}""");

        var service = new EditionService(_root);

        Assert.Equal("https://example.com/site", service.Links.Website);
        Assert.Equal("https://github.com/example/subline", service.Links.GitHub);
        Assert.Equal("https://example.com/models", service.Links.Models);
        Assert.Equal("https://example.com/updates", service.Links.Updates);
        Assert.Equal("https://example.com/video", service.Links.VideoTutorial);
        Assert.Equal("https://example.com/dev", service.Links.DevTutorial);
    }

    [Fact]
    public void Missing_links_fall_back_and_empty_github_is_hidden()
    {
        Write(EditionService.DomesticFileName, """{"edition":"cn","links":{"github":""}}""");

        var service = new EditionService(_root);

        Assert.Equal(AboutLinks.Site, service.Links.Website);
        Assert.Equal(AboutLinks.Docs, service.Links.Docs);
        Assert.Null(service.Links.Updates);
        Assert.Equal(AboutLinks.LatestReleaseApi, service.Links.UpdateApi);
        Assert.Null(service.Links.GitHub);
        Assert.Null(service.Links.Models);
        Assert.Null(service.Links.VideoTutorial);
        Assert.Null(service.Links.DevTutorial);
    }

    private void Write(string name, string content)
        => File.WriteAllText(Path.Combine(_root, name), content);
}