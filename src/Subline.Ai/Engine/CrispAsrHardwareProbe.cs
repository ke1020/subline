using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Intrinsics.X86;

namespace Subline.Ai.Engine;

/// <summary>影响变体选择的硬件能力快照。</summary>
public sealed record CrispAsrHardware(bool HasNvidia, bool HasRocm, bool HasVulkan, bool HasAvx2, bool HasAvx512);

/// <summary>
/// 通过外部工具探测 GPU 能力，用于给同一 RID 下的多个构建排序。
/// 探测失败一律视为「不可用」，最终会回退到 cpu。
/// </summary>
public static class CrispAsrHardwareProbe
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(4);
    private static CrispAsrHardware? _cached;

    public static async Task<CrispAsrHardware> DetectAsync(CancellationToken cancellationToken)
    {
        if (_cached is not null)
        {
            return _cached;
        }

        await Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_cached is not null)
            {
                return _cached;
            }

            // 三项探测互不依赖，并发执行；缺失的工具会快速失败，不会拖慢首选项打开。
            var nvidiaTask = RunAsync("nvidia-smi", ["-L"], cancellationToken);
            var rocmTask = RunAsync("rocm-smi", ["--showproductname"], cancellationToken);
            var vulkanTask = RunAsync("vulkaninfo", ["--summary"], cancellationToken);
            await Task.WhenAll(nvidiaTask, rocmTask, vulkanTask).ConfigureAwait(false);

            var hasNvidia = nvidiaTask.Result;
            var hasVulkan = vulkanTask.Result;
            var hasRocm = rocmTask.Result || await RunAsync("rocminfo", [], cancellationToken).ConfigureAwait(false);

            _cached = new CrispAsrHardware(hasNvidia, hasRocm, hasVulkan, Avx2.IsSupported, Avx512F.IsSupported);
            return _cached;
        }
        finally
        {
            Gate.Release();
        }
    }

    /// <summary>按硬件能力给候选构建排序；同分时保持清单顺序。</summary>
    public static IReadOnlyList<CrispAsrAsset> Rank(IEnumerable<CrispAsrAsset> assets, CrispAsrHardware hardware)
        => assets
            .Select((asset, index) => (asset, index, score: Score(asset.Variant, hardware)))
            .OrderBy(item => item.score)
            .ThenBy(item => item.index)
            .Select(item => item.asset)
            .ToList();

    private static int Score(string variant, CrispAsrHardware hardware)
    {
        var name = variant.ToLowerInvariant();

        if (name.StartsWith("cuda", StringComparison.Ordinal))
        {
            return hardware.HasNvidia ? 0 : 5;
        }

        return name switch
        {
            "hip" or "rocm" => hardware.HasRocm ? 0 : 5,
            "vulkan" => hardware.HasVulkan ? 1 : 4,
            "avx512" => hardware.HasAvx512 ? 1 : 6,
            "metal" or "arm64" or "x86_64" => OperatingSystem.IsMacOS() ? 0 : 6,
            "cpu" => hardware.HasNvidia || hardware.HasRocm || hardware.HasVulkan ? 2 : 1,
            "cpu-legacy" => hardware.HasAvx2 ? 6 : 1,
            _ => 3,
        };
    }

    private static async Task<bool> RunAsync(string fileName, string[] arguments, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo(fileName)
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                },
            };

            foreach (var argument in arguments)
            {
                process.StartInfo.ArgumentList.Add(argument);
            }

            if (!process.Start())
            {
                return false;
            }

            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            _ = await stdout.ConfigureAwait(false);
            _ = await stderr.ConfigureAwait(false);
            return process.ExitCode == 0;
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException
                                       or Win32Exception or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
