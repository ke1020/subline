namespace Subline.Core;

public sealed class NetworkOptions
{
    public bool ProxyEnabled { get; set; }

    public string? ProxyUrl { get; set; }

    /// <summary>
    /// GitHub 下载镜像前缀（如 <c>https://gh-proxy.org/</c>）。国内版由发行配置注入；
    /// 为空表示直连，不对地址做任何改写。
    /// </summary>
    public string? GitHubMirrorPrefix { get; set; }
}