using Subline.Core;
using Subline.Media;
using Xunit;

namespace Subline.Tests;

/// <summary>
/// 硬件编码不做自动回退：本机（或 ffmpeg）不支持所选硬件编码时，任务直接失败并带上结构化原因，
/// 由界面提示用户改选，而不是偷偷换成 <c>libx264</c> 让用户以为硬件编码生效了。
/// 合并步骤的编码器挂在 <see cref="MergeJob"/> 上而不是步骤的 Video 上，校验必须单独覆盖这条路径。
/// </summary>
public sealed class VideoEncoderAvailabilityTests
{
    [Fact]
    public async Task 合并步骤的硬件编码本机不支持时直接失败且不执行ffmpeg()
    {
        using var workspace = new TestWorkspace();
        var runner = new ScriptedRunner();
        var processor = Processor(runner, new StubVideoEncoderProbe(), new StubEncoderCatalog("h264_nvenc"));

        var result = await processor.ProcessAsync(MergePlan(workspace, VideoEncoderKind.HevcNvenc));

        Assert.False(result.Succeeded);
        Assert.Empty(runner.Requests);
        Assert.NotNull(result.Failure);
        Assert.Equal(MediaJobFailureKind.HardwareEncoderUnavailable, result.Failure!.Kind);
        Assert.Equal(VideoEncoderKind.HevcNvenc, result.Failure.Encoder);
    }

    [Fact]
    public async Task 转码步骤的硬件编码本机不支持时不再回退到libx264()
    {
        using var workspace = new TestWorkspace();
        var runner = new ScriptedRunner();
        var processor = Processor(runner, new StubVideoEncoderProbe(), new StubEncoderCatalog("h264_nvenc", "libx264"));

        var step = new MediaJobStep(MediaStepKind.VideoTranscode, workspace.Combine("out.mp4"),
            Video: new VideoTranscodeSettings("mp4", VideoEncoderKind.H264Nvenc, 23, null, null));
        var plan = new MediaJobPlan(workspace.Combine("clip.mp4"), workspace.Combine("output"), new[] { step });

        var result = await processor.ProcessAsync(plan);

        Assert.False(result.Succeeded);
        Assert.Empty(runner.Requests);
        Assert.Equal(MediaJobFailureKind.HardwareEncoderUnavailable, result.Failure?.Kind);
    }

    [Fact]
    public async Task 本机支持所选硬件编码时只执行一次()
    {
        using var workspace = new TestWorkspace();
        var runner = new ScriptedRunner();
        var processor = Processor(runner, new StubVideoEncoderProbe(VideoEncoderKind.H264Nvenc),
            new StubEncoderCatalog("h264_nvenc"));

        var result = await processor.ProcessAsync(MergePlan(workspace, VideoEncoderKind.H264Nvenc));

        Assert.True(result.Succeeded);
        var arguments = Assert.Single(runner.Requests);
        Assert.Contains("h264_nvenc", arguments);
        Assert.DoesNotContain("libx264", arguments);
    }

    [Fact]
    public async Task 只换音轨的合并任务不受硬件编码可用性影响()
    {
        using var workspace = new TestWorkspace();
        var runner = new ScriptedRunner();
        var processor = Processor(runner, new StubVideoEncoderProbe(), new StubEncoderCatalog());

        var job = MergeJobOf(workspace, VideoEncoderKind.H264Nvenc) with
        {
            AudioPath = workspace.Combine("music.m4a"),
            AudioMode = MergeAudioMode.Replace,
            Watermark = WatermarkSettings.Default
        };
        var plan = new MergeJobPlanner().CreatePlan(job, workspace.Combine("output"));

        var result = await processor.ProcessAsync(plan);

        Assert.True(result.Succeeded);
        var arguments = Assert.Single(runner.Requests);
        Assert.Contains("copy", arguments);
        Assert.DoesNotContain("h264_nvenc", arguments);
    }

