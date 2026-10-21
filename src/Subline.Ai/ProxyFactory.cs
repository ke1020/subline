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