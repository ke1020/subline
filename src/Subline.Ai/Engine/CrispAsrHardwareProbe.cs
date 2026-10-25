using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Intrinsics.X86;

namespace Subline.Ai.Engine;

/// <summary>
/// 影响变体选择的硬件能力快照。
/// <paramref name="VulkanDiscrete"/> 区分独显与集显：集显的 Vulkan 走共享内存，
/// 在 LLM 推理上常常比纯 CPU 还慢，不能仅凭「有 Vulkan」就优先 GPU 构建。
/// </summary>
public sealed record CrispAsrHardware(
    bool HasNvidia,
    bool HasRocm,
    bool HasVulkan,
    bool VulkanDiscrete,
    bool HasAvx2,
    bool HasAvx512);

/// <summary>
/// 通过外部工具探测 GPU 能力，用于给同一 RID 下的多个构建排序。
/// 探测失败一律视为「不可用」，最终会回退到 cpu。
/// </summary>
public static class CrispAsrHardwareProbe
{
    private static readonly SemaphoreSlim Gate = new(1, 1);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(4);
    private static volatile CrispAsrHardware? _cached;

    /// <summary>同步取已探测结果；尚未探测时返回 null（调用方应回退到清单顺序）。</summary>
    public static CrispAsrHardware? TryGetCached() => _cached;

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

            var hasNvidia = nvidiaTask.Result.Ok;
            var vulkan = vulkanTask.Result;
            var hasVulkan = vulkan.Ok;
            var vulkanDiscrete = hasVulkan
                && vulkan.Output.Contains("PHYSICAL_DEVICE_TYPE_DISCRETE_GPU", StringComparison.OrdinalIgnoreCase);
            var hasRocm = rocmTask.Result.Ok || (await RunAsync("rocminfo", [], cancellationToken).ConfigureAwait(false)).Ok;

            _cached = new CrispAsrHardware(
                hasNvidia, hasRocm, hasVulkan, vulkanDiscrete, Avx2.IsSupported, Avx512F.IsSupported);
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
            .Select((asset, index) => (asset, index, score: ScoreVariant(asset.Variant, hardware)))
            .OrderBy(item => item.score)
            .ThenBy(item => item.index)
            .Select(item => item.asset)
            .ToList();

    /// <summary>单个变体的适配分（越小越优先）；同时用于清单候选与已安装目录的排序。</summary>
    public static int ScoreVariant(string variant, CrispAsrHardware hardware)
    {
        var name = variant.ToLowerInvariant();

        if (name.StartsWith("cuda", StringComparison.Ordinal))
        {
            return hardware.HasNvidia ? 0 : 5;
        }

        return name switch
        {
            "hip" or "rocm" => hardware.HasRocm ? 0 : 5,
            // 独显 Vulkan 值得一试；集显 Vulkan 排到 CPU 之后（实测 AMD 780M 上比 CPU 慢一个数量级）
            "vulkan" => hardware.HasVulkan ? (hardware.VulkanDiscrete ? 1 : 3) : 4,
            "avx512" => hardware.HasAvx512 ? 1 : 6,
            "metal" or "arm64" or "x86_64" => OperatingSystem.IsMacOS() ? 0 : 6,
            "cpu" => hardware.HasNvidia || hardware.HasRocm || (hardware.HasVulkan && hardware.VulkanDiscrete) ? 2 : 1,
            "cpu-legacy" => hardware.HasAvx2 ? 6 : 1,
            _ => 3,
        };
    }

    private static async Task<(bool Ok, string Output)> RunAsync(
        string fileName, string[] arguments, CancellationToken cancellationToken)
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
                return (false, string.Empty);
            }

            var stdout = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var stderr = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            var output = await stdout.ConfigureAwait(false);
            _ = await stderr.ConfigureAwait(false);
            return (process.ExitCode == 0, output);
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or InvalidOperationException
                                       or Win32Exception or UnauthorizedAccessException)
        {
            return (false, string.Empty);
        }
    }
}
