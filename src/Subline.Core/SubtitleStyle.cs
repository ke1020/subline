using System.Globalization;

namespace Subline.Core;

/// <summary>ASS 对齐方式（数值即 ASS <c>Alignment</c>：2 底部居中、5 中间居中、8 顶部居中）。</summary>
public enum SubtitleAlignment
{
    Bottom = 2,
    Middle = 5,
    Top = 8
}

/// <summary>
/// 字幕渲染样式默认值：作为 ASS 输出（以及后续烧录字幕）的「Style」行来源。
/// 画布按 Subline 约定固定为 1920×1080，字号即该画布下的像素值。
/// </summary>
public sealed record SubtitleStyle
{
    /// <summary>
    /// 默认字体名：按平台挑一个「系统自带、且含 CJK 字形」的字体。
    /// 硬编码 <c>Microsoft YaHei</c> 在 macOS / Linux 上根本不存在，libass 会静默回退，
    /// 中文可能变方框或走形，而且用户在字体下拉里也找不到同名项。
    /// </summary>
    public static string DefaultFontName => OperatingSystem.IsWindows()
        ? "Microsoft YaHei"
        : OperatingSystem.IsMacOS()
            ? "PingFang SC"
            : "Noto Sans CJK SC";
    public const int DefaultFontSize = 54;
    public const string DefaultPrimaryColor = "#FFFFFF";
    public const string DefaultOutlineColor = "#000000";
    public const string DefaultBackColor = "#000000";
    public const int DefaultBackAlpha = 0x80;
    public const double DefaultShadow = 1;
    public const double DefaultOutlineWidth = 2.5;
    public const int DefaultMarginVertical = 48;

    /// <summary>字体名；留空回落到 <see cref="DefaultFontName"/>。</summary>
    public string? FontName { get; set; } = DefaultFontName;

    /// <summary>字号（1920×1080 画布下的像素值），范围 12–200。</summary>
    public int FontSize { get; set; } = DefaultFontSize;

    public bool Bold { get; set; }

    /// <summary>文字颜色，<c>#RRGGBB</c>；非法值回落到白色。</summary>
    public string? PrimaryColor { get; set; } = DefaultPrimaryColor;

    /// <summary>描边颜色，<c>#RRGGBB</c>；非法值回落到黑色。</summary>
    public string? OutlineColor { get; set; } = DefaultOutlineColor;

    /// <summary>阴影/背景色，<c>#RRGGBB</c>；非法值回落到黑色。</summary>
    public string? BackColor { get; set; } = DefaultBackColor;

    /// <summary>阴影色透明度（ASS 的 AA 通道，<c>00</c> 不透明、<c>FF</c> 全透明），范围 0–255。</summary>
    public int BackAlpha { get; set; } = DefaultBackAlpha;

    /// <summary>阴影偏移（像素），范围 0–20；为 0 时不画阴影。</summary>
    public double Shadow { get; set; } = DefaultShadow;

    /// <summary>描边宽度（像素），范围 0–20；为 0 时不描边。</summary>
    public double OutlineWidth { get; set; } = DefaultOutlineWidth;

    /// <summary>垂直边距（像素），范围 0–540。</summary>
    public int MarginVertical { get; set; } = DefaultMarginVertical;

    public SubtitleAlignment Alignment { get; set; } = SubtitleAlignment.Bottom;

    /// <summary>把越界值收敛到合法区间，供生成字幕前调用。</summary>
    public SubtitleStyle Normalized() => new()
    {
        FontName = string.IsNullOrWhiteSpace(FontName) ? DefaultFontName : FontName.Trim(),
        FontSize = Math.Clamp(FontSize, 12, 200),
        Bold = Bold,
        PrimaryColor = NormalizeColor(PrimaryColor, DefaultPrimaryColor),
        OutlineColor = NormalizeColor(OutlineColor, DefaultOutlineColor),
        BackColor = NormalizeColor(BackColor, DefaultBackColor),
        BackAlpha = Math.Clamp(BackAlpha, 0, 255),
        Shadow = Math.Round(Math.Clamp(Shadow, 0, 20), 2),
        OutlineWidth = Math.Round(Math.Clamp(OutlineWidth, 0, 20), 2),
        MarginVertical = Math.Clamp(MarginVertical, 0, 540),
        Alignment = Enum.IsDefined(Alignment) ? Alignment : SubtitleAlignment.Bottom
    };

