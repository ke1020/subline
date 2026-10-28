using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace Subline.Controls;

/// <summary>
/// 无边框窗口的「拖动边缘改尺寸」：窗口自己去掉了系统边框，没有可拖的边界，
/// 这里在内容四周贴 6px（四角 12px）透明命中区，按下即调用 <see cref="Window.BeginResizeDrag"/>，
/// 交给系统处理最小的移动阈值与吸附，不自己算尺寸。
/// </summary>
public partial class WindowResizeGrips : UserControl
{
    private Window? _window;

    public WindowResizeGrips()
    {
        InitializeComponent();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _window = TopLevel.GetTopLevel(this) as Window;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _window = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_window is null || sender is not Control grip)
        {
            return;
        }

        // 最大化 / 全屏状态没有可拖的方向，交给系统只会抖一下，直接忽略。
        if (_window.WindowState != WindowState.Normal && _window.WindowState != WindowState.Minimized)
        {
            return;
        }

        if (!_window.CanResize || !e.GetCurrentPoint(_window).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _window.BeginResizeDrag(grip.Tag switch
        {
            "North" => WindowEdge.North,
            "South" => WindowEdge.South,
            "West" => WindowEdge.West,
            "East" => WindowEdge.East,
            "NorthWest" => WindowEdge.NorthWest,
            "NorthEast" => WindowEdge.NorthEast,
            "SouthWest" => WindowEdge.SouthWest,
            _ => WindowEdge.SouthEast
        }, e);

        e.Handled = true;
    }
}
