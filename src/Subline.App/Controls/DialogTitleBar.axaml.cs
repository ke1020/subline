using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Subline.Controls;

/// <summary>
/// 对话框头部：与首选项弹窗保持一致（面板色底、半粗标题、右上角关闭按钮），
/// 不显示品牌标记与最小化/最大化，仅保留拖动与关闭。
/// </summary>
public partial class DialogTitleBar : UserControl
{
    /// <summary>对话框标题。</summary>
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<DialogTitleBar, string?>(nameof(Title));

    /// <summary>关闭按钮命令；未设置时直接关闭所在窗口。</summary>
    public static readonly StyledProperty<ICommand?> CloseCommandProperty =
        AvaloniaProperty.Register<DialogTitleBar, ICommand?>(nameof(CloseCommand));

    private Window? _window;

    public DialogTitleBar()
    {
        InitializeComponent();
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public ICommand? CloseCommand
    {
        get => GetValue(CloseCommandProperty);
        set => SetValue(CloseCommandProperty, value);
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

    private void OnHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual visual && visual.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        if (_window is null || !e.GetCurrentPoint(_window).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _window.BeginMoveDrag(e);
    }

    /// <summary>没有绑定命令时退化为直接关闭，避免关闭按钮点了没反应。</summary>
    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        if (CloseCommand is null)
        {
            _window?.Close();
        }
    }
}
