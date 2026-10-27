using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Transformation;
using Avalonia.VisualTree;

namespace Subline.Controls;

/// <summary>
/// 无边框窗口的自绘标题栏：样式与主界面一致，内置拖动、双击最大化与最小化/最大化/关闭按钮。
/// 窗口只需设置 <c>WindowDecorations="None"</c> 并把内容包进名为 <c>RootFrame</c> 的圆角 Border。
/// </summary>
public partial class WindowTitleBar : UserControl
{
    /// <summary>窗口标题，显示在品牌标记右侧。</summary>
    public static readonly StyledProperty<string?> TitleProperty =
        AvaloniaProperty.Register<WindowTitleBar, string?>(nameof(Title));

    /// <summary>标题右侧的补充说明（可为空）。</summary>
    public static readonly StyledProperty<string?> CaptionProperty =
        AvaloniaProperty.Register<WindowTitleBar, string?>(nameof(Caption));

    /// <summary>标题与说明之后的自定义内容（如文件信息），随窗口宽度伸缩。</summary>
    public static readonly StyledProperty<object?> CenterProperty =
        AvaloniaProperty.Register<WindowTitleBar, object?>(nameof(Center));

    /// <summary>窗口按钮左侧的自定义操作区。</summary>
    public static readonly StyledProperty<object?> ActionsProperty =
        AvaloniaProperty.Register<WindowTitleBar, object?>(nameof(Actions));

    private static readonly StyledProperty<bool> HasCaptionProperty =
        AvaloniaProperty.Register<WindowTitleBar, bool>(nameof(HasCaption));

    private static readonly StyledProperty<bool> HasActionsProperty =
        AvaloniaProperty.Register<WindowTitleBar, bool>(nameof(HasActions));

    private const double FrameCorner = 12;

    private Window? _window;

    public WindowTitleBar()
    {
        InitializeComponent();
    }

    public string? Title
    {
        get => GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string? Caption
    {
        get => GetValue(CaptionProperty);
        set => SetValue(CaptionProperty, value);
    }

    public object? Center
    {
        get => GetValue(CenterProperty);
        set => SetValue(CenterProperty, value);
    }

    public object? Actions
    {
        get => GetValue(ActionsProperty);
        set => SetValue(ActionsProperty, value);
    }

    public bool HasCaption => GetValue(HasCaptionProperty);
    public bool HasActions => GetValue(HasActionsProperty);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == CaptionProperty)
        {
            SetCurrentValue(HasCaptionProperty, !string.IsNullOrWhiteSpace(Caption));
        }
        else if (change.Property == ActionsProperty)
        {
            SetCurrentValue(HasActionsProperty, Actions is not null);
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _window = TopLevel.GetTopLevel(this) as Window;
        if (_window is not null)
        {
            _window.PropertyChanged += OnWindowPropertyChanged;
            UpdateWindowFrame();

            // 固定尺寸的窗口（对话框）不显示最小化/最大化，避免点了没反应。
            MinimizeButton.IsVisible = _window.CanMinimize;
            MaximizeButton.IsVisible = _window.CanMaximize;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_window is not null)
        {
            _window.PropertyChanged -= OnWindowPropertyChanged;
            _window = null;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == Window.WindowStateProperty)
        {
            UpdateWindowFrame();
        }
    }

    /// <summary>最大化时去掉圆角，其余状态恢复圆角与缩放动画的终态。</summary>
    private void UpdateWindowFrame()
    {
        if (_window?.Content is not Border frame)
        {
            return;
        }

        frame.CornerRadius = _window.WindowState == WindowState.Maximized
            ? default
            : new CornerRadius(FrameCorner);
        frame.Opacity = 1;
        frame.RenderTransform = TransformOperations.Parse("scale(1)");
    }

    private void ToggleMaximize()
    {
        if (_window is null || !_window.CanMaximize)
        {
            return;
        }

        if (_window.Content is Border frame)
        {
            frame.RenderTransform = TransformOperations.Parse("scale(0.985)");
        }

        _window.WindowState = _window.WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void OnTitleBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual visual && visual.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        if (_window is null || !e.GetCurrentPoint(_window).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        _window.BeginMoveDrag(e);
    }

    private void OnMinimizeClick(object? sender, RoutedEventArgs e)
    {
        if (_window is not null)
        {
            _window.WindowState = WindowState.Minimized;
        }
    }

    private void OnMaximizeClick(object? sender, RoutedEventArgs e) => ToggleMaximize();

    private void OnCloseClick(object? sender, RoutedEventArgs e) => _window?.Close();
}
