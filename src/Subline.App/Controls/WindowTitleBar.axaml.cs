using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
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
    private Thickness _frameMargin;
    private BoxShadows _frameShadow;
    private bool _frameChromeCaptured;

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
            if (_window.Content is Border frame)
            {
                _frameMargin = frame.Margin;
                _frameShadow = frame.BoxShadow;
                _frameChromeCaptured = true;
            }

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
            // 从最小化恢复不播脉冲（U32）：透明窗口在做透明度淡入时会透出桌面，看着像蒙了一层灰。
            // 外框圆角 / 投影仍要按当前状态刷新，只跳过动画。
            var fromMinimized = e.GetOldValue<WindowState>() == WindowState.Minimized;

            UpdateWindowFrame(playPulse: !fromMinimized);
        }
    }

    /// <summary>
    /// 最大化时去掉圆角，同时收掉「给投影预留的透明边距」与投影本身：
    /// 否则贴到屏幕边缘时还会留一圈 24px 的空边，看起来像没最大化成功。
    /// </summary>
    private void UpdateWindowFrame(bool playPulse = true)
    {
        if (_window?.Content is not Border frame)
        {
            return;
        }

        var maximized = _window.WindowState == WindowState.Maximized;
        frame.CornerRadius = maximized ? default : new CornerRadius(FrameCorner);

        if (_frameChromeCaptured)
        {
            frame.Margin = maximized ? default : _frameMargin;
            frame.BoxShadow = maximized ? default : _frameShadow;
        }

        if (!playPulse)
        {
            return;
        }

        // U27：不在这里手动设 scale(1)。ToggleMaximize 若预置 0.985、这里再设 1，
        // 两次赋值落在同一帧，Transition 起点被覆盖 → 最大化 / 还原看不到动画。
        // 统一交给脉冲动画，动画结束属性自然回到常态。
        WindowChromeAnimation.PlayStatePulse(frame);
    }

    private void ToggleMaximize()
    {
        if (_window is null || !_window.CanMaximize)
        {
            return;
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
