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
using Subline.Controls;
using Subline.Services;
using Subline.ViewModels;

namespace Subline.Views;

public partial class MainWindow : Window
{
    private readonly ISettingsStore? _settings;
    private readonly DispatcherTimer _hideDragOverlayTimer;
    private bool _queueDragActive;
    private bool _sectionDragActive;
    private bool _minimizing;
    private MainViewModel? _viewModel;

    /// <summary>托盘是否可用；不可用时关闭/最小化退回系统默认行为。</summary>
    public bool TrayAvailable { get; set; } = true;

    public MainWindow() : this(null)
    {
    }

    public MainWindow(ISettingsStore? settings)
    {
        _settings = settings;
        InitializeComponent();

        _hideDragOverlayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
        _hideDragOverlayTimer.Tick += (_, _) => HideDragOverlay();

        // U9 / U10：窗口尺寸决定是否进入紧凑布局，也决定初始列宽是否需要重算
        SizeChanged += (_, e) => _viewModel?.UpdateWindowWidth(e.NewSize.Width);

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

        // 参数区里的可搜索下拉（目标语言）：按下整块字段就展开候选，不等按钮的 Click。
        // 输入框与按钮都会把 PointerPressed 标成已处理，所以挂在隧道阶段。
        SectionList.AddHandler(PointerPressedEvent, OnSearchFieldPointerPressed, RoutingStrategies.Tunnel,
            handledEventsToo: true);
    }

