using Avalonia.Media;
using Subline.Core;

namespace Subline.ViewModels;

/// <summary>字幕配色方案的下拉项：携带方案数据与用于色块预览的画刷。</summary>
public sealed class SubtitleSchemeOptionViewModel
{
    public SubtitleSchemeOptionViewModel(SubtitleColorScheme scheme, string display)
    {
        Scheme = scheme;
        Display = display;
        PrimaryBrush = new SolidColorBrush(Color.Parse(scheme.PrimaryColor));
        OutlineBrush = new SolidColorBrush(Color.Parse(scheme.OutlineColor));
    }

    public SubtitleColorScheme Scheme { get; }

    public string Id => Scheme.Id;

    /// <summary>本地化文案快照，切语言时随下拉一起重建。</summary>
    public string Display { get; }

    public IBrush PrimaryBrush { get; }

    public IBrush OutlineBrush { get; }

    public bool HasShadow => Scheme.Shadow > 0;
}
