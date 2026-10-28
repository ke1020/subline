using Subline.Ai.Speech;
using Subline.Core;
using Subline.Media;
using Xunit;

namespace Subline.Tests;

/// <summary>
/// 多分辨率相关的换算：显示尺寸（旋转 / SAR）、字幕画布基准、烧录字号基准、水印字号与兜底。
/// 这些数值一旦算错，是「成片里字巨大 / 水印贴边 / 竖屏整体错位」这类只能靠肉眼发现的问题，
/// 所以在这里钉死。
/// </summary>
public sealed class ResolutionCompatibilityTests
{
    // ===== 显示尺寸：旋转与 SAR =====

    [Fact]
    public void 竖拍素材按旋转元数据交换宽高()
    {
        var (width, height) = ProbeGeometry.DisplaySize(1920, 1080, 90, "1:1");

        Assert.Equal(1080, width);
        Assert.Equal(1920, height);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(180)]
    [InlineData(360)]
    [InlineData(-360)]
    public void 非九十度整数倍的旋转不改变宽高(int rotation)
    {
        var (width, height) = ProbeGeometry.DisplaySize(1920, 1080, rotation, "1:1");

        Assert.Equal(1920, width);
        Assert.Equal(1080, height);
    }

    [Fact]
    public void 负角度旋转同样会被归一化()
    {
        var (width, height) = ProbeGeometry.DisplaySize(1920, 1080, -90, null);

        Assert.Equal(1080, width);
        Assert.Equal(1920, height);
    }

    [Fact]
    public void 变形像素按SAR修正显示宽度()
    {
        // 720×480 + SAR 4:3 → 显示 960×480
        var (width, height) = ProbeGeometry.DisplaySize(720, 480, 0, "4:3");

        Assert.Equal(960, width);
        Assert.Equal(480, height);
    }

    [Fact]
    public void 尺寸未知或比例为0时原样返回()
    {
        Assert.Equal((null, null), ProbeGeometry.DisplaySize(null, null, 90, "4:3"));
        Assert.Equal((1920, 1080), ProbeGeometry.DisplaySize(1920, 1080, 0, "0:1"));
        Assert.Null(ProbeGeometry.ParseRatio("N/A"));
    }

    // ===== 字幕画布与烧录基准 =====

    [Theory]
    [InlineData(1920, 1080, 1920)]
    [InlineData(1080, 1920, 608)]   // 竖屏：1080 / 1920 * 1080
    [InlineData(2560, 1080, 2560)]  // 超宽
    [InlineData(0, 0, 1920)]        // 未知 → 16:9
    public void ASS画布高度固定1080_宽度跟随画幅(int frameWidth, int frameHeight, int expectedWidth)
    {
        var (x, y) = SubtitleWriter.AssCanvas(frameWidth, frameHeight);

        Assert.Equal(expectedWidth, x);
        Assert.Equal(1080, y);
    }

    [Fact]
    public void ASS输出使用传进来的画幅()
    {
        var cues = new[] { new SubtitleCue(TimeSpan.Zero, TimeSpan.FromSeconds(2), "你好") };

        var ass = SubtitleWriter.ToAss(cues, frameWidth: 1080, frameHeight: 1920);

        Assert.Contains("PlayResX: 608", ass, StringComparison.Ordinal);
        Assert.Contains("PlayResY: 1080", ass, StringComparison.Ordinal);
    }

    [Fact]
    public void 烧录SRT按libass的288基准折算字号与边距()
    {
        var style = new SubtitleStyle { FontSize = 54, MarginVertical = 48, OutlineWidth = 2.5, Shadow = 1 };

        // 288 / 1080 = 0.2667
        var scaled = style.ToForceStyle(288d / SubtitleStyle.ReferenceHeight);

        Assert.Contains("FontSize=14", scaled, StringComparison.Ordinal);
        Assert.Contains("MarginV=13", scaled, StringComparison.Ordinal);
        Assert.Contains("Outline=0.67", scaled, StringComparison.Ordinal);

        // 原值下发时保持 1080p 基准不变。
        Assert.Contains("FontSize=54", style.ToForceStyle(), StringComparison.Ordinal);
    }

    [Fact]
    public void 烧录SRT的样式经过折算_而ASS源保持原值()
    {
        var style = new SubtitleStyle { FontSize = 54 };
        var srtArgs = BuildTranscodeWithBurn("captions.srt", style);
        var assArgs = BuildTranscodeWithBurn("captions.ass", style);

        Assert.Contains("FontSize=14", srtArgs, StringComparison.Ordinal);
        Assert.Contains("FontSize=54", assArgs, StringComparison.Ordinal);
    }

    // ===== 水印字号与兜底 =====