    [Fact]
    public void 参数区只保留本机可用的硬件编码()
    {
        var options = new[]
        {
            new ParamOption(MediaParameterValues.VideoH264Nvenc, "Opt.H264Nvenc"),
            new ParamOption(MediaParameterValues.VideoH264Qsv, "Opt.H264Qsv"),
            new ParamOption(MediaParameterValues.VideoH264Software, "Opt.H264Libx264")
        };

        var filtered = VideoEncoderChoices.Filter(options, new HashSet<VideoEncoderKind> { VideoEncoderKind.H264Qsv });

        Assert.Equal(2, filtered.Count);
        Assert.Contains(filtered, option => option.Value == MediaParameterValues.VideoH264Qsv);
        Assert.Contains(filtered, option => option.Value == MediaParameterValues.VideoH264Software);
        Assert.DoesNotContain(filtered, option => option.Value == MediaParameterValues.VideoH264Nvenc);
    }

    [Fact]
    public void 探测没跑完时保持全量选项()
    {
        var options = new[]
        {
            new ParamOption(MediaParameterValues.VideoH264Nvenc, "Opt.H264Nvenc"),
            new ParamOption(MediaParameterValues.VideoH264Software, "Opt.H264Libx264")
        };

        Assert.Same(options, VideoEncoderChoices.Filter(options, null));
    }

    [Fact]
    public void 默认落点优先取本机的H264硬件编码()
    {
        var hardware = VideoEncoders.PlatformCandidates().First(VideoEncoders.IsH264);
        Assert.Equal(hardware, VideoEncoderChoices.Preferred(new HashSet<VideoEncoderKind> { hardware }));

        // 一个硬件都没有时落回 libx264：H.264 的兼容性与编码速度最稳。
        Assert.Equal(VideoEncoderKind.H264Software,
            VideoEncoderChoices.Preferred(new HashSet<VideoEncoderKind>()));
        Assert.Equal(VideoEncoderKind.H264Software, VideoEncoderChoices.Preferred(null));
    }

    [Fact]
    public void 硬件编码器与选项值可以往返()
    {
        foreach (var encoder in Enum.GetValues<VideoEncoderKind>().Where(VideoEncoders.IsHardware))
        {
            var value = MediaParameterValues.FormatEncoder(encoder);
            Assert.Equal(encoder, MediaParameterValues.ParseEncoder(value));
            Assert.StartsWith("Opt.", VideoEncoderChoices.LabelKey(encoder), StringComparison.Ordinal);
        }
    }

    [Theory]
    [InlineData(VideoEncoderKind.H264Qsv, "h264_qsv", "-global_quality")]
    [InlineData(VideoEncoderKind.HevcQsv, "hevc_qsv", "-global_quality")]
    [InlineData(VideoEncoderKind.H264Amf, "h264_amf", "-qp_i")]
    [InlineData(VideoEncoderKind.H264Videotoolbox, "h264_videotoolbox", "-q:v")]
    [InlineData(VideoEncoderKind.H264Nvenc, "h264_nvenc", "-cq")]
    public void 各家硬件编码器下发各自的码控参数(VideoEncoderKind encoder, string name, string flag)
    {
        var step = new MediaJobStep(MediaStepKind.VideoTranscode, "out.mp4",
            Video: new VideoTranscodeSettings("mp4", encoder, 23, null, null));

        var arguments = FFmpegArgumentBuilder.Build(step, "in.mp4", new HashSet<string> { name });

        Assert.Contains(name, arguments);
        Assert.Contains(flag, arguments);
        // -crf 是 x264/x265 的参数，套到硬件编码器上会让 ffmpeg 直接报未知选项。
        Assert.DoesNotContain("-crf", arguments);
    }

