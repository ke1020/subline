using Subline.Core;

namespace Subline.Ai.Downloads;

/// <summary>
/// 国内版把 GitHub 下载地址改写为「镜像前缀 + 原地址」（如
/// <c>https://gh-proxy.org/https://github.com/...</c>）。只改写 GitHub 域名，
/// HuggingFace / hf-mirror / Gitee 等地址保持原样；已经带前缀的地址不重复追加。
/// </summary>
public static class GitHubMirror
{
    public const string DefaultPrefix = "https://gh-proxy.org/";

    public static string Apply(string url, NetworkOptions network)
        => Apply(url, network.GitHubMirrorPrefix);

    public static string Apply(string url, string? mirrorPrefix)
    {
        if (string.IsNullOrWhiteSpace(url) || string.IsNullOrWhiteSpace(mirrorPrefix))
        {
            return url;
        }

        var prefix = mirrorPrefix.Trim().TrimEnd('/');
        if (url.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase))
        {
            return url;
        }

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || !IsGitHubHost(uri.Host))
        {
            return url;
        }

        return prefix + "/" + url;
    }

    private static bool IsGitHubHost(string host)
        => host.Equals("github.com", StringComparison.OrdinalIgnoreCase)
           || host.Equals("www.github.com", StringComparison.OrdinalIgnoreCase)
           || host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase);
}