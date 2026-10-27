using Subline.Ai.Tts;
using Subline.Core;
using Xunit;

namespace Subline.Tests;

/// <summary>
/// T11：配音「取消中断」的运行态验证。
/// 三种场景（合成中途取消、服务进程中途被杀、取消后重启再合成）都通过假宿主复现，
/// 断言重点是「异常按预期冒泡 + 临时产物清理干净 + 下一次任务不受影响」。
/// </summary>
public sealed class TtsSynthesisInterruptionTests
{
    private const string SourceSrt = """
        1
        00:00:00,000 --> 00:00:02,000
        第一句

        2
        00:00:02,000 --> 00:00:04,000
        第二句

        3
        00:00:04,000 --> 00:00:06,000
        第三句
        """;

    [Fact]
    public async Task CancelDuringSynthesis_CleansTempClipsAndProducesNoOutput()
    {
        using var workspace = new TestWorkspace();
        var (subtitle, outputDirectory) = PrepareSources(workspace);
        var host = CreateHost(workspace, blockAtCall: -1);
        var service = new TtsSynthesisService(host);

        var reachedSecondCue = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        host.Intercept = async (index, token) =>
        {
            if (index != 1)
            {
                return;
            }

            reachedSecondCue.TrySetResult();
            await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
        };

        using var cts = new CancellationTokenSource();
        var run = service.SynthesizeAsync(
            CreateRequest(workspace, subtitle, outputDirectory, TtsAlignMode.Hybrid, ffmpeg: null), null, cts.Token);

        await reachedSecondCue.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => run);

