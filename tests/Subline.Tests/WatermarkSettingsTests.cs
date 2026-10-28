using Subline.Core;
using Subline.Media;
using Xunit;

namespace Subline.Tests;

/// <summary>水印参数的正确性：单项开关、边距换算、底框样式，以及「尺寸没探测到就别让参数悄悄退化」。</summary>
public sealed class WatermarkSettingsTests
{
    private static MergeJob MakeJob(WatermarkSettings watermark) => new(
        "C:/clips/clip.mp4",
        AudioPath: null,
        MergeAudioMode.Keep,
        SourceVolumePercent: 100,
        AddedVolumePercent: 100,
        LoopAudio: false,
        MergeSubtitleMode.None,
        SubtitlePath: null,
        watermark,
        ContainerExtension: "mp4",
        VideoEncoderKind.H264Software,
        QualityCrf: 23);

    private static IReadOnlyList<string> BuildArgs(MergeJob job, int width, int height)
    {
        var step = new MediaJobStep(MediaStepKind.Merge, "C:/clips/out.mp4",
            Merge: new MergeRenderSettings(job, width, height));
        return FFmpegArgumentBuilder.Build(step, job.VideoPath);
    }

    private static string FilterGraph(MergeJob job, int width = 1920, int height = 1080)
    {
        var args = BuildArgs(job, width, height).ToList();
        var index = args.IndexOf("-filter_complex");
        return index >= 0 && index + 1 < args.Count ? args[index + 1] : string.Empty;
    }

    private static readonly WatermarkSettings TextOnly = new(
        Enabled: true,
        Text: "kekeke",
        TextCorner: OverlayCorner.BottomLeft,
        TextSize: 36,
        TextMarginHorizontalPercent: 3,
        TextMarginVerticalPercent: 3);

    [Fact]
    public void 关闭文本开关后即使有文案也不画文字()
    {
        var job = MakeJob(TextOnly with { TextEnabled = false });

        Assert.False(job.Watermark.HasText);
        Assert.False(job.NeedsFilters);
        Assert.DoesNotContain("drawtext", FilterGraph(job));
    }

    [Fact]
    public void 关闭图片开关后即使有路径也不叠图片()
    {
        var job = MakeJob(new WatermarkSettings(
            Enabled: true,
            LogoPath: "C:/clips/logo.png",
            LogoEnabled: false,
            Text: "kekeke"));

        Assert.False(job.Watermark.HasLogo);
        Assert.DoesNotContain("overlay=", FilterGraph(job));
        Assert.Contains("drawtext", FilterGraph(job));
    }

    [Fact]
    public void 只有文字水印时也必须探测视频尺寸()
    {
        // 文字边距按画面高度换算，尺寸缺失时边距会退化成固定 16px——滑块因此看起来没用。
        Assert.True(new MergeRenderSettings(MakeJob(TextOnly), 0, 0).NeedsVideoSize);
        Assert.False(new MergeRenderSettings(MakeJob(TextOnly), 1920, 1080).NeedsVideoSize);
    }

    [Fact]
    public void 两种水印都关掉后不需要探测尺寸也不需要重编码()
    {
        var job = MakeJob(new WatermarkSettings(Enabled: true, Text: "x", LogoPath: "C:/l.png",
            TextEnabled: false, LogoEnabled: false));

        Assert.False(new MergeRenderSettings(job, 0, 0).NeedsVideoSize);
        Assert.False(job.NeedsFilters);
    }

    [Theory]
    [InlineData(1080, 32)]
    [InlineData(2160, 65)]
    [InlineData(480, 14)]
    public void 文字水平边距按画面宽度_垂直边距按画面高度(int height, int expectedVertical)
    {
        var job = MakeJob(TextOnly with
        {
            TextMarginHorizontalPercent = 3,
            TextMarginVerticalPercent = 3
        });
        var graph = FilterGraph(job, 1920, height);

        // 水平：1920 * 3% = 58（与画面高度无关）；垂直：height * 3%。
        Assert.Contains($"x=58:y=H-th-{expectedVertical}", graph);
    }

    [Fact]
    public void 水平与垂直边距可以取不同值()
    {
        var job = MakeJob(TextOnly with
        {
            TextMarginHorizontalPercent = 10,
            TextMarginVerticalPercent = 2
        });

        // 1920 * 10% = 192；1080 * 2% = 22。
        Assert.Contains("x=192:y=H-th-22", FilterGraph(job));
    }

    [Fact]
    public void 边距为百分比零时贴边_不再被最小16像素兜住()
    {
        var job = MakeJob(TextOnly with
        {
            TextMarginHorizontalPercent = 0,
            TextMarginVerticalPercent = 0
        });

        Assert.Contains("x=0:y=H-th-0", FilterGraph(job));
    }

    [Fact]
    public void 图片水平与垂直边距分别按画面宽高换算成像素()
    {
        var job = MakeJob(new WatermarkSettings(
            Enabled: true,
            LogoPath: "C:/clips/logo.png",
            LogoCorner: OverlayCorner.TopRight,
            LogoMarginHorizontalPercent: 5,
            LogoMarginVerticalPercent: 5));

        // 水平 1920 * 5% = 96；垂直 1080 * 5% = 54。
        Assert.Contains("overlay=W-w-96:54", FilterGraph(job));
    }

    [Fact]
    public void 底框透明度与内边距写进滤镜()
    {
        var job = MakeJob(TextOnly with
        {
            TextBoxed = true,
            TextBoxOpacityPercent = 50,
            TextBoxPadding = 22
        });

        Assert.Contains("boxcolor=black@0.5:boxborderw=22", FilterGraph(job));
    }

    [Fact]
    public void 关掉底框后滤镜里不再有box参数()
    {
        var job = MakeJob(TextOnly with { TextBoxed = false });

        Assert.DoesNotContain("box=", FilterGraph(job));
    }

    [Fact]
    public void 越界的手输数值会被收敛到可用区间()
    {
        var normalized = new WatermarkSettings(
            Enabled: true,
            Text: "x",
            TextSize: 400,
            TextMarginHorizontalPercent: 90,
            TextMarginVerticalPercent: -3,
            TextBoxOpacityPercent: -5,
            TextBoxPadding: 200,
            LogoMarginHorizontalPercent: 99,
            LogoMarginVerticalPercent: -1,
            LogoScalePercent: 500,
            LogoOpacityPercent: 130).Normalized();

        Assert.Equal(160, normalized.TextSize);
        Assert.Equal(30, normalized.TextMarginHorizontalPercent);
        Assert.Equal(0, normalized.TextMarginVerticalPercent);
        Assert.Equal(0, normalized.TextBoxOpacityPercent);
        Assert.Equal(60, normalized.TextBoxPadding);
        Assert.Equal(30, normalized.LogoMarginHorizontalPercent);
        Assert.Equal(0, normalized.LogoMarginVerticalPercent);
        Assert.Equal(80, normalized.LogoScalePercent);
        Assert.Equal(100, normalized.LogoOpacityPercent);
    }
}
