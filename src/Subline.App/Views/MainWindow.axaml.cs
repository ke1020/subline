using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Subline.ViewModels;

namespace Subline.Views;

public partial class MainWindow : Window
{
    private readonly DispatcherTimer _hideDragOverlayTimer;
    private bool _queueDragActive;
    private bool _sectionDragActive;
    private bool _minimizing;

    /// <summary>首选项弹窗拖动：位移作用在外层 <c>PreferencesHost</c> 上，内层保留 modal 的缩放过渡。</summary>
    private TranslateTransform? _preferencesDrag;
    private MainViewModel? _viewModel;
    private Point _preferencesDragStart;
    private Vector _preferencesDragOffset;
    private bool _preferencesDragging;

    /// <summary>托盘是否可用；不可用时关闭/最小化退回系统默认行为。</summary>
    public bool TrayAvailable { get; set; } = true;

    public MainWindow()
    {
        InitializeComponent();

        _hideDragOverlayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _hideDragOverlayTimer.Tick += (_, _) => HideDragOverlay();

        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragEnterEvent, OnDragOver, handledEventsToo: true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver, handledEventsToo: true);
        AddHandler(DragDrop.DragLeaveEvent, OnDragLeave, handledEventsToo: true);
        AddHandler(DragDrop.DropEvent, OnDrop, handledEventsToo: true);
        Deactivated += (_, _) => HideDragOverlay();

        QueueList.AddHandler(PointerMovedEvent, OnQueuePointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        QueueList.AddHandler(PointerReleasedEvent, OnQueuePointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        QueueList.PointerCaptureLost += OnQueuePointerCaptureLost;

        SectionList.AddHandler(PointerMovedEvent, OnSectionPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        SectionList.AddHandler(PointerReleasedEvent, OnSectionPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        SectionList.PointerCaptureLost += OnSectionPointerCaptureLost;
    }

    private void OnSectionHandlePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (sender is not Control handle || handle.DataContext is not ParamSectionViewModel section)
        {
            return;
        }

        if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed || !vm.BeginSectionDrag(section))
        {
            return;
        }

        _sectionDragActive = true;
        e.Pointer.Capture(SectionList);
        e.Handled = true;
    }

    private void OnSectionPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_sectionDragActive || DataContext is not MainViewModel vm)
        {
            return;
        }