    [Theory]
    [InlineData(1080, 28)]
    [InlineData(2160, 56)]
    [InlineData(720, 19)]
    [InlineData(0, 28)]  // 尺寸未知按 1080p 兜底
    public void 水印字号按画面高度等比缩放(int videoHeight, int expected)
    {
        Assert.Equal(expected, WatermarkGeometry.TextPixels(videoHeight, 28));
    }

    [Fact]
    public void 水印字号下限避免缩成看不见()
    {
        Assert.Equal(WatermarkGeometry.MinTextSize, WatermarkGeometry.TextPixels(120, 8));
    }

    [Fact]
    public void 合并水印字号随输出分辨率变化()
    {
        // 没有可用字体的环境（精简容器）跳过：文字水印会按设计直接失败，这里只验证换算。
        if (FFmpegArgumentBuilder.ResolveFontFile() is null)
        {
            return;
        }

        var fullHd = BuildMergeArguments(1920, 1080);
        var ultraHd = BuildMergeArguments(3840, 2160);

        Assert.Contains("fontsize=28", fullHd, StringComparison.Ordinal);
        Assert.Contains("fontsize=56", ultraHd, StringComparison.Ordinal);
    }

    [Fact]
    public void 尺寸缺失时输出与预览使用同一套兜底()
    {
        // 预览按 1920×1080 画布排布；输出侧尺寸缺失时也必须用同一组像素值，
        // 否则会出现「预览 15% 宽、成片 16px 边距」这种对不上的情况。
        var unknown = BuildMergeArguments(0, 0);
        var fullHd = BuildMergeArguments(1920, 1080);

        Assert.Contains("scale=288:-1", unknown, StringComparison.Ordinal);
        Assert.Contains("scale=288:-1", fullHd, StringComparison.Ordinal);
        Assert.Contains("W-w-58", unknown, StringComparison.Ordinal);

        if (FFmpegArgumentBuilder.ResolveFontFile() is not null)
        {
            Assert.Contains("fontsize=28", unknown, StringComparison.Ordinal);
        }
    }

    // ===== 合并重编码的色彩标签 =====

    [Fact]
    public void 合并重编码写回源色彩标签()
    {
        // 10bit 只在软件 HEVC/AV1/VP9 上强制保位深，所以用 libx265 验证。
        var arguments = BuildMergeArguments(3840, 2160,
            colorPrimaries: "bt2020", colorTransfer: "smpte2084", colorMatrix: "bt2020nc", bitDepth: 10,
            encoder: VideoEncoderKind.HevcSoftware);

        Assert.Contains("bt2020", arguments, StringComparison.Ordinal);
        Assert.Contains("smpte2084", arguments, StringComparison.Ordinal);
        Assert.Contains("bt2020nc", arguments, StringComparison.Ordinal);
        Assert.Contains("yuv420p10le", arguments, StringComparison.Ordinal);
    }

    private static string BuildTranscodeWithBurn(string subtitleFile, SubtitleStyle style)
    {
        var step = new MediaJobStep(MediaStepKind.VideoTranscode, "out.mp4",
            Video: new VideoTranscodeSettings("mp4", VideoEncoderKind.H264Software, 23, null, null,
                Subtitles: SubtitleTrackMode.Burn, SubtitlePath: subtitleFile, SubtitleBurnStyle: style));

        return string.Join(' ', FFmpegArgumentBuilder.Build(step, "in.mp4", new HashSet<string> { "libx264" }));
    }

    private static string BuildMergeArguments(int width, int height, string? colorPrimaries = null,
        string? colorTransfer = null, string? colorMatrix = null, int? bitDepth = null,
        VideoEncoderKind encoder = VideoEncoderKind.H264Software)
    {
        var job = new MergeJob(
            "in.mp4",
            AudioPath: null,
            MergeAudioMode.Keep,
            SourceVolumePercent: 100,
            AddedVolumePercent: 100,
            LoopAudio: false,
            MergeSubtitleMode.None,
            SubtitlePath: null,
            new WatermarkSettings(Enabled: true, Text: "水印", LogoPath: "logo.png",
                LogoScalePercent: 15, LogoMarginHorizontalPercent: 3, LogoMarginVerticalPercent: 3),
            ContainerExtension: "mkv",
            encoder,
            QualityCrf: 23);

        var step = new MediaJobStep(MediaStepKind.Merge, "out.mkv",
            Merge: new MergeRenderSettings(job, width, height, colorPrimaries, colorTransfer, colorMatrix, bitDepth));

        var ffmpegName = encoder == VideoEncoderKind.HevcSoftware ? "libx265" : "libx264";
        return string.Join(' ', FFmpegArgumentBuilder.Build(step, "in.mp4", new HashSet<string> { ffmpegName }));
    }
}
