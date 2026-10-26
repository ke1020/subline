using Subline.Core;
using Subline.Core.Diagnostics;

namespace Subline.Media;

public sealed record MediaJobProgress(int StepIndex, int StepCount, double StepPercent, double OverallPercent,
    bool IsFinished);

public sealed record MediaJobResult(bool Succeeded, bool Canceled, string ErrorTail, IReadOnlyList<string> Outputs);

public interface IMediaProcessor
{
    Task<MediaJobResult> ProcessAsync(MediaJobPlan plan, IProgress<MediaJobProgress>? progress = null,
        CancellationToken cancellationToken = default, IDebugTrace? trace = null);
}

public sealed class MediaProcessor : IMediaProcessor
{
    private readonly IFFmpegLocator _locator;
    private readonly IFFmpegRunner _runner;
    private readonly IMediaProbe _probe;
    private readonly IFFmpegEncoderCatalog _encoders;

    public MediaProcessor(IFFmpegLocator locator, IFFmpegRunner runner, IMediaProbe probe,
        IFFmpegEncoderCatalog encoders)
    {
        _locator = locator;
        _runner = runner;
        _probe = probe;
        _encoders = encoders;
    }

    public async Task<MediaJobResult> ProcessAsync(MediaJobPlan plan, IProgress<MediaJobProgress>? progress = null,
        CancellationToken cancellationToken = default, IDebugTrace? trace = null)
    {
        if (plan.Steps.Count == 0)
        {
            return new MediaJobResult(true, false, string.Empty, Array.Empty<string>());
        }

        if (cancellationToken.IsCancellationRequested)
        {
            return new MediaJobResult(false, true, string.Empty, Array.Empty<string>());
        }

        trace?.Section("媒体处理");
        trace?.Write($"源文件：{plan.SourcePath}");
        trace?.Write($"输出目录：{plan.OutputDirectory}");
        trace?.Write($"步骤数：{plan.Steps.Count}");

        var toolchain = await _locator.ResolveAsync(cancellationToken).ConfigureAwait(false);
        if (toolchain is null)
        {
            trace?.Write("未找到 ffmpeg 可执行文件");
            return new MediaJobResult(false, false, "未找到 ffmpeg 可执行文件", Array.Empty<string>());
        }

        trace?.Write($"ffmpeg：{toolchain.FfmpegPath}");

        var sourceDuration = await TryProbeDurationAsync(plan.SourcePath, cancellationToken).ConfigureAwait(false);
        trace?.Write($"探测时长：{sourceDuration?.ToString() ?? "(未知)"}");
        var weights = plan.Steps
            .Select(step => (step.TargetDuration ?? sourceDuration ?? TimeSpan.FromSeconds(1)).TotalSeconds)
            .ToArray();
        var totalWeight = weights.Sum();
        if (totalWeight <= 0)
        {
            totalWeight = plan.Steps.Count;
        }

        IReadOnlySet<string>? encoders = null;
        if (plan.Steps.Any(s => s.Video is { NeedsEncoderCatalog: true }))
        {
            encoders = await _encoders.GetAsync(cancellationToken).ConfigureAwait(false);
        }

        try
        {
            Directory.CreateDirectory(plan.OutputDirectory);
        }
        catch (Exception exception)
        {
            trace?.Write($"创建输出目录失败：{exception.Message}");
            return new MediaJobResult(false, false, exception.Message, Array.Empty<string>());
        }

        var outputs = new List<string>();
        var completedWeight = 0d;

        for (var index = 0; index < plan.Steps.Count; index++)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return new MediaJobResult(false, true, string.Empty, outputs);
            }

            var step = plan.Steps[index];
            var stepIndex = index;
            var weight = weights[index];
            var expectedMicroseconds = (long)(weight * 1_000_000);

            TraceStep(trace, index + 1, plan.Steps.Count, step);

            // 合并步骤要用源视频宽度换算 Logo 的百分比宽度。
            if (step.Merge is { NeedsVideoSize: true } mergeInfo)
            {
                var probeInfo = await _probe.ProbeAsync(plan.SourcePath, cancellationToken).ConfigureAwait(false);
                if (probeInfo is { Width: > 0, Height: > 0 })
                {
                    step = step with
                    {
                        Merge = mergeInfo with
                        {
                            VideoWidth = probeInfo.Width.Value,
                            VideoHeight = probeInfo.Height.Value
                        }
                    };
                    trace?.Write($"合并基准尺寸：{probeInfo.Width}×{probeInfo.Height}");
                }
            }

            IReadOnlyList<string> arguments;
            try
            {
                arguments = FFmpegArgumentBuilder.Build(step, plan.SourcePath, encoders);
            }
            catch (ArgumentException exception)
            {
                trace?.Write($"构建 ffmpeg 参数失败：{exception.Message}");
                return new MediaJobResult(false, false, exception.Message, outputs);
            }

