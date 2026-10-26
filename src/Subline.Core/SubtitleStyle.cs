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
    public const string DefaultFontName = "Microsoft YaHei";
    public const int DefaultFontSize = 54;
    public const string DefaultPrimaryColor = "#FFFFFF";
    public const string DefaultOutlineColor = "#000000";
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
            $"&H000000FF,{ToAssColor(style.OutlineColor, DefaultOutlineColor)},&H64000000," +
            $"{bold},0,0,0,100,100,0,0,1,{style.OutlineWidth:0.##},0,{(int)style.Alignment},60,60," +
            $"{style.MarginVertical},1");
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
