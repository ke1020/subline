using System.Runtime.InteropServices;

namespace Subline.Core;

/// <summary>发行版附件：<paramref name="Name"/> 是文件名，<paramref name="Url"/> 是下载地址（可能为空）。</summary>
public sealed record ReleaseAsset(string Name, string? Url);

/// <summary>
/// 从发行版附件里挑「与当前平台匹配」的那一个。
/// 不按顺序取第一个：同一个 release 往往同时挂着 Windows / macOS / Linux 包，
/// 装错包比「找不到下载链接」更糟。
/// </summary>
public static class ReleaseAssetPicker
{
    /// <summary>当前平台的标识（与匹配逻辑一致的取值：windows / macos / linux，x64 / arm64 / x86）。</summary>
    public static (string Os, string Architecture) CurrentPlatform() => (
        OperatingSystem.IsWindows()
            ? "windows"
            : OperatingSystem.IsMacOS()
                ? "macos"
                : "linux",
        RuntimeInformation.OSArchitecture switch
        {
            Architecture.Arm64 => "arm64",
            Architecture.X86 => "x86",
            _ => "x64"
        });

    /// <summary>
    /// 挑匹配度最高的附件：系统匹配 2 分、架构匹配再加 2 分；系统不匹配的一律排除。
    /// 同分取先出现的（通常是上传顺序里的主包）。没有可用附件时返回 <c>null</c>。
    /// 指定 <paramref name="edition"/>（<c>cn</c> / <c>intl</c>）时，排除另一发行版专属的附件；
    /// 文件名不含发行版标识的附件视为通用包，两个发行版都可选。
    /// </summary>
    public static ReleaseAsset? Pick(IEnumerable<ReleaseAsset> assets, string os, string architecture,
        string? edition = null)
    {
        ReleaseAsset? best = null;
        var bestScore = 0;

        foreach (var asset in assets)
        {
            if (string.IsNullOrWhiteSpace(asset.Name))
            {
                continue;
            }

            var tokens = Tokenize(asset.Name);
            if (!MatchesOs(tokens, os) || !MatchesEdition(tokens, edition))
            {
                continue;
            }

            var score = 2 + (MatchesArchitecture(tokens, architecture) ? 2 : 0);
            if (score > bestScore)
            {
                best = asset;
                bestScore = score;
            }
        }

        return best;
    }

    private static bool MatchesEdition(HashSet<string> tokens, string? edition)
    {
        if (string.IsNullOrWhiteSpace(edition))
        {
            return true;
        }

        var isCn = tokens.Contains("cn");
        var isIntl = tokens.Contains("intl");
        if (!isCn && !isIntl)
        {
            return true;
        }

        return edition.Equals("cn", StringComparison.OrdinalIgnoreCase) ? isCn : isIntl;
    }

    /// <summary>文件名按非字母数字切词：<c>subline-win-x64.zip</c> → [subline, win, x64, zip]。</summary>
    private static HashSet<string> Tokenize(string name)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var start = -1;

        for (var index = 0; index <= name.Length; index++)
        {
            var isToken = index < name.Length && char.IsLetterOrDigit(name[index]);
            if (isToken)
            {
                if (start < 0)
                {
                    start = index;
                }

                continue;
            }

            if (start >= 0)
            {
                tokens.Add(name[start..index].ToLowerInvariant());
                start = -1;
            }
        }

        return tokens;
    }

    /// <summary>
    /// 按词匹配而不是子串：<c>darwin</c> 里含 <c>win</c>，
    /// 用 <c>Contains("win")</c> 会把 macOS 包误判成 Windows 包。
    /// </summary>
    private static bool MatchesOs(HashSet<string> tokens, string os) => os switch
    {
        "windows" => tokens.Overlaps(["win", "windows", "win32", "win64", "exe", "msi"]),
        "macos" => tokens.Overlaps(["macos", "mac", "osx", "darwin", "dmg"]),
        "linux" => tokens.Overlaps(["linux", "appimage", "deb", "rpm", "tar"]),
        _ => false
    };

    private static bool MatchesArchitecture(HashSet<string> tokens, string architecture) => architecture switch
    {
        "arm64" => tokens.Overlaps(["arm64", "aarch64"]),
        "x86" => tokens.Overlaps(["x86", "i386"]),
        // x86_64 会被切成 x86 + 64 两个词，单独判一次。
        "x64" => tokens.Overlaps(["x64", "amd64"]) || (tokens.Contains("x86") && tokens.Contains("64")),
        _ => false
    };
}
