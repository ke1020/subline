namespace Subline.Core;

/// <summary>
/// 一套 ASS 字幕配色方案：主字色、描边色、背景/阴影色与阴影偏移。
/// 颜色统一用 <c>#RRGGBB</c>；<see cref="BackAlpha"/> 是 ASS 的 AA 通道（<c>00</c> 不透明、<c>FF</c> 全透明）。
/// </summary>
public sealed record SubtitleColorScheme
{
    /// <summary>稳定标识，仅用于下拉项与设置回填，不写入 ASS。</summary>
    public required string Id { get; init; }

    /// <summary>主字色（ASS <c>PrimaryColour</c>）。</summary>
    public required string PrimaryColor { get; init; }

    /// <summary>描边色（ASS <c>OutlineColour</c>）。</summary>
    public required string OutlineColor { get; init; }

    /// <summary>阴影色（ASS <c>BackColour</c>）。</summary>
    public string BackColor { get; init; } = SubtitleStyle.DefaultBackColor;

    /// <summary>阴影色的透明度（ASS 的 AA 通道）。</summary>
    public int BackAlpha { get; init; } = SubtitleStyle.DefaultBackAlpha;

    /// <summary>阴影偏移（ASS <c>Shadow</c>），0 表示不画阴影。</summary>
    public double Shadow { get; init; } = SubtitleStyle.DefaultShadow;

    /// <summary>把配色写进样式；字体、字号、位置等保持不变。</summary>
    public SubtitleStyle ApplyTo(SubtitleStyle style) => style with
    {
        PrimaryColor = PrimaryColor,
        OutlineColor = OutlineColor,
        BackColor = BackColor,
        BackAlpha = BackAlpha,
        Shadow = Shadow
    };

    /// <summary>样式是否与该方案完全一致（颜色 + 阴影）。</summary>
    public bool Matches(SubtitleStyle style)
    {
        var normalized = style.Normalized();
        return MatchesColors(normalized)
               && string.Equals(normalized.BackColor, BackColor, StringComparison.OrdinalIgnoreCase)
               && normalized.BackAlpha == BackAlpha
               && Math.Abs(normalized.Shadow - Shadow) < 0.001;
    }

    /// <summary>只比主字色与描边色，用于没有阴影信息的旧配置。</summary>
    public bool MatchesColors(SubtitleStyle style)
    {
        var normalized = style.Normalized();
        return string.Equals(normalized.PrimaryColor, PrimaryColor, StringComparison.OrdinalIgnoreCase)
               && string.Equals(normalized.OutlineColor, OutlineColor, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// 内置字幕配色预设。取自已验证可读性的常用 ASS 配色：白字黑边、黄字黑边、白字红边等，
/// 统一 <c>BorderStyle=1</c>、阴影色 <c>&amp;H80000000</c>（半透明黑）。
/// </summary>
public static class SubtitleColorSchemes
{
    public const string DefaultId = "white-black";

    /// <summary>全部预设，顺序即下拉顺序。</summary>
    public static IReadOnlyList<SubtitleColorScheme> All { get; } =
    [
        new SubtitleColorScheme
        {
            Id = "white-black",
            PrimaryColor = "#FFFFFF",
            OutlineColor = "#000000",
            Shadow = 1
        },
        new SubtitleColorScheme
        {
            Id = "white-black-flat",
            PrimaryColor = "#FFFFFF",
            OutlineColor = "#000000",
            Shadow = 0
        },
        new SubtitleColorScheme
        {
            Id = "white-black-glow",
            PrimaryColor = "#FFFFFF",
            OutlineColor = "#000000",
            Shadow = 2
        },
        new SubtitleColorScheme
        {
            Id = "yellow-black",
            PrimaryColor = "#FFFF00",
            OutlineColor = "#000000",
            Shadow = 1
        },
        new SubtitleColorScheme
        {
            Id = "yellow-red",
            PrimaryColor = "#FFFF00",
            OutlineColor = "#FF0000",
            Shadow = 1
        },
        new SubtitleColorScheme
        {
            Id = "white-red",
            PrimaryColor = "#FFFFFF",
            OutlineColor = "#FF0000",
            Shadow = 1
        },
        new SubtitleColorScheme
        {
            Id = "white-blue",
            PrimaryColor = "#FFFFFF",
            OutlineColor = "#0000FF",
            Shadow = 1
        },
        new SubtitleColorScheme
        {
            Id = "black-white",
            PrimaryColor = "#000000",
            OutlineColor = "#FFFFFF",
            Shadow = 1
        },
        new SubtitleColorScheme
        {
            Id = "green-black",
            PrimaryColor = "#00FF00",
            OutlineColor = "#000000",
            Shadow = 1
        },
        new SubtitleColorScheme
        {
            Id = "cyan-black",
            PrimaryColor = "#00FFFF",
            OutlineColor = "#000000",
            Shadow = 1
        }
    ];

    /// <summary>默认方案：白字黑边（最常用）。</summary>
    public static SubtitleColorScheme Default { get; } =
        All.FirstOrDefault(scheme => scheme.Id == DefaultId) ?? All[0];

    public static SubtitleColorScheme? Find(string? id) =>
        string.IsNullOrWhiteSpace(id)
            ? null
            : All.FirstOrDefault(scheme => string.Equals(scheme.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// 由样式回查方案：先按颜色 + 阴影精确匹配，再退化为只比颜色（旧配置没有阴影字段），都不中则回默认。
    /// </summary>
    public static SubtitleColorScheme Resolve(SubtitleStyle? style)
    {
        if (style is null)
        {
            return Default;
        }

        return All.FirstOrDefault(scheme => scheme.Matches(style))
               ?? All.FirstOrDefault(scheme => scheme.MatchesColors(style))
               ?? Default;
    }
}
