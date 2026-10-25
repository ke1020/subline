using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Subline.Ai.Engine;

/// <summary>
/// crispasr 报告的计算设备。<paramref name="Index"/> 是在 GPU 中的序号，
/// 正好对应命令行的 <c>-dev N</c>。
/// </summary>
public sealed record CrispAsrDeviceInfo(int Index, string Kind, string Name, string Description, string Memory)
{
    public bool IsCpu => Kind.Equals("cpu", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// 用 <c>crispasr --diagnostics</c> 枚举实际可用设备：只有真正被引擎看到的 GPU
/// 才会出现在识别设备下拉里，序号与 <c>-dev N</c> 一致。
/// </summary>
public static partial class CrispAsrDeviceProbe
{
    private static readonly ConcurrentDictionary<string, CacheEntry> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <summary>取已探测结果（按路径 + 大小 + 修改时间缓存）；未探测过时返回 null。</summary>
    public static IReadOnlyList<CrispAsrDeviceInfo>? TryGetCached(string? executablePath)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return null;
        }

        try
        {
            var info = new FileInfo(executablePath);
            return Cache.TryGetValue(info.FullName, out var entry)
                   && entry.Length == info.Length
                   && entry.Ticks == info.LastWriteTimeUtc.Ticks
                ? entry.Devices
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>运行 --diagnostics 枚举设备；失败时返回空列表（调用方回退到默认选项）。</summary>
    public static async Task<IReadOnlyList<CrispAsrDeviceInfo>> ProbeAsync(string executablePath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(executablePath) || !File.Exists(executablePath))
        {
            return Array.Empty<CrispAsrDeviceInfo>();
        }

        FileInfo info;
        try
        {
            info = new FileInfo(executablePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Array.Empty<CrispAsrDeviceInfo>();
        }

        if (Cache.TryGetValue(info.FullName, out var cached)
            && cached.Length == info.Length
            && cached.Ticks == info.LastWriteTimeUtc.Ticks)
        {
            return cached.Devices;
        }

        var output = await RunDiagnosticsAsync(executablePath, cancellationToken).ConfigureAwait(false);
        if (output is null)
        {
            return Array.Empty<CrispAsrDeviceInfo>();
        }

        var devices = Parse(output);
        Cache[info.FullName] = new CacheEntry(info.Length, info.LastWriteTimeUtc.Ticks, devices);
        return devices;
    }

    private static async Task<string?> RunDiagnosticsAsync(string executablePath, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(Timeout);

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
                    StandardOutputEncoding = Encoding.UTF8,
                    StandardErrorEncoding = Encoding.UTF8
                },
            };

            process.StartInfo.ArgumentList.Add("--diagnostics");
            if (!process.Start())
            {
                return null;
            }

            // crispasr 把诊断信息写到 stderr，stderr 与 stdout 都要收。
            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return await stdout.ConfigureAwait(false) + await stderr.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException
                                       or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>解析 diagnostics 输出：优先 registered devices 段，缺失时退回 ggml backend 的枚举行。</summary>
    private static IReadOnlyList<CrispAsrDeviceInfo> Parse(string output)
    {
        var lines = output.Split('\n');
        var devices = new List<CrispAsrDeviceInfo>();
        var gpuIndex = 0;
        var hasRegisteredSection = false;

        foreach (var line in lines)
        {
            var match = RegisteredDevicePattern().Match(line);
            if (!match.Success)
            {
                continue;
            }

            var kind = match.Groups["kind"].Value.Trim();
            if (kind.Equals("cpu", StringComparison.OrdinalIgnoreCase))
            {
                hasRegisteredSection = true;
                continue;
            }

            hasRegisteredSection = true;
            devices.Add(new CrispAsrDeviceInfo(gpuIndex++, kind, match.Groups["name"].Value.Trim(),
                match.Groups["desc"].Value.Trim(), match.Groups["mem"].Value.Trim()));
        }

        if (hasRegisteredSection)
        {
            return devices;
        }

        // 老版本没有 registered devices 段时，退回 ggml backend 的枚举行。
        foreach (var line in lines)
        {
            var fallback = GgmlDevicePattern().Match(line);
            if (fallback.Success)
            {
                devices.Add(new CrispAsrDeviceInfo(gpuIndex++, "gpu",
                    $"GPU {fallback.Groups["index"].Value.Trim()}",
                    fallback.Groups["desc"].Value.Trim(), string.Empty));
            }
        }

        return devices;
    }

    private sealed record CacheEntry(long Length, long Ticks, IReadOnlyList<CrispAsrDeviceInfo> Devices);

    // [0] igpu   name=Vulkan0 desc=AMD Radeon 780M Graphics mem=18391/19359 MiB id=?
    [GeneratedRegex(
        @"^\s*\[(?<index>\d+)\]\s+(?<kind>[A-Za-z]+)\s+name=(?<name>\S+)\s+desc=(?<desc>.+?)\s+mem=(?<mem>\S+\s+\S+)",
        RegexOptions.CultureInvariant)]
    private static partial Regex RegisteredDevicePattern();

    // ggml_vulkan: 0 = AMD Radeon 780M Graphics (AMD proprietary driver) | uma: 1 | ...
    [GeneratedRegex(@"ggml_\w+:\s+(?<index>\d+)\s+=\s+(?<desc>.+?)(?:\s+\|\s+|$)",
        RegexOptions.CultureInvariant)]
    private static partial Regex GgmlDevicePattern();
}