    /// <summary>生成 ASS <c>[V4+ Styles]</c> 里的 <c>Style:</c> 行（不含换行）。</summary>
    public string ToAssStyleLine(string name = "Default")
    {
        var style = Normalized();
        var bold = style.Bold ? -1 : 0;

        return string.Create(CultureInfo.InvariantCulture,
            $"Style: {name},{style.FontName},{style.FontSize},{ToAssColor(style.PrimaryColor, DefaultPrimaryColor)}," +
            $"&H000000FF,{ToAssColor(style.OutlineColor, DefaultOutlineColor)}," +
            $"{ToAssColor(style.BackColor, DefaultBackColor, style.BackAlpha)}," +
            $"{bold},0,0,0,100,100,0,0,1,{style.OutlineWidth:0.##},{style.Shadow:0.##},{(int)style.Alignment},60,60," +
            $"{style.MarginVertical},1");
    }

    /// <summary>
    /// 样式数值（字号、边距、描边、阴影）的基准画面高度：全部按「1080p 像素」书写。
    /// ASS 输出的 PlayResY 恒为 1080，因此数值可以直接下发；烧录到别的画布基准时再按比例折算。
    /// </summary>
    public const int ReferenceHeight = 1080;

    /// <summary>
    /// 生成 ffmpeg <c>subtitles</c> 滤镜的 <c>force_style</c> 参数值（不含外层引号）。
    /// 与 <see cref="ToAssStyleLine"/> 共用同一份样式，保证烧录与 ASS 输出外观一致。
    /// <paramref name="scale"/> 用于把「1080p 基准像素」换算到别的画布基准
    /// （ffmpeg 的 SRT/VTT 解码器把画布固定为 288，见 <c>FFmpegArgumentBuilder.BuildSubtitleFilter</c>）。
    /// </summary>
    public string ToForceStyle(double scale = 1d)
    {
        var style = Normalized();
        var factor = double.IsFinite(scale) && scale > 0 ? scale : 1d;

        var fontSize = Math.Max(1, (int)Math.Round(style.FontSize * factor));
        var marginV = Math.Max(0, (int)Math.Round(style.MarginVertical * factor));
        var outline = Math.Round(Math.Max(0, style.OutlineWidth * factor), 2);
        var shadow = Math.Round(Math.Max(0, style.Shadow * factor), 2);

        return string.Create(CultureInfo.InvariantCulture,
            $"FontName={style.FontName},FontSize={fontSize}," +
            $"PrimaryColour={ToAssColor(style.PrimaryColor, DefaultPrimaryColor)}," +
            $"OutlineColour={ToAssColor(style.OutlineColor, DefaultOutlineColor)}," +
            $"BackColour={ToAssColor(style.BackColor, DefaultBackColor, style.BackAlpha)}," +
            $"Bold={(style.Bold ? -1 : 0)},BorderStyle=1," +
            $"Outline={outline:0.##},Shadow={shadow:0.##}," +
            $"MarginV={marginV},Alignment={(int)style.Alignment}");
    }

    /// <summary>把 <c>#RRGGBB</c> 转成带透明度的 ASS 颜色 <c>&amp;HAABBGGRR</c>。</summary>
    public static string ToAssColor(string? hex, string fallback, int alpha)
    {
        var opaque = ToAssColor(hex, fallback);
        var clamped = Math.Clamp(alpha, 0, 255);
        return string.Create(CultureInfo.InvariantCulture, $"&H{clamped:X2}{opaque[4..]}");
    }

    /// <summary>把 <c>#RRGGBB</c> 转成 ASS 的 <c>&amp;HAABBGGRR</c>（不透明）。</summary>
    public static string ToAssColor(string? hex, string fallback = DefaultPrimaryColor)
    {
        var text = NormalizeColor(hex, fallback).TrimStart('#');
        var value = int.Parse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var r = (value >> 16) & 0xFF;
        var g = (value >> 8) & 0xFF;
        var b = value & 0xFF;

        return string.Create(CultureInfo.InvariantCulture, $"&H00{b:X2}{g:X2}{r:X2}");
    }

    /// <summary>校验并规范化 <c>#RRGGBB</c>，非法时返回 <paramref name="fallback"/>。</summary>
    public static string NormalizeColor(string? hex, string fallback = DefaultPrimaryColor)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return fallback;
        }

        var text = hex.Trim();
        if (text.StartsWith('#'))
        {
            text = text[1..];
        }

        return text.Length == 6
               && int.TryParse(text, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _)
            ? "#" + text.ToUpperInvariant()
            : fallback;
    }
}