    /// <summary>
    /// 「目标语言」这类可搜索下拉：按在字段的任意位置（输入框、右侧箭头、内边距）都直接展开 / 收起候选。
    /// 仅靠按钮的 Click 触发时，第一次按下经常不生效，表现为「要点好几次才弹出」。
    /// </summary>
    private void OnSearchFieldPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(SectionList).Properties.IsLeftButtonPressed || e.Source is not Visual source)
        {
            return;
        }

        foreach (var ancestor in source.GetSelfAndVisualAncestors())
        {
            // 「清除选择」按钮自己处理点击，不要顺带把候选浮层展开。
            if (ancestor is Button clearButton && clearButton.Classes.Contains("lang-clear"))
            {
                return;
            }

            if (ancestor is Border border
                && border.Classes.Contains("lang-field")
                && border.DataContext is SearchFieldViewModel field)
            {
                field.ToggleDropDown();
                return;
            }
        }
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

        // 列表已虚拟化：只能拿到可见行，所以按「容器 → 数据索引」换算，
        // 不能用可见行的序号当队列序号（滚动后两者不再一致）。
        var rows = QueueList.GetRealizedContainers()
            .OfType<ListBoxItem>()
            .Select(item => (
                Index: QueueList.IndexFromContainer(item),
                Origin: item.TranslatePoint(default, QueueList),
                Height: item.Bounds.Height))
            .Where(row => row.Index >= 0 && row.Origin is not null)
            .OrderBy(row => row.Index)
            .ToList();

        foreach (var row in rows)
        {
            if (position.Y < row.Origin!.Value.Y + row.Height)
            {
                insertAfter = position.Y > row.Origin.Value.Y + row.Height / 2;
                return row.Index;
            }
        }

        insertAfter = rows.Count > 0;
        return rows.Count > 0 ? rows[^1].Index : 0;
    }

    private void HideDragOverlay()
    {
        _hideDragOverlayTimer.Stop();

        if (DataContext is MainViewModel vm)
        {
            if (vm.IsDragOver)
            {
                vm.IsDragOver = false;
            }

            if (vm.IsPackageDragOver)
            {
                vm.IsPackageDragOver = false;
            }
        }
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        ApplySavedWindowSize();
        UpdateFrameCorner();

        if (OperatingSystem.IsMacOS())
        {
            ApplyMacOSChrome();
        }

        FitToWorkArea();

        // 跨屏拖动或系统缩放变化后重新收敛一次：否则在 100% 与 200% 的屏幕之间来回拖，
        // 窗口尺寸会停在上一块屏幕的合法值上，到小屏就出界。
        ScalingChanged += (_, _) => FitToWorkArea();
    }

    /// <summary>
    /// macOS 上改回系统装饰：XAML 里的 <c>WindowDecorations="None"</c> 会把红绿灯一起去掉，
    /// 用户只剩窗口内的自绘按钮，同时失去原生的全屏 / 缩放 / 关闭手势。这里恢复完整装饰并隐藏自绘按钮。
    /// 需要在 macOS 实机上确认标题栏高度与拖拽区域。
    /// </summary>
    private void ApplyMacOSChrome()
    {
        WindowDecorations = WindowDecorations.Full;

        if (this.FindControl<Control>("WindowButtons") is { } buttons)
        {
            buttons.IsVisible = false;
        }
    }

    /// <summary>
    /// 恢复上次关闭时的窗口尺寸（不恢复位置，交给 <see cref="FitToWorkArea"/> 兜底）。
    /// 没有记录或记录异常时沿用 XAML 里的默认尺寸。
    /// </summary>
    private void ApplySavedWindowSize()
    {
        var settings = _settings?.Current;
        if (settings is null)
        {
            return;
        }

        if (settings.WindowWidthPx > 0 && settings.WindowHeightPx > 0)
        {
            Width = Math.Max(MinWidth, settings.WindowWidthPx);
            Height = Math.Max(MinHeight, settings.WindowHeightPx);
        }

        if (settings.WindowMaximized)
        {
            WindowState = WindowState.Maximized;
        }
    }

    /// <summary>把当前尺寸写回设置；最大化 / 最小化时只记标志，正常尺寸保留上一次的值。</summary>
    private void SaveWindowSize()
    {
        var settings = _settings?.Current;
        if (settings is null)
        {
            return;
        }

        settings.WindowMaximized = WindowState == WindowState.Maximized;

        if (WindowState == WindowState.Normal && Bounds.Width > 0 && Bounds.Height > 0)
        {
            settings.WindowWidthPx = Bounds.Width;
            settings.WindowHeightPx = Bounds.Height;
        }

        _settings!.Save();
    }

    /// <summary>
    /// 把窗口收敛到当前屏幕工作区内，并同步压低 <see cref="Window.MinWidth"/> / <see cref="Window.MinHeight"/>。
    /// 只收敛最小值是不够的：1920×1080 在 200% 缩放下工作区只有 960×520，
    /// clamp 出来的 936×496 会被写死的 1080×680 最小值顶回去，窗口比屏幕还大，底部与右侧直接出界。
    /// </summary>
    private void FitToWorkArea()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is null || screen.Scaling <= 0)
        {
            return;
        }

        var work = screen.WorkingArea;
        var maxWidth = Math.Max(320, work.Width / screen.Scaling - 24);
        var maxHeight = Math.Max(240, work.Height / screen.Scaling - 24);

        MinWidth = Math.Min(MinWidth, maxWidth);
        MinHeight = Math.Min(MinHeight, maxHeight);

        // 装得下就保持原尺寸与位置（位置由持久化逻辑负责），只在装不下时收缩并居中。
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

    /// <summary>
    /// 关闭按钮默认收进托盘；托盘不可用或已请求退出时才真正关闭。
    /// 首次关闭先由 ViewModel 弹一次「收进托盘」说明（U2），避免用户以为点 X 没反应。
    /// </summary>
    protected override void OnClosing(WindowClosingEventArgs e)
    {
        if (TrayAvailable && !App.IsExiting)
        {
            e.Cancel = true;

            if (_viewModel?.RequestTrayClose() == false)
            {
                return;
            }

            HideToTray();
            return;
        }

        SaveWindowSize();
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
            // 还原走 OnPropertyChanged：从最小化恢复只复位内容缩放 / 透明度，不播淡入脉冲，这里不重复处理。
            WindowState = WindowState.Normal;
        }
        else if (this.FindControl<Border>("RootFrame") is { } frame)
        {
            // 只是从托盘隐藏后重现：清掉最小化前置动画留下的 scale(0.985)。
            WindowChromeAnimation.Reset(frame);
        }

        Activate();
    }

    private void HideToTray()
    {
        // 关闭按钮最常见的结果是「收进托盘」，尺寸要在这里就落盘，等 OnClosing 太晚。
        SaveWindowSize();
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
            _viewModel.TrayHintHideRequested -= OnTrayHintHideRequested;
            _viewModel.TrayHintExitRequested -= OnExitRequested;
            _viewModel.ExitRequested -= OnExitRequested;
        }

        _viewModel = DataContext as MainViewModel;

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
            _viewModel.TrayHintHideRequested += OnTrayHintHideRequested;
            _viewModel.TrayHintExitRequested += OnExitRequested;
            _viewModel.ExitRequested += OnExitRequested;

            // 启动时按当前窗口宽度决定紧凑布局，不必等用户拖窗口
            _viewModel.UpdateWindowWidth(Bounds.Width);
            UpdateLayoutColumns(animate: false);
            EnsurePageViews();
        }

        base.OnDataContextChanged(e);
    }

    /// <summary>侧栏 / 检查器分隔条拖拽结束：把新宽度写回设置（U9 / U28）。</summary>
    private void OnLayoutSplitterDragCompleted(object? sender, VectorEventArgs e)
    {
        if (_viewModel is not { } vm)
        {
            return;
        }

        // 列宽不再是双向绑定，拖出来的值必须在这里同步回 ViewModel，
        // 再由 UpdateLayoutColumns 把夹取后的结果落回列上（拖出范围会弹回）。
        vm.SidebarWidth = BodyGrid.ColumnDefinitions[0].ActualWidth;
        vm.InspectorWidth = BodyGrid.ColumnDefinitions[4].ActualWidth;
        vm.PersistLayout();
        UpdateLayoutColumns(animate: false);
    }

    // ==================== U28：侧栏 / 检查器列宽动画 ====================

    private const double LayoutAnimationMs = 220;

    /// <summary>每列一个 token，快速连点时让旧动画自行退出。</summary>
    private readonly int[] _columnAnimationTokens = new int[5];

    private int _activeColumnAnimations;

    /// <summary>
    /// 把 ViewModel 的像素宽度写进主体 Grid 的列。折叠 / 展开与文件页切换时按 220ms 插值写入：
    /// <c>GridLength</c> 没有 animator，绑定或 Transition 都只能瞬跳（U28）。
    /// </summary>
    private void UpdateLayoutColumns(bool animate)
    {
        if (_viewModel is not { } vm)
        {
            return;
        }

        ApplyColumnWidth(0, vm.SidebarWidth, vm.SidebarMinWidth, vm.SidebarMaxWidth, animate);
        ApplyColumnWidth(4, vm.InspectorWidth, vm.InspectorMinWidth, vm.InspectorMaxWidth, animate);
    }

    private void ApplyColumnWidth(int index, double target, double minWidth, double maxWidth, bool animate)
    {
        var definitions = BodyGrid.ColumnDefinitions;
        if (index >= definitions.Count)
        {
            return;
        }

        var definition = definitions[index];
        var from = definition.Width.IsAbsolute ? definition.Width.Value : definition.ActualWidth;

        if (!animate || Math.Abs(from - target) < 0.5)
        {
            _columnAnimationTokens[index]++;
            definition.MinWidth = minWidth;
            definition.MaxWidth = maxWidth;
            definition.Width = new GridLength(target);
            return;
        }

        _ = AnimateColumnWidthAsync(index, definition, from, target, minWidth, maxWidth);
    }

    private async Task AnimateColumnWidthAsync(int index, ColumnDefinition definition,
        double from, double to, double minWidth, double maxWidth)
    {
        var token = ++_columnAnimationTokens[index];
        _activeColumnAnimations++;

        try
        {
            // 动画期间放松列约束：折叠目标的上下限（如侧栏 MaxWidth=56）会立刻把列夹到终点，
            // 中间帧根本写不进去，看起来仍然是一帧跳完。
            definition.MinWidth = 0;
            definition.MaxWidth = double.PositiveInfinity;

            var stopwatch = Stopwatch.StartNew();
            while (stopwatch.Elapsed.TotalMilliseconds < LayoutAnimationMs)
            {
                if (token != _columnAnimationTokens[index])
                {
                    return;
                }

                var progress = stopwatch.Elapsed.TotalMilliseconds / LayoutAnimationMs;
                var eased = 1 - Math.Pow(1 - progress, 3);
                definition.Width = new GridLength(from + ((to - from) * eased));

                await Task.Delay(16);
            }

            if (token != _columnAnimationTokens[index])
            {
                return;
            }

            definition.Width = new GridLength(to);
            definition.MinWidth = minWidth;
            definition.MaxWidth = maxWidth;
        }
        finally
        {
            _activeColumnAnimations--;

            // 动画被打断（又点了一次）时也要保证列最终落在约束内的合法值上。
            if (token == _columnAnimationTokens[index])
            {
                definition.Width = new GridLength(to);
                definition.MinWidth = minWidth;
                definition.MaxWidth = maxWidth;
            }
        }
    }

    private void OnTrayHintHideRequested(object? sender, EventArgs e) => HideToTray();

    private void OnExitRequested(object? sender, EventArgs e) => App.ExitApplication();

    /// <summary>
    /// 合并 / 模型 / 首选项三个页面的 XAML 体量都很大，启动时只创建当前要显示的页面，
    /// 其余等第一次切过去再实例化，避免首帧把三份页面都膨胀一遍。
    /// </summary>
    private void EnsurePageViews()
    {
        var vm = _viewModel;
        if (vm is null)
        {
            return;
        }

        if (vm.IsMergePage)
        {
            MergeHost.Content ??= new MergeView { DataContext = vm.MergePage };
        }

        if (vm.IsModelsPage)
        {
            ModelsHost.Content ??= new ModelsView { DataContext = vm.Models };
        }

        if (vm.IsPreferencesOpen)
        {
            PreferencesHost.Content ??= new PreferencesView();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(MainViewModel.IsMergePage)
            or nameof(MainViewModel.IsModelsPage)
            or nameof(MainViewModel.IsPreferencesOpen))
        {
            EnsurePageViews();
            return;
        }

        // 合并页会复用同一个 View；重新打开另一个合并任务时只换 DataContext，不重建视图。
        if (e.PropertyName is nameof(MainViewModel.MergePage))
        {
            if (MergeHost.Content is Control mergeView)
            {
                mergeView.DataContext = _viewModel?.MergePage;
            }

            return;
        }
        // U28：折叠 / 展开与文件页切换要把列宽平滑地推过去，而不是一帧跳完。
        if (e.PropertyName is nameof(MainViewModel.IsSidebarCollapsed)
            or nameof(MainViewModel.IsInspectorCollapsed)
            or nameof(MainViewModel.IsFilePage))
        {
            UpdateLayoutColumns(animate: true);
            return;
        }

        // 折叠状态变化会连带通知宽度（源生成器的 OnXxxChanged 早于 PropertyChanged），
        // 这里的「直接落值」必须推迟到本轮通知结束之后：否则会先把列宽瞬跳到终点，
        // 紧接着折叠事件再启动动画时起点=终点，动画等于没播。
        if (e.PropertyName is nameof(MainViewModel.SidebarWidth) or nameof(MainViewModel.InspectorWidth))
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_activeColumnAnimations == 0)
                {
                    UpdateLayoutColumns(animate: false);
                }
            }, DispatcherPriority.Background);

            return;
        }

        if (e.PropertyName is not (nameof(MainViewModel.IsQueueOpen)
            or nameof(MainViewModel.IsTaskLogOpen)))
        {
            return;
        }

        var vm = _viewModel;
        if (vm is null)
        {
            return;
        }

        if (vm.IsQueueOpen)
        {
            FocusWhenVisible(QueueHost);
        }
        else if (vm.IsTaskLogOpen)
        {
            FocusWhenVisible(TaskLogHost);
        }
        else
        {
            // 文件列表在 DataTemplate 里，没有可用的命名控件；把焦点交回窗口本身，
            // 下次 Tab 会从主操作（添加文件）重新开始，而不是留在已隐藏的浮层上。
            FocusWhenVisible(this);
        }
    }

    /// <summary>控件刚切换可见性时还没参与布局，Focus 会落空，故延后一帧。</summary>
    private static void FocusWhenVisible(Control? target)
    {
        if (target is null)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (target.IsVisible)
            {
                target.Focus();
            }
        }, DispatcherPriority.Input);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var accepted = e.DataTransfer is { } dataTransfer && dataTransfer.Contains(DataFormat.File);
        e.DragEffects = accepted ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;

        _hideDragOverlayTimer.Stop();

        if (DataContext is not MainViewModel vm)
        {
            return;
        }

        // 拖入 .zip：媒体文件与离线包共用同一层遮罩，只切换文案；任何页面都按离线包导入。
        var paths = GetDroppedPaths(e);
        var packageDrop = accepted && paths.Count > 0 && paths.All(IsPackageFile);

        if (vm.IsPackageDragOver != packageDrop)
        {
            vm.IsPackageDragOver = packageDrop;
        }

        if (vm.IsDragOver != (accepted && !packageDrop))
        {
            vm.IsDragOver = accepted && !packageDrop;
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
        vm.IsPackageDragOver = false;

        var paths = GetDroppedPaths(e);
        if (paths.Count == 0)
        {
            return;
        }

        // 离线包（模型 / 引擎共用格式）交给模型页自动识别，不按媒体文件处理。
        if (paths.All(IsPackageFile))
        {
            try
            {
                await vm.Models.ImportPackagesAsync(paths);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"离线包导入失败: {ex}");
            }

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

    private static List<string> GetDroppedPaths(DragEventArgs e)
    {
        if (e.DataTransfer is not { } dataTransfer)
        {
            return new List<string>();
        }

        return dataTransfer.TryGetFiles()
            ?.Select(item => item.TryGetLocalPath())
            .Where(path => !string.IsNullOrEmpty(path))
            .Select(path => path!)
            .ToList() ?? new List<string>();
    }

    private static bool IsPackageFile(string path)
        => path.EndsWith(PackageImportService.PackageExtension, StringComparison.OrdinalIgnoreCase)
           || EngineArchive.IsTarGz(path);

    private void ToggleMaximize()
    {
        // 不要在这里预置 scale(0.985)：无边框窗口的 WindowState 是同步跳变的，
        // 预置的起点会和状态变化回调里的终值落在同一帧、被直接覆盖，动画等于没播（U27）。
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

            if (this.FindControl<Border>("RootFrame") is not { } frame)
            {
                return;
            }

            // 从最小化恢复不播淡入脉冲（U32）：窗口是 WindowDecorations=None + TransparencyLevelHint=Transparent，
            // opacity 0.72 → 1 的淡入期间桌面会透上来，看着像整窗蒙了一层灰。这里直接复位到常态，
            // 顺带清掉最小化前置动画留下的 scale(0.985)。
            if (change.GetOldValue<WindowState>() == WindowState.Minimized)
            {
                WindowChromeAnimation.Reset(frame);
                return;
            }

            if (WindowState != WindowState.Minimized)
            {
                WindowChromeAnimation.PlayStatePulse(frame);
            }
        }
    }

    private void UpdateFrameCorner()
    {
        var radius = WindowState == WindowState.Maximized
            ? new CornerRadius(0)
            : new CornerRadius(12);

        if (this.FindControl<Border>("RootFrame") is { } frame)
        {
            frame.CornerRadius = radius;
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