            var relay = progress is null
                ? null
                : new StepProgress(stepIndex, plan.Steps.Count, weight, totalWeight, completedWeight,
                    expectedMicroseconds, progress);

            var result = await _runner
                .RunAsync(new FFmpegRequest(toolchain.FfmpegPath, arguments, Trace: trace), relay, cancellationToken)
                .ConfigureAwait(false);

            if (!result.Succeeded && !result.Canceled && step.Video is { IsHardware: true } hardware)
            {
                TryDelete(step.OutputPath);

                var fallback = step with { Video = hardware with { Encoder = HardwareFallback(hardware.Encoder) } };
                trace?.Write($"硬件编码 {hardware.Encoder} 失败，改用 {fallback.Video?.Encoder} 重试");

                IReadOnlyList<string> retryArguments;
                try
                {
                    retryArguments = FFmpegArgumentBuilder.Build(fallback, plan.SourcePath, encoders);
                }
                catch (ArgumentException exception)
                {
                    trace?.Write($"构建回退参数失败：{exception.Message}");
                    return new MediaJobResult(false, false, exception.Message, outputs);
                }

                result = await _runner
                    .RunAsync(new FFmpegRequest(toolchain.FfmpegPath, retryArguments, Trace: trace), relay,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            if (result.Canceled)
            {
                trace?.Write("任务已取消，删除未完成的产物");
                TryDelete(step.OutputPath);
                return new MediaJobResult(false, true, string.Empty, outputs);
            }

            if (!result.Succeeded)
            {
                trace?.Write($"步骤失败，退出码 {result.ExitCode}");
                TryDelete(step.OutputPath);
                return new MediaJobResult(false, false, result.ErrorTail, outputs);
            }

            trace?.Write($"步骤完成，产物：{step.OutputPath}");
            outputs.Add(step.OutputPath);
            completedWeight += weight;
            progress?.Report(new MediaJobProgress(stepIndex, plan.Steps.Count, 100,
                Math.Clamp(completedWeight * 100 / totalWeight, 0, 100), index == plan.Steps.Count - 1));
        }

        return new MediaJobResult(true, false, string.Empty, outputs);
    }

    /// <summary>调试模式：把当前步骤的完整参数写进日志，便于对照 ffmpeg 命令行复现。</summary>
    private static void TraceStep(IDebugTrace? trace, int number, int count, MediaJobStep step)
    {
        if (trace is null)
        {
            return;
        }

        trace.Section($"媒体步骤 {number}/{count}：{step.Kind}");
        trace.Write($"输出：{step.OutputPath}");

        if (step.Start is not null || step.End is not null)
        {
            trace.Write($"取片段：{step.Start?.ToString() ?? "起点"} → {step.End?.ToString() ?? "结尾"}");
        }

        if (step.Video is { } video)
        {
            trace.Write($"视频参数：{video}");
        }

        if (step.Audio is { } audio)
        {
            trace.Write($"音频参数：{audio}");
        }
    }

    private static VideoEncoderKind HardwareFallback(VideoEncoderKind encoder) => encoder switch
    {
        VideoEncoderKind.HevcNvenc => VideoEncoderKind.HevcSoftware,
        _ => VideoEncoderKind.H264Software
    };

    private async Task<TimeSpan?> TryProbeDurationAsync(string path, CancellationToken cancellationToken)
    {
        try
        {
            var info = await _probe.ProbeAsync(path, cancellationToken).ConfigureAwait(false);
            return info?.Duration;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class StepProgress : IProgress<FFmpegProgress>
    {
        private readonly int _stepIndex;
        private readonly int _stepCount;
        private readonly double _weight;
        private readonly double _totalWeight;
        private readonly double _completedWeight;
        private readonly long _expectedMicroseconds;
        private readonly IProgress<MediaJobProgress> _sink;

        public StepProgress(int stepIndex, int stepCount, double weight, double totalWeight,
            double completedWeight, long expectedMicroseconds, IProgress<MediaJobProgress> sink)
        {
            _stepIndex = stepIndex;
            _stepCount = stepCount;
            _weight = weight;
            _totalWeight = totalWeight;
            _completedWeight = completedWeight;
            _expectedMicroseconds = expectedMicroseconds;
            _sink = sink;
        }

        public void Report(FFmpegProgress value)
        {
            var stepPercent = value.PercentOf(_expectedMicroseconds);
            var overall = (_completedWeight + _weight * stepPercent / 100) * 100 / _totalWeight;
            _sink.Report(new MediaJobProgress(_stepIndex, _stepCount, stepPercent,
                Math.Clamp(overall, 0, 100), value.IsFinished));
        }
    }
}