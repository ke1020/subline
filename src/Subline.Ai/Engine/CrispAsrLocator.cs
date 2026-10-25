using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Subline.Ai.Engine;

/// <summary>已定位到的 crispasr 运行环境。</summary>
public sealed record CrispAsrRuntime(
    string ExecutablePath,
    string Directory,
    string Variant,
    string? Version,
    bool FromPath)
{
    public string DisplayName => Version is null ? "crispasr" : $"crispasr {Version}";
}

/// <summary>同一 RID 下多个构建之间的优先顺序；由用户在识别设备里的选择决定。</summary>
public enum CrispAsrVariantPreference
{
    /// <summary>交给硬件探测结果决定（集显机器上会选 CPU 构建）。</summary>
    Auto,

    /// <summary>优先 CPU 构建。</summary>
    Cpu,

    /// <summary>优先 GPU 构建（cuda / rocm / vulkan / metal）。</summary>
    Gpu
}

/// <summary>
/// 按「首选项显式路径 → tools/crispasr/&lt;rid&gt;/&lt;variant&gt; → tools/crispasr/&lt;rid&gt; →
/// tools/crispasr → PATH」定位 crispasr；POSIX 下顺带补齐执行位。
/// </summary>
public sealed partial class CrispAsrLocator
{
    private readonly string _baseDirectory;
    private readonly ConcurrentDictionary<string, (long Length, long Ticks, string? Version)> _versionCache = new();
    private readonly TimeSpan _versionTimeout;

    public CrispAsrLocator(string? baseDirectory = null, TimeSpan? versionTimeout = null)
    {
        _baseDirectory = baseDirectory ?? AppContext.BaseDirectory;
        _versionTimeout = versionTimeout ?? TimeSpan.FromSeconds(8);
    }

    /// <summary>当前平台期望的 RID 目录名。</summary>
    public static string Rid => CrispAsrPlatform.Rid;

    /// <summary>快速定位（不探测版本），用于启动服务与配音任务。</summary>
    /// <param name="managedOnly">
    /// 只在 <c>tools/crispasr</c> 下查找：忽略显式路径与 PATH。配音引擎固定使用该目录中的构建。
    /// </param>
    public CrispAsrRuntime? Resolve(string? configuredPath,
        CrispAsrVariantPreference preference = CrispAsrVariantPreference.Auto,
        bool managedOnly = false)
        => ResolveCandidates(configuredPath, preference, managedOnly).FirstOrDefault();

    /// <summary>定位并解析版本号；探测失败不影响定位结果，只把 Version 置空。</summary>
    public async Task<CrispAsrRuntime?> ResolveAsync(string? configuredPath, CancellationToken cancellationToken,
        CrispAsrVariantPreference preference = CrispAsrVariantPreference.Auto, bool managedOnly = false)
    {
        var runtime = Resolve(configuredPath, preference, managedOnly);
        return runtime is null
            ? null
            : runtime with { Version = await GetVersionAsync(runtime.ExecutablePath, cancellationToken).ConfigureAwait(false) };
    }

    /// <summary>目标位置：tools/crispasr/&lt;rid&gt;/&lt;variant&gt;/crispasr[.exe]。</summary>
    public string GetInstallDirectory(string variant)
        => Path.Combine(_baseDirectory, "tools", "crispasr", CrispAsrPlatform.Rid, variant);

    /// <summary>按优先级返回所有候选（含候选但不可执行的路径不会出现）。</summary>
    /// <param name="managedOnly">只在 <c>tools/crispasr</c> 下查找，忽略显式路径与 PATH。</param>
    public IEnumerable<CrispAsrRuntime> ResolveCandidates(string? configuredPath,
        CrispAsrVariantPreference preference = CrispAsrVariantPreference.Auto,
        bool managedOnly = false)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (!managedOnly && !string.IsNullOrWhiteSpace(configuredPath))
        {
            var explicitRuntime = Describe(configuredPath, fromPath: false);
            if (explicitRuntime is not null && seen.Add(explicitRuntime.ExecutablePath))
            {
                yield return explicitRuntime;
            }
        }

        var toolsRoot = Path.Combine(_baseDirectory, "tools", "crispasr");
        var ridRoot = Path.Combine(toolsRoot, CrispAsrPlatform.Rid);

        foreach (var variantDirectory in EnumerateVariantDirectories(ridRoot, preference))
        {
            var candidate = Path.Combine(variantDirectory, CrispAsrPlatform.ExecutableName);
            var runtime = Describe(candidate, fromPath: false);
            if (runtime is not null && seen.Add(runtime.ExecutablePath))
            {
                yield return runtime;
            }
        }

        var directRid = Describe(Path.Combine(ridRoot, CrispAsrPlatform.ExecutableName), fromPath: false);
        if (directRid is not null && seen.Add(directRid.ExecutablePath))
        {
            yield return directRid;
        }

        var directTools = Describe(Path.Combine(toolsRoot, CrispAsrPlatform.ExecutableName), fromPath: false);
        if (directTools is not null && seen.Add(directTools.ExecutablePath))
        {
            yield return directTools;
        }

        if (managedOnly)
        {
            yield break;
        }

