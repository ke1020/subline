using System.Runtime.InteropServices;

namespace Subline.Ai.Engine;

/// <summary>
/// crispasr 的平台约定：RID 目录名、可执行文件名与同一 RID 下多个变体的优先顺序。
/// 平台差异只允许出现在这里，宿主层（进程、HTTP、参数）保持平台无关。
/// </summary>
public static class CrispAsrPlatform
{
    /// <summary>RID（win-x64 / linux-x64 / osx-arm64 / osx-x64 …），用于 tools/crispasr/&lt;rid&gt; 目录。</summary>
    public static string Rid { get; } = ResolveRid();

    /// <summary>可执行文件名：Windows 带 .exe，其余平台不带后缀。</summary>
    public static string ExecutableName { get; } = OperatingSystem.IsWindows() ? "crispasr.exe" : "crispasr";

    /// <summary>同一 RID 下多个变体目录的优先顺序；未列出的变体排在最后。</summary>
    public static IReadOnlyList<string> VariantPreference { get; } = ResolveVariantPreference();

    public static string ResolveRid()
    {
        var architecture = RuntimeInformation.ProcessArchitecture;

        if (OperatingSystem.IsWindows())
        {
            return architecture switch
            {
                Architecture.Arm64 => "win-arm64",
                Architecture.X86 => "win-x86",
                _ => "win-x64",
            };
        }

        if (OperatingSystem.IsMacOS())
        {
            return architecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
        }

        if (OperatingSystem.IsLinux())
        {
            return architecture switch
            {
                Architecture.Arm64 => "linux-arm64",
                Architecture.Arm => "linux-arm",
                _ => "linux-x64",
            };
        }

        return "unknown";
    }

    /// <summary>按变体名在 <see cref="VariantPreference"/> 中的位置排序，未命中的排最后。</summary>
    public static int VariantRank(string variant)
    {
        for (var index = 0; index < VariantPreference.Count; index++)
        {
            if (string.Equals(VariantPreference[index], variant, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return VariantPreference.Count;
    }

    private static IReadOnlyList<string> ResolveVariantPreference()
    {
        if (OperatingSystem.IsWindows())
        {
            // 新驱动优先 cuda13，老驱动退到 cuda126 / cuda；AMD / Intel 走 vulkan；最后纯 CPU。
            return ["cuda13", "cuda126", "cuda", "vulkan", "cpu", "cpu-legacy"];
        }

        if (OperatingSystem.IsMacOS())
        {
            return ["metal", "arm64", "x86_64", "cpu", "cpu-legacy"];
        }

        if (OperatingSystem.IsLinux())
        {
            // avx512 是 CPU 优化构建：仅当 CPU 支持 AVX-512 时才应排在通用 cpu 之前。
            return ["hip", "cuda13", "cuda126", "cuda", "vulkan", "avx512", "cpu", "cpu-legacy"];
        }

        return ["cpu"];
    }
}
