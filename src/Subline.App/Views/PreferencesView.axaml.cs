using Avalonia.Controls;
using Subline.ViewModels;

namespace Subline.Views;

/// <summary>首选项页面（原居中弹窗）。</summary>
public partial class PreferencesView : UserControl
{
    public PreferencesView()
    {
        InitializeComponent();
    }

    /// <summary>
    /// 字幕样式预览的换算比要跟着实际宽度走：把面板宽度上报给 ViewModel，
    /// 由它按「预览宽度 / 1920」缩放字号、边距、描边与阴影。
    /// </summary>
    private void OnSubtitlePreviewSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (DataContext is MainViewModel viewModel)
        {
            viewModel.SubtitlePreviewWidth = e.NewSize.Width;
        }
    }
}