        foreach (var searchDirectory in EnumeratePathDirectories())
        {
            string candidate;
            try
            {
                candidate = Path.Combine(searchDirectory, CrispAsrPlatform.ExecutableName);
            }
            catch (ArgumentException)
            {
                continue;
            }

            var runtime = Describe(candidate, fromPath: true);
            if (runtime is not null && seen.Add(runtime.ExecutablePath))
            {
                yield return runtime;
            }
        }
    }

    /// <summary>POSIX 下确保目标文件带执行位；Windows 直接返回 true。</summary>
    public static bool EnsureExecutable(string path)
    {
        if (OperatingSystem.IsWindows() || !File.Exists(path))
        {
            return File.Exists(path);
        }

        try
        {
            var mode = File.GetUnixFileMode(path);
            if ((mode & UnixFileMode.UserExecute) != 0)
            {
                return true;
            }

            File.SetUnixFileMode(path, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    private CrispAsrRuntime? Describe(string path, bool fromPath)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
        {
            return null;
        }

        var fullPath = Path.GetFullPath(path);
        if (!EnsureExecutable(fullPath))
        {
            return null;
        }

        var directory = Path.GetDirectoryName(fullPath) ?? string.Empty;
        return new CrispAsrRuntime(fullPath, directory, InferVariant(directory, fromPath), Version: null, fromPath);
    }

    private string InferVariant(string directory, bool fromPath)
    {
        if (fromPath)
        {
            return "path";
        }

        var toolsRoot = Path.Combine(_baseDirectory, "tools", "crispasr");
        var ridRoot = Path.Combine(toolsRoot, CrispAsrPlatform.Rid);

        if (PathsEqual(directory, ridRoot))
        {
            return "default";
        }

        if (PathsEqual(directory, toolsRoot))
        {
            return "tools";
        }

        return new DirectoryInfo(directory).Name;
    }

    private static bool PathsEqual(string left, string right)
        => string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private IEnumerable<string> EnumerateVariantDirectories(string ridRoot, CrispAsrVariantPreference preference)
    {
        string[] directories;
        try
        {
            if (!System.IO.Directory.Exists(ridRoot))
            {
                yield break;
            }

            directories = System.IO.Directory.GetDirectories(ridRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            yield break;
        }

        // 已安装多个变体时排序：用户在识别设备里指定了 CPU/GPU 就按选择走，
        // 未指定时按本机硬件能力（集显机器上同时装了 vulkan 与 cpu，应优先 cpu）。
        var hardware = CrispAsrHardwareProbe.TryGetCached();
        foreach (var directory in directories
                     .OrderBy(path => SortKey(Path.GetFileName(path), hardware, preference))
                     .ThenBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
        {
            yield return directory;
        }
    }

    private static int SortKey(string variant, CrispAsrHardware? hardware, CrispAsrVariantPreference preference)
    {
        if (preference == CrispAsrVariantPreference.Cpu)
        {
            return IsCpuVariant(variant) ? 0 : 10;
        }

        if (preference == CrispAsrVariantPreference.Gpu)
        {
            var name = variant.ToLowerInvariant();
            return name.StartsWith("cuda", StringComparison.Ordinal) ? 0
                : name is "hip" or "rocm" ? 1
                : name.StartsWith("vulkan", StringComparison.Ordinal) ? 2
                : name == "metal" ? 3
                : IsCpuVariant(variant) ? 8
                : 5;
        }

        return hardware is null
            ? CrispAsrPlatform.VariantRank(variant)
            : CrispAsrHardwareProbe.ScoreVariant(variant, hardware);
    }

    /// <summary>该变体是否为纯 CPU 构建。</summary>
    public static bool IsCpuVariant(string? variant)
        => variant is not null
           && variant.StartsWith("cpu", StringComparison.OrdinalIgnoreCase);

    /// <summary>该变体是否为 GPU 构建（cuda / rocm / hip / vulkan / metal）。</summary>
    public static bool IsGpuVariant(string? variant)
    {
        if (string.IsNullOrWhiteSpace(variant))
        {
            return false;
        }

        return variant.StartsWith("cuda", StringComparison.OrdinalIgnoreCase)
               || variant.StartsWith("vulkan", StringComparison.OrdinalIgnoreCase)
               || variant.StartsWith("rocm", StringComparison.OrdinalIgnoreCase)
               || variant.Equals("hip", StringComparison.OrdinalIgnoreCase)
               || variant.Equals("metal", StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> EnumeratePathDirectories()
    {
        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
        {
            yield break;
        }

        foreach (var entry in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var directory = entry.Trim().Trim('"');
            if (directory.Length > 0)
            {
                yield return directory;
            }
        }
    }

    /// <summary>读取指定可执行文件的版本号（按路径+大小+修改时间缓存）；失败返回 null。</summary>
    public async Task<string?> GetVersionAsync(string executablePath, CancellationToken cancellationToken)
    {
        FileInfo info;
        try
        {
            info = new FileInfo(executablePath);
            if (!info.Exists)
            {
                return null;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        var key = info.FullName;
        if (_versionCache.TryGetValue(key, out var cached)
            && cached.Length == info.Length
            && cached.Ticks == info.LastWriteTimeUtc.Ticks)
        {
            return cached.Version;
        }

        var version = await ProbeVersionAsync(executablePath, cancellationToken).ConfigureAwait(false);
        _versionCache[key] = (info.Length, info.LastWriteTimeUtc.Ticks, version);
        return version;
    }

    private async Task<string?> ProbeVersionAsync(string executablePath, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_versionTimeout);

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(executablePath)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };

            process.StartInfo.ArgumentList.Add("--version");
            if (!process.Start())
            {
                return null;
            }

            var output = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);

            var match = VersionPattern().Match(output);
            if (match.Success)
            {
                return match.Groups[1].Value;
            }

            return null;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    [GeneratedRegex(@"(\d+\.\d+\.\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
}