    [Fact]
    public void VAAPI需要渲染节点且把hwupload放在滤镜链末尾()
    {
        var step = new MediaJobStep(MediaStepKind.VideoTranscode, "out.mp4",
            Video: new VideoTranscodeSettings("mp4", VideoEncoderKind.H264Vaapi, 23, 1280, 720));
        var available = new HashSet<string> { "h264_vaapi" };

        if (VaapiDevices.Find() is null)
        {
            // 没有 /dev/dri 渲染节点的机器（Windows / macOS）必须在构建参数时就拒绝，而不是等 ffmpeg 报错。
            Assert.Throws<VideoEncoderUnavailableException>(
                () => FFmpegArgumentBuilder.Build(step, "in.mp4", available));
            return;
        }

        var arguments = FFmpegArgumentBuilder.Build(step, "in.mp4", available);
        var deviceIndex = arguments.ToList().IndexOf("-vaapi_device");
        var firstInputIndex = arguments.ToList().IndexOf("-i");

        Assert.True(deviceIndex >= 0);
        Assert.True(deviceIndex < firstInputIndex, "-vaapi_device 是全局选项，必须出现在第一个 -i 之前");

        var filters = arguments[arguments.ToList().IndexOf("-vf") + 1];
        Assert.EndsWith("format=nv12,hwupload", filters, StringComparison.Ordinal);
        Assert.DoesNotContain("-pix_fmt", arguments);
    }

    private static MergeJob MergeJobOf(TestWorkspace workspace, VideoEncoderKind encoder) => new(
        workspace.Combine("clip.mp4"),
        AudioPath: null,
        MergeAudioMode.Keep,
        SourceVolumePercent: 100,
        AddedVolumePercent: 100,
        LoopAudio: false,
        MergeSubtitleMode.None,
        SubtitlePath: null,
        new WatermarkSettings(Enabled: true, Text: "kekeke"),
        ContainerExtension: "mp4",
        encoder,
        QualityCrf: 23);

    private static MediaJobPlan MergePlan(TestWorkspace workspace, VideoEncoderKind encoder)
        => new MergeJobPlanner().CreatePlan(MergeJobOf(workspace, encoder), workspace.Combine("output"));

    private static MediaProcessor Processor(IFFmpegRunner runner, IVideoEncoderProbe encoderProbe,
        IFFmpegEncoderCatalog catalog) =>
        new(new StubLocator(), runner, new StubProbe(), catalog, encoderProbe);

    private sealed class ScriptedRunner : IFFmpegRunner
    {
        public List<IReadOnlyList<string>> Requests { get; } = new();

        public Task<FFmpegRunResult> RunAsync(FFmpegRequest request, IProgress<FFmpegProgress>? progress = null,
            CancellationToken cancellationToken = default)
        {
            Requests.Add(request.Arguments);
            return Task.FromResult(new FFmpegRunResult(0, false, string.Empty, TimeSpan.Zero));
        }
    }

    private sealed class StubLocator : IFFmpegLocator
    {
        public Task<FFmpegToolchain?> ResolveAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<FFmpegToolchain?>(new FFmpegToolchain("ffmpeg", "ffprobe", "test"));

        public void Reset()
        {
        }
    }

    private sealed class StubProbe : IMediaProbe
    {
        public Task<MediaProbeInfo?> ProbeAsync(string path, CancellationToken cancellationToken = default) =>
            Task.FromResult<MediaProbeInfo?>(new MediaProbeInfo(TimeSpan.FromSeconds(20), 1024, 3840, 2160,
                "h264", "aac", 48000, 2, 0));
    }

    private sealed class StubVideoEncoderProbe(params VideoEncoderKind[] supported) : IVideoEncoderProbe
    {
        public IReadOnlyDictionary<VideoEncoderKind, string> Failures { get; } =
            new Dictionary<VideoEncoderKind, string>();

        public Task<IReadOnlySet<VideoEncoderKind>> GetSupportedAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlySet<VideoEncoderKind>>(new HashSet<VideoEncoderKind>(supported));

        public void Reset()
        {
        }
    }

    private sealed class StubEncoderCatalog(params string[] names) : IFFmpegEncoderCatalog
    {
        public Task<IReadOnlySet<string>> GetAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(names, StringComparer.Ordinal));

        public void Reset()
        {
        }
    }
}
