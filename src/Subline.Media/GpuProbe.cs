using System.Diagnostics;

namespace Subline.Media;

/// <summary>本机显卡快照，仅用于状态栏展示。</summary>
/// <param name="Name">显卡型号，例如 <c>NVIDIA GeForce RTX 4070 Ti</c>。</param>
/// <param name="DriverVersion">驱动版本，nvidia-smi 以外的来源通常拿不到。</param>
/// <param name="Backend">信息来源（nvidia-smi / rocm-smi / wmi），便于排查。</param>
public sealed record GpuInfo(string Name, string? DriverVersion, string Backend);

public interface IGpuProbe
{
    /// <summary>探测本机显卡；探测不到返回 <c>null</c>。结果会缓存。</summary>
    Task<GpuInfo?> DetectAsync(CancellationToken cancellationToken = default);

    void Reset();
}

/// <summary>
/// 依次尝试 nvidia-smi → rocm-smi → Win32_VideoController 获取显卡型号与驱动版本。
/// 探测只为展示，失败一律按「没有显卡信息」处理，不影响媒体处理主流程。
/// </summary>
public sealed class GpuProbe : IGpuProbe
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(5);

    private GpuInfo? _cached;
    private bool _probed;

    public void Reset()
    {
        _cached = null;
        _probed = false;
    }

    public async Task<GpuInfo?> DetectAsync(CancellationToken cancellationToken = default)
    {
        if (_probed)
        {
            return _cached;
        }

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_probed)
            {
                return _cached;
            }

            _cached = await DetectCoreAsync(cancellationToken).ConfigureAwait(false);
            _probed = true;
            return _cached;
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task<GpuInfo?> DetectCoreAsync(CancellationToken cancellationToken)
    {
        // 1) NVIDIA：型号与驱动版本都能精确拿到，且 nvidia-smi 通常几毫秒就返回。
        var nvidia = await RunAsync("nvidia-smi",
            ["--query-gpu=name,driver_version", "--format=csv,noheader"], cancellationToken)
            .ConfigureAwait(false);

        foreach (var line in SplitLines(nvidia))
        {
            var parts = line.Split(',', 2, StringSplitOptions.TrimEntries);
            if (parts.Length > 0 && parts[0].Length > 0)
            {
                return new GpuInfo(parts[0], parts.Length > 1 ? parts[1] : null, "nvidia-smi");
            }
        }

        // 2) AMD ROCm。
        var rocm = await RunAsync("rocm-smi", ["--showproductname"], cancellationToken).ConfigureAwait(false);
        var rocmName = ParseRocmName(rocm);
        if (rocmName is not null)
        {
            return new GpuInfo(rocmName, null, "rocm-smi");
        }

        // 3) macOS：Apple Silicon 与 Intel Mac 都没有 nvidia-smi / rocm-smi，走系统自带的 system_profiler。
        if (OperatingSystem.IsMacOS())
        {
            var profiler = await RunAsync("system_profiler", ["SPDisplaysDataType"], cancellationToken)
                .ConfigureAwait(false);
            var model = ParseSystemProfiler(profiler);
            if (model is not null)
            {
                return new GpuInfo(model, null, "system_profiler");
            }
        }

        // 4) Windows 通用兜底：CIM 里的显卡控制器名称 + 驱动版本（AMD / Intel / 老驱动）。
        if (OperatingSystem.IsWindows())
        {
            var cim = await RunAsync("powershell",
                [
                    "-NoProfile", "-NonInteractive", "-Command",
                    "Get-CimInstance Win32_VideoController | ForEach-Object { \"$($_.Name)|$($_.DriverVersion)\" }"
                ], cancellationToken).ConfigureAwait(false);

            var adapter = PickAdapter(cim);
            if (adapter is not null)
            {
                return new GpuInfo(adapter.Value.Name, adapter.Value.DriverVersion, "wmi");
            }
        }

        return null;
    }

    /// <summary>
    /// 解析 macOS <c>system_profiler SPDisplaysDataType</c> 的输出。Apple Silicon 与 Intel Mac 都写作
    /// <c>Chipset Model: Apple M2 Pro</c>；解析不到就返回 <c>null</c>，状态栏显示不了型号而已。
    /// </summary>
    public static string? ParseSystemProfiler(string? output)
    {
        foreach (var line in SplitLines(output))
        {
            var colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon <= 0)
            {
                continue;
            }

            var key = line[..colon].Trim();
            if (!key.Equals("Chipset Model", StringComparison.OrdinalIgnoreCase) &&
                !key.Equals("Chip", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var name = line[(colon + 1)..].Trim();
            if (name.Length > 2 && name.Any(char.IsLetter))
            {
                return name;
            }
        }

        return null;
    }

    /// <summary>rocm-smi 输出形如 <c>GPU[0] : Card series: Radeon RX 7900 XTX</c>。</summary>
    private static string? ParseRocmName(string? output)
    {
        foreach (var line in SplitLines(output))
        {
            var colon = line.LastIndexOf(':');
            if (colon < 0 || colon == line.Length - 1)
            {
                continue;
            }

            var name = line[(colon + 1)..].Trim();
            if (name.Length > 2 && name.Any(char.IsLetter))
            {
                return name;
            }
        }

        return null;
    }

    /// <summary>
    /// 从 CIM 的 <c>名称|驱动版本</c> 列表里挑一条：优先独显（NVIDIA / AMD / Arc），
    /// 跳过远程桌面、虚拟显卡与基本显示适配器。
    /// </summary>
    private static (string Name, string? DriverVersion)? PickAdapter(string? output)
    {
        var adapters = SplitLines(output)
            .Select(line =>
            {
                var parts = line.Split('|', 2, StringSplitOptions.TrimEntries);
                return (Name: parts[0], DriverVersion: parts.Length > 1 && parts[1].Length > 0 ? parts[1] : null);
            })
            .Where(adapter => adapter.Name.Length > 2)
            .Where(adapter => !IsVirtualAdapter(adapter.Name))
            .ToList();

        if (adapters.Count == 0)
        {
            return null;
        }

        foreach (var adapter in adapters)
        {
            if (IsDiscreteAdapter(adapter.Name))
            {
                return adapter;
            }
        }

        return adapters[0];
    }

    private static bool IsVirtualAdapter(string name) =>
        name.Contains("Basic Display", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Basic Render", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Remote", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Virtual", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Parsec", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Sunshine", StringComparison.OrdinalIgnoreCase);

    private static bool IsDiscreteAdapter(string name) =>
        name.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase)
        || name.Contains("GeForce", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Radeon", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Arc", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> SplitLines(string? output) =>
        string.IsNullOrWhiteSpace(output)
            ? []
            : output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    private static async Task<string?> RunAsync(
        string fileName, string[] arguments, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);

        try
        {
            var startInfo = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };

            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            var stdout = await process.StandardOutput.ReadToEndAsync(timeout.Token).ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return process.ExitCode == 0 ? stdout : null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // 探测超时：当作没有这块显卡。
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }
}
