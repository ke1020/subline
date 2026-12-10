using Subline.Core;

namespace Subline.Ai.Engine;

/// <summary>
/// 一套本地推理引擎的静态约定：id、可执行文件名、安装目录、下载清单与变体优先级。
/// <para>
/// 引擎清单（<c>engines.&lt;id&gt;.json</c>）、安装器与定位器都以本记录为参数，
/// 因此新增引擎只需要加一条 <see cref="EngineSpecs"/> 条目与一份 JSON 清单。
/// </para>
/// <para>
/// 变体名（<c>cuda13</c> / <c>vulkan</c> / <c>cpu</c> …）由各引擎自己的发布包决定，
/// 这里只约定「同一变体名在目录里的优先级」。
/// </para>
/// </summary>
/// <param name="Id">清单里的引擎 id，同时是模型清单 <c>engine</c> 字段的取值。</param>
/// <param name="DisplayName">日志与提示文案里显示的名字。</param>
/// <param name="ToolsDirectory"><c>tools/</c> 下的子目录名（不同引擎互不干扰）。</param>
/// <param name="ExecutableName">用于「是否已安装」判定的可执行文件名。</param>
/// <param name="ManifestResource">嵌入清单的资源名。</param>
/// <param name="OverrideFileName">应用目录下可覆盖清单的文件名。</param>
/// <param name="VariantPreference">同一 RID 下多个构建的优先顺序；未列出的排最后。</param>
public sealed record EngineSpec(
    string Id,
    string DisplayName,
    string ToolsDirectory,
    string ExecutableName,
    string ManifestResource,
    string OverrideFileName,
    IReadOnlyList<string> VariantPreference)
{
    /// <summary>当前平台期望的 RID 目录名。</summary>
    public string Rid => EnginePlatform.Rid;

    public int VariantRank(string variant)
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

    /// <summary>纯 CPU 构建（cuda / vulkan / metal / rocm 之外的兜底）。</summary>
    public bool IsCpuVariant(string variant)
        => variant.Contains("cpu", StringComparison.OrdinalIgnoreCase);

    public bool IsGpuVariant(string variant) => !IsCpuVariant(variant);

    /// <summary>目标安装目录：<c>&lt;base&gt;/tools/&lt;ToolsDirectory&gt;/&lt;rid&gt;/&lt;variant&gt;/</c>。</summary>
    public string GetInstallDirectory(string baseDirectory, string variant)
        => Path.Combine(baseDirectory, "tools", ToolsDirectory, Rid, variant);

    /// <summary>
    /// 引擎安装根：本应用目录可写时用 <c>&lt;本应用目录&gt;/tools/&lt;id&gt;</c>，
    /// 否则（Linux 安装到 <c>/opt</c> 等只读位置）回落到 <c>&lt;数据根&gt;/tools/&lt;id&gt;</c>。
    /// 单测或调用方显式传入其它目录时仍用该目录。
    /// </summary>
    public string ResolveToolsRoot(string baseDirectory)
        => Path.Combine(ResolveToolsDirectory(baseDirectory), ToolsDirectory);

    /// <summary>解析 <c>tools</c> 根目录；只有目标确实是本应用目录时才做可写回落。</summary>
    public static string ResolveToolsDirectory(string baseDirectory)
        => IsApplicationDirectory(baseDirectory)
            ? AppPaths.WritableToolsRoot
            : Path.Combine(baseDirectory, "tools");

    private static bool IsApplicationDirectory(string baseDirectory)
    {
        try
        {
            return string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory)),
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(AppPaths.ApplicationRoot)),
                PathComparison.Comparison);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return false;
        }
    }
}

/// <summary>应用支持的全部推理引擎。</summary>
public static class EngineSpecs
{
    public const string CrispAsrId = "crispasr";

    public const string AudioCppId = "audiocpp";

    /// <summary>本地文本模型（GGUF）走 llama.cpp 的 llama-server。</summary>
    public const string LlamaCppId = "llamacpp";

    /// <summary>识别与大部分配音走 crispasr（一个二进制支持上百种 ASR/TTS 架构）。</summary>
    public static EngineSpec CrispAsr { get; } = new(
        CrispAsrId,
        "crispasr",
        "crispasr",
        OperatingSystem.IsWindows() ? "crispasr.exe" : "crispasr",
        "Subline.Ai.Engine.engines.crispasr.json",
        "engines.crispasr.json",
        CrispAsrVariantPreference());

    /// <summary>
    /// audio.cpp：Ming 3.0 TTS 这类只有 audio.cpp 实现的模型走它。
    /// 只收录不需要额外 CUDA 运行库包的构建（vulkan / metal / cpu），
    /// cuda 变体的 cudart 是另一个几百 MB 的包，暂不随应用安装。
    /// </summary>
    public static EngineSpec AudioCpp { get; } = new(
        AudioCppId,
        "audio.cpp",
        "audiocpp",
        OperatingSystem.IsWindows() ? "audiocpp_server.exe" : "audiocpp_server",
        "Subline.Ai.Engine.engines.audiocpp.json",
        "engines.audiocpp.json",
        AudioCppVariantPreference());

    /// <summary>
    /// llama.cpp：本地 GGUF 文本模型（当前用于离线翻译）的推理引擎，
    /// 以 <c>llama-server</c> 常驻进程 + OpenAI 兼容的 <c>/v1/chat/completions</c> 提供服务。
    /// 与 audio.cpp 一样只收录不需要额外 CUDA 运行库的构建（vulkan / cpu / metal），
    /// cuda 变体的 cudart 是另一个几百 MB 的包，暂不随应用安装。
    /// </summary>
    public static EngineSpec LlamaCpp { get; } = new(
        LlamaCppId,
        "llama.cpp",
        "llamacpp",
        OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server",
        "Subline.Ai.Engine.engines.llamacpp.json",
        "engines.llamacpp.json",
        LlamaCppVariantPreference());

    public static IReadOnlyList<EngineSpec> All { get; } = [CrispAsr, AudioCpp, LlamaCpp];

    public static EngineSpec? Find(string? id)
        => string.IsNullOrWhiteSpace(id)
            ? null
            : All.FirstOrDefault(spec => string.Equals(spec.Id, id.Trim(), StringComparison.OrdinalIgnoreCase));

    /// <summary>未知 id 按 crispasr 处理：它是历史行为，也是模型清单的默认引擎。</summary>
    public static EngineSpec Resolve(string? id) => Find(id) ?? CrispAsr;

    private static IReadOnlyList<string> CrispAsrVariantPreference()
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

    /// <summary>
    /// llama.cpp 的 vulkan 构建要求本机有可用的 Vulkan 设备，缺驱动时启动即失败；
    /// 1.8B 量化模型在 CPU 上也够快，因此默认优先 CPU 构建，GPU 构建留给手动放置的用户。
    /// </summary>
    private static IReadOnlyList<string> LlamaCppVariantPreference()
    {
        if (OperatingSystem.IsMacOS())
        {
            // 官方 macOS 包本身带 Metal 后端。
            return ["metal", "cpu"];
        }

        return ["cpu", "vulkan"];
    }

    private static IReadOnlyList<string> AudioCppVariantPreference()
    {
        if (OperatingSystem.IsMacOS())
        {
            return ["metal", "cpu"];
        }

        // vulkan 构建在本机无独显时也能跑（内部回退 CPU），因此排在纯 cpu 之前。
        return ["vulkan", "cpu"];
    }
}
