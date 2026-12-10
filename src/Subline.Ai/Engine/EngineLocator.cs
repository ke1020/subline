using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using Subline.Core;

namespace Subline.Ai.Engine;

/// <summary>已定位到的引擎运行环境。</summary>
public sealed record EngineRuntime(
    EngineSpec Spec,
    string ExecutablePath,
    string Directory,
    string Variant,
    string? Version,
    bool FromPath)
{
    public string EngineId => Spec.Id;

    public string DisplayName => Version is null ? Spec.DisplayName : $"{Spec.DisplayName} {Version}";
}

/// <summary>同一 RID 下多个构建之间的优先顺序；由用户在设备选项里的选择决定。</summary>
public enum EngineVariantPreference
{
    /// <summary>交给硬件探测结果决定（集显机器上会选 CPU 构建）。</summary>
    Auto,

    /// <summary>优先 CPU 构建。</summary>
    Cpu,

    /// <summary>优先 GPU 构建（cuda / rocm / vulkan / metal）。</summary>
    Gpu
}

/// <summary>
/// 按「首选项显式路径 → tools/&lt;engine&gt;/&lt;rid&gt;/&lt;variant&gt; → tools/&lt;engine&gt;/&lt;rid&gt; →
/// tools/&lt;engine&gt; → PATH」定位引擎；POSIX 下顺带补齐执行位。
/// </summary>
public sealed partial class EngineLocator
{
    private readonly EngineSpec _spec;
    private readonly string _baseDirectory;
    private readonly string _toolsRoot;
    private readonly IReadOnlyList<string> _searchRoots;
    private readonly ConcurrentDictionary<string, (long Length, long Ticks, string? Version)> _versionCache = new();
    private readonly TimeSpan _versionTimeout;

    public EngineLocator(EngineSpec spec, string? baseDirectory = null, TimeSpan? versionTimeout = null)
    {
        _spec = spec;
        _baseDirectory = baseDirectory ?? AppContext.BaseDirectory;
        _versionTimeout = versionTimeout ?? TimeSpan.FromSeconds(8);

        // 安装根优先本应用目录；不可写时（Linux 装到 /opt 等）回落到用户数据目录。
        _toolsRoot = spec.ResolveToolsRoot(_baseDirectory);

        // 查找时两个根都要看：包管理器内置的只读引擎 + 用户后来安装 / 升级的引擎。
        var bundledRoot = Path.Combine(_baseDirectory, "tools", spec.ToolsDirectory);
        _searchRoots = string.Equals(_toolsRoot, bundledRoot, PathComparison.Comparison)
            ? [_toolsRoot]
            : [_toolsRoot, bundledRoot];
    }

    public EngineSpec Spec => _spec;

    /// <summary>实际用于安装的引擎根目录（与 <see cref="EngineInstaller.ToolsRoot"/> 一致）。</summary>
    public string ToolsRoot => _toolsRoot;

    /// <summary>当前平台期望的 RID 目录名。</summary>
    public static string Rid => EnginePlatform.Rid;

    /// <summary>快速定位（不探测版本），用于启动服务与任务。</summary>
    /// <param name="managedOnly">
    /// 只在 <c>tools/&lt;engine&gt;</c> 下查找：忽略显式路径与 PATH。配音引擎固定使用该目录中的构建。
    /// </param>
    public EngineRuntime? Resolve(string? configuredPath,
        EngineVariantPreference preference = EngineVariantPreference.Auto,
        bool managedOnly = false)
        => ResolveCandidates(configuredPath, preference, managedOnly).FirstOrDefault();

    /// <summary>定位并解析版本号；探测失败不影响定位结果，只把 Version 置空。</summary>
    public async Task<EngineRuntime?> ResolveAsync(string? configuredPath, CancellationToken cancellationToken,
        EngineVariantPreference preference = EngineVariantPreference.Auto, bool managedOnly = false)
    {
        var runtime = Resolve(configuredPath, preference, managedOnly);
        return runtime is null
            ? null
            : runtime with { Version = await GetVersionAsync(runtime.ExecutablePath, cancellationToken).ConfigureAwait(false) };
    }

    /// <summary>目标位置：tools/&lt;engine&gt;/&lt;rid&gt;/&lt;variant&gt;/&lt;exe&gt;（与安装器落盘目录一致）。</summary>
    public string GetInstallDirectory(string variant)
        => Path.Combine(_toolsRoot, _spec.Rid, variant);