        Assert.False(Directory.Exists(Path.Combine(outputDirectory, ".tts", "sub")),
            "取消后 .tts 临时目录应被删除");
        Assert.False(File.Exists(Path.Combine(outputDirectory, "sub.dub.wav")), "取消后不应留下半成品配音");
        Assert.False(File.Exists(Path.Combine(outputDirectory, "sub.dub.srt")), "取消后不应留下回写字幕");
        Assert.NotEmpty(host.Written);
        Assert.All(host.Written, path => Assert.False(File.Exists(path), $"临时片段应被清理：{path}"));
    }

    [Fact]
    public async Task HostDiesDuringSynthesis_PropagatesErrorAndCleansTemp()
    {
        using var workspace = new TestWorkspace();
        var (subtitle, outputDirectory) = PrepareSources(workspace);
        var host = CreateHost(workspace, blockAtCall: 0);
        var service = new TtsSynthesisService(host);

        host.Intercept = (index, _) => index == 1
            ? Task.FromException(new IOException("TTS 服务进程已退出（退出码 1）"))
            : Task.CompletedTask;

        var error = await Assert.ThrowsAsync<IOException>(() => service.SynthesizeAsync(
            CreateRequest(workspace, subtitle, outputDirectory, TtsAlignMode.Hybrid, ffmpeg: null), null,
            CancellationToken.None));

        Assert.Contains("已退出", error.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(outputDirectory, ".tts", "sub")),
            "服务异常退出后 .tts 临时目录应被删除");
        Assert.False(File.Exists(Path.Combine(outputDirectory, "sub.dub.wav")), "服务异常退出后不应留下半成品配音");
    }

    [Fact]
    public async Task CancelThenRerun_ProducesOutputOnSecondAttempt()
    {
        using var workspace = new TestWorkspace();
        var (subtitle, outputDirectory) = PrepareSources(workspace);

        var blockedHost = CreateHost(workspace, blockAtCall: 0);
        var reachedSecondCue = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        blockedHost.Intercept = async (index, token) =>
        {
            if (index != 1)
            {
                return;
            }

            reachedSecondCue.TrySetResult();
            await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
        };

        using (var cts = new CancellationTokenSource())
        {
            var firstRun = new TtsSynthesisService(blockedHost).SynthesizeAsync(
                CreateRequest(workspace, subtitle, outputDirectory, TtsAlignMode.Hybrid, ffmpeg: null), null, cts.Token);
            await reachedSecondCue.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await cts.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => firstRun);
        }

        // 取消后立刻换一个健康宿主重跑：不应受上一次残留影响。
        var healthyHost = CreateHost(workspace, blockAtCall: -1);
        var result = await new TtsSynthesisService(healthyHost).SynthesizeAsync(
            CreateRequest(workspace, subtitle, outputDirectory, TtsAlignMode.Hybrid, ffmpeg: null), null,
            CancellationToken.None);

        Assert.True(File.Exists(result.AudioPath), $"第二次任务应产出配音：{result.AudioPath}");
        Assert.Equal(3, result.CueCount);
        Assert.True(result.Duration > TimeSpan.Zero);
        Assert.False(Directory.Exists(Path.Combine(outputDirectory, ".tts", "sub")), "成功完成后也应清理 .tts 目录");
        Assert.All(healthyHost.Written, path => Assert.False(File.Exists(path), $"临时片段应被清理：{path}"));
    }

    [Fact]
    public async Task HostAlreadyCrashed_FailsFastWithoutTouchingOutput()
    {
        using var workspace = new TestWorkspace();
        var (subtitle, outputDirectory) = PrepareSources(workspace);
        var crashedHost = new FakeTtsHost(CreateModel(workspace), workspace.Combine("voice.wav"), running: false);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new TtsSynthesisService(crashedHost).SynthesizeAsync(
                CreateRequest(workspace, subtitle, outputDirectory, TtsAlignMode.Hybrid, ffmpeg: null), null,
                CancellationToken.None));

        Assert.Contains("已退出", error.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(outputDirectory, "sub.dub.wav")));
        Assert.False(Directory.Exists(Path.Combine(outputDirectory, ".tts", "sub")));
    }

    [Fact]
    public async Task SubtitleAlignWithoutFfmpeg_ReportsDegradationAndReflowsTimeline()
    {
        using var workspace = new TestWorkspace();
        var (subtitle, outputDirectory) = PrepareSources(workspace);
        var service = new TtsSynthesisService(CreateHost(workspace, blockAtCall: -1));

        var result = await service.SynthesizeAsync(
            CreateRequest(workspace, subtitle, outputDirectory, TtsAlignMode.Subtitle, ffmpeg: null), null,
            CancellationToken.None);

        // T10：降级必须可被调用方感知，否则界面会以为拿到的是「字幕驱动」的时间轴。
        Assert.False(result.TempoAvailable);
        Assert.Equal(0, result.StretchedCount);
        Assert.Equal(3, result.ReflowedCount);
        Assert.NotNull(result.SubtitlePath);
        Assert.True(File.Exists(result.SubtitlePath));
    }

    private static FakeTtsHost CreateHost(TestWorkspace workspace, int blockAtCall)
    {
        var host = new FakeTtsHost(CreateModel(workspace), workspace.Combine("voice.wav"));
        if (blockAtCall >= 0)
        {
            host.Intercept = async (index, token) =>
            {
                if (index == blockAtCall)
                {
                    await Task.Delay(Timeout.Infinite, token).ConfigureAwait(false);
                }
            };
        }

        return host;
    }

    private static TtsModelInfo CreateModel(TestWorkspace workspace)
        => new("fake.tts", "Fake TTS", "indextts", workspace.Root,
            workspace.Combine("models", "fake.gguf"), null);

    private static (string Subtitle, string OutputDirectory) PrepareSources(TestWorkspace workspace)
    {
        var subtitle = workspace.WriteFile("sub.srt", SourceSrt);
        var outputDirectory = workspace.Combine("out");
        Directory.CreateDirectory(outputDirectory);
        return (subtitle, outputDirectory);
    }

    private static TtsRequest CreateRequest(TestWorkspace workspace, string subtitle, string outputDirectory,
        TtsAlignMode alignMode, string? ffmpeg)
        => new(subtitle, outputDirectory, CreateModel(workspace), workspace.Combine("voice.wav"), 1.0, alignMode, ffmpeg);
}
