using System.Diagnostics;
using System.Net.Http;
using Subline.Core;

namespace Subline.Ai.Downloads;

/// <summary>
/// 多下载源（HuggingFace / hf-mirror）择优：并发探一次 HEAD，按首字节延迟排序再顺序尝试。
/// 原先按清单顺序硬试，国内直连 HuggingFace 往往先卡到超时才落到镜像，几秒白等。
/// </summary>
public static class MirrorSelector
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(4);

    /// <summary>
    /// 返回按延迟升序排列的地址；探测失败的排在最后并保持原顺序（稳定排序，绝不丢地址）。
    /// </summary>
    public static async Task<IReadOnlyList<string>> OrderAsync(IReadOnlyList<string> urls,
        NetworkOptions network, CancellationToken cancellationToken,
        Func<string, CancellationToken, Task<TimeSpan?>>? probe = null)
    {
        if (urls.Count <= 1)
        {
            return urls;
        }

        probe ??= (url, token) => ProbeAsync(url, network, token);

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(ProbeTimeout + TimeSpan.FromSeconds(1));

        var probed = await Task.WhenAll(urls.Select(async (url, index) =>
        {
            TimeSpan? latency;
            try
            {
                latency = await probe(url, cts.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                latency = null;
            }

            return (Url: url, Index: index, Latency: latency);
        })).ConfigureAwait(false);

        return probed
            .OrderBy(item => item.Latency ?? TimeSpan.MaxValue)
            .ThenBy(item => item.Index)
            .Select(item => item.Url)
            .ToArray();
    }

    private static async Task<TimeSpan?> ProbeAsync(string url, NetworkOptions network,
        CancellationToken cancellationToken)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return null;
        }

        using var handler = ProxyFactory.CreateSocketsHandler(network, maxConnections: 2);
        using var client = new HttpClient(handler) { Timeout = ProbeTimeout };
        using var request = new HttpRequestMessage(HttpMethod.Head, uri);

        var stopwatch = Stopwatch.StartNew();
        using var response = await client
            .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);

        stopwatch.Stop();
        return response.IsSuccessStatusCode ? stopwatch.Elapsed : null;
    }
}