        vm.UpdateSectionDropTarget(SectionIndexAt(e.GetPosition(SectionList), out var insertAfter), insertAfter);
        e.Handled = true;
    }

    private void OnSectionPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_sectionDragActive || DataContext is not MainViewModel vm)
        {
            return;
        }

        _sectionDragActive = false;
        vm.CompleteSectionDrag();
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void OnSectionPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!_sectionDragActive)
        {
            return;
        }

        _sectionDragActive = false;

        if (DataContext is MainViewModel vm)
        {
            vm.CancelSectionDrag();
        }
    }

    private int SectionIndexAt(Point position, out bool insertAfter)
    {
        insertAfter = false;

        var sections = SectionList.GetVisualDescendants()
            .OfType<Border>()
            .Where(border => border.Classes.Contains("param-sec"))
            .ToList();

        for (var i = 0; i < sections.Count; i++)
        {
            if (sections[i].TranslatePoint(default, SectionList) is not { } origin)
            {
                continue;
            }

            var height = sections[i].Bounds.Height;
            if (position.Y < origin.Y + height)
            {
                insertAfter = position.Y > origin.Y + height / 2;
                return i;
            }
        }

        insertAfter = sections.Count > 0;
        return Math.Max(0, sections.Count - 1);
    }

    private void OnQueueHandlePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        if (sender is not Control handle || handle.DataContext is not QueueTaskViewModel task)
        {
            return;
        }

        if (!e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed || !vm.BeginQueueDrag(task))
        {
            return;
        }

        _queueDragActive = true;
        e.Pointer.Capture(QueueList);
        e.Handled = true;
    }

    private void OnQueuePointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_queueDragActive || DataContext is not MainViewModel vm)
        {
            return;
        }

        vm.UpdateQueueDropTarget(QueueIndexAt(e.GetPosition(QueueList), out var insertAfter), insertAfter);
        e.Handled = true;
    }

    private void OnQueuePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_queueDragActive || DataContext is not MainViewModel vm)
        {
            return;
        }

        _queueDragActive = false;
        vm.CompleteQueueDrag();
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void OnQueuePointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!_queueDragActive)
        {
            return;
        }

        _queueDragActive = false;

        if (DataContext is MainViewModel vm)
        {
            vm.CancelQueueDrag();
        }
    }

    private int QueueIndexAt(Point position, out bool insertAfter)
    {
        insertAfter = false;

        var rows = QueueList.GetVisualDescendants()
            .OfType<Border>()
            .Where(border => border.Classes.Contains("q-row"))
            .ToList();

        for (var i = 0; i < rows.Count; i++)
        {
            if (rows[i].TranslatePoint(default, QueueList) is not { } origin)
            {
                continue;
            }

            var height = rows[i].Bounds.Height;
            if (position.Y < origin.Y + height)
            {
                insertAfter = position.Y > origin.Y + height / 2;
                return i;
            }
        }

        insertAfter = rows.Count > 0;
        return Math.Max(0, rows.Count - 1);
    }

    private void HideDragOverlay()
    {
        _hideDragOverlayTimer.Stop();

        if (DataContext is MainViewModel vm && vm.IsDragOver)
        {
            vm.IsDragOver = false;
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        UpdateFrameCorner();

        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null || screen.Scaling <= 0)
        {
            return;
        }

        var work = screen.WorkingArea;
        var maxWidth = work.Width / screen.Scaling - 24;
        var maxHeight = work.Height / screen.Scaling - 24;
        if (Width <= maxWidth && Height <= maxHeight)
        {
            return;
        }

        Width = Math.Min(Width, maxWidth);
        Height = Math.Min(Height, maxHeight);
        Position = new PixelPoint(
            work.X + (int)((work.Width - Width * screen.Scaling) / 2),
            work.Y + (int)((work.Height - Height * screen.Scaling) / 2));
    }

    /// <summary>关闭按钮默认收进托盘；托盘不可用或已请求退出时才真正关闭。</summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (TrayAvailable && !App.IsExiting)
        {
            e.Cancel = true;
            HideToTray();
            return;
        }

        base.OnClosing(e);
    }

    /// <summary>从托盘还原窗口并激活。</summary>
    public void ShowFromTray()
    {
        if (!IsVisible)
        {
            Show();
        }

        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        AnimateWindowState();
        Activate();
    }

    private void HideToTray()
    {
        HideDragOverlay();
        Hide();
    }

    private void TitleBar_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Source is Visual visual && visual.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (e.ClickCount == 2)
        {
            ToggleMaximize();
            return;
        }

        BeginMoveDrag(e);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as MainViewModel;

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        base.OnDataContextChanged(e);
    }

    /// <summary>首选项关闭后把拖动位移复位，下次打开仍居中显示。</summary>
    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.IsPreferencesOpen) && _viewModel?.IsPreferencesOpen == false)
        {
            ResetPreferencesDrag();
        }
    }

    private void OnPreferencesHeaderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // 标题栏上的关闭按钮不触发拖动。
        if (e.Source is Visual visual && visual.FindAncestorOfType<Button>(includeSelf: true) is not null)
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _preferencesDrag ??= CreatePreferencesDragTransform();
        _preferencesDragStart = e.GetPosition(PreferencesOverlay);
        _preferencesDragging = true;
        e.Pointer.Capture(sender as IInputElement);
        e.Handled = true;
    }

    private void OnPreferencesHeaderPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_preferencesDragging || _preferencesDrag is null)
        {
            return;
        }

        var offset = ClampPreferencesOffset(
            _preferencesDragOffset + (e.GetPosition(PreferencesOverlay) - _preferencesDragStart));

        _preferencesDrag.X = offset.X;
        _preferencesDrag.Y = offset.Y;
        e.Handled = true;
    }

    private void OnPreferencesHeaderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_preferencesDragging)
        {
            return;
        }

        EndPreferencesDrag();
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void OnPreferencesHeaderPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_preferencesDragging)
        {
            EndPreferencesDrag();
        }
    }

    private TranslateTransform CreatePreferencesDragTransform()
    {
        var transform = new TranslateTransform();
        PreferencesHost.RenderTransform = transform;
        return transform;
    }

    private void EndPreferencesDrag()
    {
        _preferencesDragging = false;

        if (_preferencesDrag is not null)
        {
            _preferencesDragOffset = new Vector(_preferencesDrag.X, _preferencesDrag.Y);
        }
    }

    private void ResetPreferencesDrag()
    {
        _preferencesDragging = false;
        _preferencesDragOffset = default;

        if (_preferencesDrag is not null)
        {
            _preferencesDrag.X = 0;
            _preferencesDrag.Y = 0;
        }
    }

    /// <summary>限制拖动范围，保证弹窗始终有至少 12px 留在窗口内。</summary>
    private Vector ClampPreferencesOffset(Vector offset)
    {
        var overlay = PreferencesOverlay.Bounds.Size;
        var host = PreferencesHost.Bounds.Size;

        if (overlay.Width <= 0 || host.Width <= 0)
        {
            return offset;
        }

        var maxX = Math.Max(0, (overlay.Width - host.Width) / 2 - 12);
        var maxY = Math.Max(0, (overlay.Height - host.Height) / 2 - 12);

        return new Vector(Math.Clamp(offset.X, -maxX, maxX), Math.Clamp(offset.Y, -maxY, maxY));
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var accepted = e.DataTransfer is { } dataTransfer && dataTransfer.Contains(DataFormat.File);
        e.DragEffects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;

        _hideDragOverlayTimer.Stop();

        if (DataContext is MainViewModel vm && vm.IsDragOver != accepted)
        {
            vm.IsDragOver = accepted;
        }
    }

    private void OnDragLeave(object? sender, DragEventArgs e)
    {
        e.Handled = true;

        _hideDragOverlayTimer.Stop();
        _hideDragOverlayTimer.Start();
    }

    private async void OnDrop(object? sender, DragEventArgs e)
    {
        e.Handled = true;

        _hideDragOverlayTimer.Stop();

        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        vm.IsDragOver = false;

        var items = e.DataTransfer is { } dataTransfer ? dataTransfer.TryGetFiles() : null;
        if (items is null)
        {
            return;
        }

        var paths = items
            .Select(item => item.TryGetLocalPath())
            .Where(path => !string.IsNullOrEmpty(path))
            .Select(path => path!)
            .ToList();

        if (paths.Count == 0)
        {
            return;
        }

        try
        {
            await vm.ImportDroppedFilesAsync(paths);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"拖放导入失败: {ex}");
        }
    }

    private void ToggleMaximize()
    {
        if (this.FindControl<Border>("RootFrame") is { } frame)
        {
            frame.RenderTransform = TransformOperations.Parse("scale(0.985)");
        }

        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == WindowStateProperty)
        {
            UpdateFrameCorner();
            AnimateWindowState();
        }
    }

    private void AnimateWindowState()
    {
        if (WindowState == WindowState.Minimized)
        {
            return;
        }

        if (this.FindControl<Border>("RootFrame") is not { } content)
        {
            return;
        }

        content.Opacity = 1;
        content.RenderTransform = TransformOperations.Parse("scale(1)");
    }

    private void UpdateFrameCorner()
    {
        if (this.FindControl<Border>("RootFrame") is { } frame)
        {
            frame.CornerRadius = WindowState == WindowState.Maximized
                ? new CornerRadius(0)
                : new CornerRadius(12);
        }
    }

    private async void Minimize_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_minimizing)
        {
            return;
        }

        _minimizing = true;

        try
        {
            if (this.FindControl<Border>("RootFrame") is { } content)
            {
                content.RenderTransform = TransformOperations.Parse("scale(0.985)");

                await Task.Delay(110);
            }

            if (TrayAvailable && !App.IsExiting)
            {
                HideToTray();
                return;
            }

            WindowState = WindowState.Minimized;
        }
        finally
        {
            _minimizing = false;
        }
    }

    private void Maximize_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => ToggleMaximize();

    private void Close_Click(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => Close();
}