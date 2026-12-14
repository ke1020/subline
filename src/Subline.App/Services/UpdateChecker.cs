using System.Net.Http;
using System.Text.Json;
using Subline.Ai;
using Subline.Core;

namespace Subline.Services;

/// <summary>「关于」页的更新检查状态，文案由 ViewModel 按当前语言翻译。</summary>
public enum UpdateCheckState
{
    /// <summary>尚未检查。</summary>
    Idle,

    /// <summary>正在请求。</summary>
    Checking,

    /// <summary>已是最新版本。</summary>
    UpToDate,

    /// <summary>有新版本可用。</summary>
    Available,

    /// <summary>请求失败（断网、接口异常、返回体无法解析）。</summary>
    Failed
}

/// <summary>一次更新检查的结果。</summary>
/// <param name="Version">最新版本号，已去掉 <c>v</c> 前缀。</param>
/// <param name="PageUrl">对应的发行版页面；接口没给出时为 <c>null</c>。</param>
/// <param name="AssetName">与本机平台匹配的附件文件名；没有可用附件时为 <c>null</c>。</param>
/// <param name="DownloadUrl">与该附件对应的下载地址；为 <c>null</c> 时回落到页面地址。</param>
public sealed record UpdateInfo(string Version, string? PageUrl, string? AssetName = null,
    string? DownloadUrl = null);

/// <summary>更新检查：只在用户点「检查更新」时调用，不做后台轮询。</summary>
public interface IUpdateChecker
{
    /// <summary>取最新发行版信息；接口返回体缺少版本号时返回 <c>null</c>。</summary>
    Task<UpdateInfo?> CheckLatestAsync(CancellationToken cancellationToken);
}

/// <summary>
/// 走 Gitee OpenAPI 的 <c>releases/latest</c>，公开仓库不需要令牌。
/// 每次检查现建 <see cref="HttpClient"/>：这样「高级」页里刚改的代理设置能立刻生效，
/// 手动检查的频率也远低于连接池省下来的开销。
/// </summary>
public sealed class GiteeUpdateChecker : IUpdateChecker
{
    private const string UserAgent = "Subline-UpdateCheck";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    private readonly NetworkOptions _network;
    private readonly IEditionService _edition;

    public GiteeUpdateChecker(NetworkOptions network, IEditionService edition)
    {
        _network = network;
        _edition = edition;
    }

    public async Task<UpdateInfo?> CheckLatestAsync(CancellationToken cancellationToken)
    {
        using var handler = ProxyFactory.CreateHandler(_network);
        using var client = new HttpClient(handler) { Timeout = Timeout };
        using var request = new HttpRequestMessage(HttpMethod.Get,
            _edition.Links.UpdateManifest ?? AboutLinks.LatestReleaseApi);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd(UserAgent);

        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var (os, architecture) = ReleaseAssetPicker.CurrentPlatform();
        var fallbackPageUrl = _edition.Links.UpdateManifest ?? _edition.Links.OfficialWebsite;
        return ParseResponse(json.RootElement, os, architecture, _edition.IsDomestic, fallbackPageUrl);
    }

    /// <summary>
    /// 解析两种更新源响应：Release API（<c>tag_name</c> + <c>html_url</c> + <c>assets</c>）与
    /// 自定义更新清单（<c>version</c> + <c>downloadUrl</c>，如国内版 <c>update.json</c>）。
    /// 缺少版本号时返回 <c>null</c>；附件按当前平台与发行版筛选。
    /// </summary>
    public static UpdateInfo? ParseResponse(JsonElement root, string os, string architecture,
        bool isDomestic, string? fallbackPageUrl = null)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        var tag = ReadString(root, "tag_name", "version");
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        var page = ReadString(root, "html_url", "downloadUrl");
        if (string.IsNullOrWhiteSpace(page))
        {
            page = fallbackPageUrl;
        }

        if (string.IsNullOrWhiteSpace(page))
        {
            page = AboutLinks.ReleaseTag(tag);
        }

        var asset = ReleaseAssetPicker.Pick(ReadAssets(root), os, architecture,
            isDomestic ? EditionService.DomesticEdition : EditionService.InternationalEdition);

        return new UpdateInfo(ReleaseVersion.Normalize(tag), page, asset?.Name, asset?.Url);
    }

    private static string? ReadString(JsonElement root, params string[] names)
    {
        foreach (var name in names)
        {
            if (root.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String)
            {
                var value = element.GetString();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    return value.Trim();
                }
            }
        }

        return null;
    }

    /// <summary>Gitee v5 的 release 附件字段为 <c>name</c> + <c>browser_download_url</c>。</summary>
    private static IEnumerable<ReleaseAsset> ReadAssets(JsonElement root)
    {
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array)
        {
            yield break;
        }

        foreach (var asset in assets.EnumerateArray())
        {
            var name = asset.TryGetProperty("name", out var nameElement) ? nameElement.GetString() : null;
            var url = asset.TryGetProperty("browser_download_url", out var urlElement)
                ? urlElement.GetString()
                : null;

            if (!string.IsNullOrWhiteSpace(name))
            {
                yield return new ReleaseAsset(name, string.IsNullOrWhiteSpace(url) ? null : url);
            }
        }
    }
}
