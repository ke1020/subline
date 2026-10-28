namespace Subline.Core;

/// <summary>
/// 水印的像素换算：ffmpeg 参数与界面预览必须用同一套算法，否则「预览看着很大、成片很小」。
/// 这里的数值都是<b>输出画面上的真实像素</b>，预览侧负责再按缩放比例展示（Avalonia 的 Viewbox 等比缩放）。
/// </summary>
public static class WatermarkGeometry
{
    /// <summary>画面宽度未知时的参考值（1080p 的宽），预览与输出都用它兜底。</summary>
    public const int FallbackWidth = 1920;

    /// <summary>画面高度未知时的参考值：既要能算出边距，又不能让边距被静默压成 0。</summary>
    public const int FallbackHeight = 1080;

    /// <summary>Logo 的最小宽度：百分比再小也要留一点，避免 scale 出现 0 宽。</summary>
    public const int MinLogoWidth = 16;

    /// <summary>文字字号（<c>TextSize</c>）的基准画面高度：按 1080p 像素书写，换分辨率时等比缩放。</summary>
    public const int TextReferenceHeight = 1080;

    /// <summary>文字的最小字号：再小就只剩几个像素，等于没画。</summary>
    public const int MinTextSize = 6;

    /// <summary>
    /// 文字在输出画面上的字号像素 = <c>TextSize × 画面高 / 1080</c>。
    /// 与 Logo 宽度、边距的百分比换算配套：三项都随分辨率走，换 4K 后比例才不会散架。
    /// </summary>
    public static int TextPixels(int videoHeight, int textSize)
    {
        var height = videoHeight > 0 ? videoHeight : FallbackHeight;
        var size = Math.Clamp(textSize, 8, 160);
        return Math.Max(MinTextSize, (int)Math.Round(size * height / (double)TextReferenceHeight));
    }

    /// <summary>
    /// 百分比边距换算成像素：文字按画面高度、Logo 按画面宽度取值。
    /// <paramref name="referenceLength"/> 未知（≤0）时退回 16px——正是「边距滑块看起来无效」的那个坑。
    /// </summary>
    public static int MarginPixels(int referenceLength, int percent)
        => referenceLength > 0
            ? Math.Max(0, (int)Math.Round(referenceLength * Math.Clamp(percent, 0, 30) / 100d))
            : 16;

    /// <summary>水平边距：按画面宽度的百分比换算（左右两侧离边的距离）。</summary>
    public static int HorizontalMarginPixels(int videoWidth, int percent)
        => MarginPixels(videoWidth, percent);

    /// <summary>垂直边距：按画面高度的百分比换算（上下两侧离边的距离）。</summary>
    public static int VerticalMarginPixels(int videoHeight, int percent)
        => MarginPixels(videoHeight, percent);

    /// <summary>Logo 宽度：按画面宽度百分比换算，最小 <see cref="MinLogoWidth"/> px。</summary>
    public static int LogoWidthPixels(int videoWidth, int logoScalePercent)
    {
        var percent = Math.Clamp(logoScalePercent, 2, 80);
        if (videoWidth <= 0)
        {
            return MinLogoWidth;
        }

        return Math.Max(MinLogoWidth, videoWidth * percent / 100);
    }
}
