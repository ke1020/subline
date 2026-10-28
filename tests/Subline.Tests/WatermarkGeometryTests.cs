using Subline.Core;
using Subline.Media;
using Xunit;

namespace Subline.Tests;

/// <summary>
/// 水印几何换算：预览与 ffmpeg 参数必须得出同一组像素值，否则「预览很大、成片很小」。
/// 这里是两者的共用出处，改动就等于同时改了两边，所以先把数值钉住。
/// </summary>
public sealed class WatermarkGeometryTests
{
    [Theory]
    [InlineData(1080, 3, 32)]
    [InlineData(1920, 3, 58)]
    [InlineData(2160, 3, 65)]
    [InlineData(1080, 30, 324)]
    [InlineData(1080, 0, 0)]
    public void 边距按参考边长百分比换算成像素(int referenceLength, int percent, int expected)
    {
        Assert.Equal(expected, WatermarkGeometry.MarginPixels(referenceLength, percent));
    }

    [Fact]
    public void 尺寸未知时边距退回16px而不是0()
    {
        Assert.Equal(16, WatermarkGeometry.MarginPixels(0, 3));
        Assert.Equal(16, WatermarkGeometry.MarginPixels(-1, 12));
    }

    [Fact]
    public void 边距百分比被收敛到30以内()
    {
        Assert.Equal(WatermarkGeometry.MarginPixels(1080, 30), WatermarkGeometry.MarginPixels(1080, 80));
        Assert.Equal(0, WatermarkGeometry.MarginPixels(1080, -5));
    }

    [Theory]
    [InlineData(1920, 15, 288)]
    [InlineData(3840, 15, 576)]
    [InlineData(1280, 50, 640)]
    public void Logo宽度按画面宽度百分比换算(int videoWidth, int percent, int expected)
    {
        Assert.Equal(expected, WatermarkGeometry.LogoWidthPixels(videoWidth, percent));
    }

    [Fact]
    public void Logo宽度有下限且百分比被收敛()
    {
        // 下限 2%：0 或负数按 2% 算，不会真的归零。
        Assert.Equal(1920 * 2 / 100, WatermarkGeometry.LogoWidthPixels(1920, 0));
        Assert.Equal(WatermarkGeometry.MinLogoWidth, WatermarkGeometry.LogoWidthPixels(320, 2));
        // 上限 80%：再大就把画面盖住了。
        Assert.Equal(1920 * 80 / 100, WatermarkGeometry.LogoWidthPixels(1920, 120));
        // 尺寸未知时给下限，而不是 0（0 宽会让 scale 直接把 Logo 弄没）。
        Assert.Equal(WatermarkGeometry.MinLogoWidth, WatermarkGeometry.LogoWidthPixels(0, 15));
    }

    [Fact]
    public void 合并水印的Logo宽度随输出分辨率等比放大()
    {
        // 同一份水印参数（15% 宽、右上角、3% 边距），1080p 与 4K 的像素值必须正好翻倍——
        // 这正是预览要跟着分辨率算的理由：预览只看百分比，成片看的是像素。
        var fullHd = BuildMergeArguments(1920, 1080);
        var ultraHd = BuildMergeArguments(3840, 2160);

        Assert.Contains("scale=288:-1", fullHd, StringComparison.Ordinal);
        Assert.Contains("scale=576:-1", ultraHd, StringComparison.Ordinal);
        Assert.Contains("W-w-58", fullHd, StringComparison.Ordinal);
        Assert.Contains("W-w-115", ultraHd, StringComparison.Ordinal);
    }

    private static string BuildMergeArguments(int width, int height)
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
            new WatermarkSettings(Enabled: true, LogoPath: "logo.png", LogoCorner: OverlayCorner.TopRight,
                LogoScalePercent: 15, LogoMarginHorizontalPercent: 3, LogoMarginVerticalPercent: 3, Text: null),
            ContainerExtension: "mp4",
            VideoEncoderKind.H264Software,
            QualityCrf: 23);

        var step = new MediaJobStep(MediaStepKind.Merge, "out.mp4",
            Merge: new MergeRenderSettings(job, width, height));

        return string.Join(' ', FFmpegArgumentBuilder.Build(step, "in.mp4", new HashSet<string> { "libx264" }));
    }
}