    /// <summary>按优先级返回所有候选（含候选但不可执行的路径不会出现）。</summary>
    /// <param name="managedOnly">只在 <c>tools/&lt;engine&gt;</c> 下查找，忽略显式路径与 PATH。</param>
    public IEnumerable<EngineRuntime> ResolveCandidates(string? configuredPath,
        EngineVariantPreference preference = EngineVariantPreference.Auto,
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

        foreach (var toolsRoot in _searchRoots)
        {
            var ridRoot = Path.Combine(toolsRoot, _spec.Rid);

            foreach (var variantDirectory in EnumerateVariantDirectories(ridRoot, preference))
            {
                var candidate = Path.Combine(variantDirectory, _spec.ExecutableName);
                var runtime = Describe(candidate, fromPath: false);
                if (runtime is not null && seen.Add(runtime.ExecutablePath))
                {
                    yield return runtime;
                }
            }

            var directRid = Describe(Path.Combine(ridRoot, _spec.ExecutableName), fromPath: false);
            if (directRid is not null && seen.Add(directRid.ExecutablePath))
            {
                yield return directRid;
            }

            var directTools = Describe(Path.Combine(toolsRoot, _spec.ExecutableName), fromPath: false);
            if (directTools is not null && seen.Add(directTools.ExecutablePath))
            {
                yield return directTools;
            }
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
                candidate = Path.Combine(searchDirectory, _spec.ExecutableName);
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

    private EngineRuntime? Describe(string path, bool fromPath)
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
        return new EngineRuntime(_spec, fullPath, directory, InferVariant(directory, fromPath), Version: null, fromPath);
    }

    private string InferVariant(string directory, bool fromPath)
    {
        if (fromPath)
        {
            return "path";
        }

        foreach (var toolsRoot in _searchRoots)
        {
            if (PathsEqual(directory, Path.Combine(toolsRoot, _spec.Rid)))
            {
                return "default";
            }

            if (PathsEqual(directory, toolsRoot))
            {
                return "tools";
            }
        }

        return new DirectoryInfo(directory).Name;
    }

    private static bool PathsEqual(string left, string right)
        => string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(left)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(right)),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    private IEnumerable<string> EnumerateVariantDirectories(string ridRoot, EngineVariantPreference preference)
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

        // 已安装多个变体时排序：用户指定了 CPU/GPU 就按选择走，
        // 未指定时 crispasr 按本机硬件能力（集显机器上同时装了 vulkan 与 cpu，应优先 cpu），
        // 其它引擎按各自发布包约定的变体顺序。
        var hardware = _spec.Id == EngineSpecs.CrispAsrId ? CrispAsrHardwareProbe.TryGetCached() : null;
        foreach (var directory in directories
                     .OrderBy(path => SortKey(Path.GetFileName(path), hardware, preference))
                     .ThenBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase))
        {
            yield return directory;
        }
    }

    private int SortKey(string variant, CrispAsrHardware? hardware, EngineVariantPreference preference)
    {
        if (preference == EngineVariantPreference.Cpu)
        {
            return _spec.IsCpuVariant(variant) ? 0 : 10;
        }

        if (preference == EngineVariantPreference.Gpu)
        {
            var name = variant.ToLowerInvariant();
            return name.StartsWith("cuda", StringComparison.Ordinal) ? 0
                : name is "hip" or "rocm" ? 1
                : name.StartsWith("vulkan", StringComparison.Ordinal) ? 2
                : name == "metal" ? 3
                : _spec.IsCpuVariant(variant) ? 8
                : 5;
        }

        return hardware is null
            ? _spec.VariantRank(variant)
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

            var stdoutTask = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderrTask = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);

            // llama.cpp 把 --version 打到 stderr，必须两路都读，否则永远拿不到版本。
            var output = (await stdoutTask.ConfigureAwait(false)) + "\n"
                + (await stderrTask.ConfigureAwait(false));

            // llama.cpp 同时打上游语义化版本和构建号（如「version: 0.9.0-dev (build 12182, commit ...)」），
            // 用户关心的是 b12182 这种构建号，所以先认 build 关键字。
            var build = BuildKeywordPattern().Match(output);
            if (build.Success)
            {
                return $"b{build.Groups[1].Value}";
            }

            // 再认带 version 标签的语义化版本，避免把「built with Clang 20.1.8」的编译器版本当成引擎版本。
            var labeled = VersionLabeledPattern().Match(output);
            if (labeled.Success)
            {
                return labeled.Groups[1].Value;
            }

            // 最后兼容只写「version: 12182」或「b12182」的构建。
            var buildNumber = BuildNumberPattern().Match(output);
            if (buildNumber.Success)
            {
                return $"b{buildNumber.Groups[1].Value}";
            }

            var match = VersionPattern().Match(output);
            return match.Success ? match.Groups[1].Value : null;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return null;
        }
    }

    [GeneratedRegex(@"(?im)\bbuild\s*[:=]?\s*b?(\d{3,7})\b", RegexOptions.CultureInvariant)]
    private static partial Regex BuildKeywordPattern();

    [GeneratedRegex(@"(?im)\bversion\s*[:=]\s*v?(\d+\.\d+\.\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex VersionLabeledPattern();

    [GeneratedRegex(@"(?im)\b(?:version|build)\s*[:=]?\s*b?(\d{3,7})\b", RegexOptions.CultureInvariant)]
    private static partial Regex BuildNumberPattern();

    [GeneratedRegex(@"(\d+\.\d+\.\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex VersionPattern();
}
