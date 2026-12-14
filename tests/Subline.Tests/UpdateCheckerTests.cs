using System.Text.Json;
using Subline.Core;
using Subline.Services;
using Xunit;

namespace Subline.Tests;

public sealed class UpdateCheckerTests
{
    private const string ReleaseJson =
        """
        {
          "tag_name": "v0.1.1",
          "html_url": "https://github.com/ke1020/subline/releases/tag/v0.1.1",
          "assets": [
            { "name": "SHA256SUMS.txt", "browser_download_url": "https://example.test/SHA256SUMS.txt" },
            { "name": "Subline-0.1.1-cn-win-x64.zip", "browser_download_url": "https://example.test/cn.zip" },
            { "name": "Subline-0.1.1-intl-win-x64.zip", "browser_download_url": "https://example.test/intl.zip" }
          ]
        }
        """;

    [Fact]
    public void Domestic_manifest_uses_version_and_download_url()
    {
        using var document = JsonDocument.Parse(
            """{"version":"0.1.1","downloadUrl":"https://www.xkapps.cn/apps/subline/download","publishedAt":"2026-12-14"}""");

        var info = GiteeUpdateChecker.ParseResponse(document.RootElement, "windows", "x64", isDomestic: true);

        Assert.NotNull(info);
        Assert.Equal("0.1.1", info.Version);
        Assert.Equal("https://www.xkapps.cn/apps/subline/download", info.PageUrl);
        Assert.Null(info.DownloadUrl);
        Assert.Null(info.AssetName);
    }

    [Fact]
    public void Release_response_prefers_asset_of_current_edition()
    {
        using var document = JsonDocument.Parse(ReleaseJson);

        var international = GiteeUpdateChecker.ParseResponse(document.RootElement, "windows", "x64",
            isDomestic: false);
        var domestic = GiteeUpdateChecker.ParseResponse(document.RootElement, "windows", "x64",
            isDomestic: true);

        Assert.NotNull(international);
        Assert.Equal("0.1.1", international.Version);
        Assert.Equal("https://example.test/intl.zip", international.DownloadUrl);
        Assert.Equal("Subline-0.1.1-intl-win-x64.zip", international.AssetName);

        Assert.NotNull(domestic);
        Assert.Equal("0.1.1", domestic.Version);
        Assert.Equal("https://example.test/cn.zip", domestic.DownloadUrl);
        Assert.Equal("Subline-0.1.1-cn-win-x64.zip", domestic.AssetName);
    }

    [Fact]
    public void Missing_version_returns_null()
    {
        using var document = JsonDocument.Parse("""{"downloadUrl":"https://example.test"}""");

        Assert.Null(GiteeUpdateChecker.ParseResponse(document.RootElement, "windows", "x64", isDomestic: true));
    }

    [Fact]
    public void Missing_page_url_falls_back()
    {
        using var document = JsonDocument.Parse("""{"version":"0.2.0"}""");

        var info = GiteeUpdateChecker.ParseResponse(document.RootElement, "windows", "x64", isDomestic: true,
            fallbackPageUrl: "https://example.test/download");

        Assert.NotNull(info);
        Assert.Equal("https://example.test/download", info.PageUrl);
    }

    [Fact]
    public void Edition_filter_skips_other_edition_assets()
    {
        ReleaseAsset[] assets =
        [
            new("Subline-0.1.1-cn-win-x64.zip", "https://example.test/cn.zip"),
            new("Subline-0.1.1-intl-win-x64.zip", "https://example.test/intl.zip")
        ];

        Assert.Equal("Subline-0.1.1-intl-win-x64.zip",
            ReleaseAssetPicker.Pick(assets, "windows", "x64", "intl")?.Name);
        Assert.Equal("Subline-0.1.1-cn-win-x64.zip",
            ReleaseAssetPicker.Pick(assets, "windows", "x64", "cn")?.Name);
    }

    [Fact]
    public void Neutral_assets_are_allowed_for_both_editions()
    {
        ReleaseAsset[] assets = [new("Subline-win-x64.zip", "https://example.test/win-x64.zip")];

        Assert.Equal("Subline-win-x64.zip", ReleaseAssetPicker.Pick(assets, "windows", "x64", "intl")?.Name);
        Assert.Equal("Subline-win-x64.zip", ReleaseAssetPicker.Pick(assets, "windows", "x64", "cn")?.Name);
    }

    [Fact]
    public void Other_edition_only_assets_are_not_selected()
    {
        ReleaseAsset[] assets = [new("Subline-0.1.1-cn-win-x64.zip", "https://example.test/cn.zip")];

        Assert.Null(ReleaseAssetPicker.Pick(assets, "windows", "x64", "intl"));
    }
}
