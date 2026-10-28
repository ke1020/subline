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
public sealed record UpdateInfo(string Version, string? PageUrl);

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

    public GiteeUpdateChecker(NetworkOptions network) => _network = network;

    public async Task<UpdateInfo?> CheckLatestAsync(CancellationToken cancellationToken)
    {
        using var handler = ProxyFactory.CreateHandler(_network);
        using var client = new HttpClient(handler) { Timeout = Timeout };
        using var request = new HttpRequestMessage(HttpMethod.Get, AboutLinks.LatestReleaseApi);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd(UserAgent);

        using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

        var root = json.RootElement;
        var tag = root.TryGetProperty("tag_name", out var tagElement) ? tagElement.GetString() : null;
        if (string.IsNullOrWhiteSpace(tag))
        {
            return null;
        }

        var page = root.TryGetProperty("html_url", out var urlElement) ? urlElement.GetString() : null;
        return new UpdateInfo(ReleaseVersion.Normalize(tag),
            string.IsNullOrWhiteSpace(page) ? AboutLinks.ReleaseTag(tag) : page);
    }
}
