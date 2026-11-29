using Subline.Ai.Downloads;
using Subline.Core;
using Xunit;

namespace Subline.Tests;

/// <summary>镜像前缀只作用于 GitHub 域名，且不能重复追加；其它下载源保持原样。</summary>
public sealed class GitHubMirrorTests
{
    private const string Prefix = "https://gh-proxy.org/";

    [Theory]
    [InlineData("https://github.com/a/b/releases/download/v1/x.zip")]
    [InlineData("https://github.com/CrispStrobe/CrispASR/releases/download/v1/crisp.zip")]
    [InlineData("https://raw.githubusercontent.com/a/b/main/x.json")]
    public void Adds_prefix_to_github_urls(string url)
    {
        Assert.Equal(Prefix + url, GitHubMirror.Apply(url, Prefix));
    }

    [Theory]
    [InlineData("https://huggingface.co/cstr/x/resolve/main/x.gguf")]
    [InlineData("https://hf-mirror.com/cstr/x/resolve/main/x.gguf")]
    [InlineData("https://gitee.com/xkpro/subline/releases")]
    public void Leaves_non_github_urls_unchanged(string url)
    {
        Assert.Equal(url, GitHubMirror.Apply(url, Prefix));
    }

    [Fact]
    public void Does_not_duplicate_an_existing_prefix()
    {
        var mirrored = Prefix + "https://github.com/a/b/x.zip";

        Assert.Equal(mirrored, GitHubMirror.Apply(mirrored, Prefix));
        Assert.Equal(mirrored, GitHubMirror.Apply(mirrored, "https://gh-proxy.org"));
    }

    [Fact]
    public void Empty_prefix_means_direct_connection()
    {
        const string url = "https://github.com/a/b/x.zip";

        Assert.Equal(url, GitHubMirror.Apply(url, (string?)null));
        Assert.Equal(url, GitHubMirror.Apply(url, string.Empty));
        Assert.Equal(url, GitHubMirror.Apply(url, new NetworkOptions()));
    }

    [Fact]
    public void Network_options_supply_the_prefix()
    {
        const string url = "https://github.com/a/b/x.zip";
        var network = new NetworkOptions { GitHubMirrorPrefix = Prefix };

        Assert.Equal(Prefix + url, GitHubMirror.Apply(url, network));
    }
}