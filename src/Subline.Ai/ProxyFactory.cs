namespace Subline.Ai;

using System.Net;
using System.Net.Http;
using Subline.Core;

public static class ProxyFactory
{
    public static HttpClientHandler CreateHandler(NetworkOptions options)
    {
        var proxy = Create(options);
        return new HttpClientHandler
        {
            Proxy = proxy,
            UseProxy = proxy is not null
        };
    }

    /// <summary>
    /// 下载 / 探测用的原生 Sockets 处理器：默认处理器只给 2 条连接且不设连接超时，
    /// 分片并行下载会卡在连接排队上；这里放宽并发并显式给连接超时，失败能尽快换源。
    /// </summary>
    public static SocketsHttpHandler CreateSocketsHandler(NetworkOptions options, int maxConnections = 8)
    {
        var proxy = Create(options);
        return new SocketsHttpHandler
        {
            Proxy = proxy,
            UseProxy = proxy is not null,
            MaxConnectionsPerServer = maxConnections,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
            AutomaticDecompression = DecompressionMethods.None,
            AllowAutoRedirect = true
        };
    }

    public static IWebProxy? Create(NetworkOptions options)
    {
        if (!options.ProxyEnabled || string.IsNullOrWhiteSpace(options.ProxyUrl))
        {
            return null;
        }

        return Uri.TryCreate(options.ProxyUrl.Trim(), UriKind.Absolute, out var uri)
            ? new WebProxy(uri)
            : null;
    }
}