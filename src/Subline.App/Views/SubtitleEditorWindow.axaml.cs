using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Subline.Services;
using Subline.ViewModels;

namespace Subline.Views;

public partial class SubtitleEditorWindow : Window
{
    private readonly DispatcherTimer _playTimer;
    private readonly ISettingsStore? _settings;
    private SubtitleEditorViewModel? _viewModel;
    private DateTime _lastTick;
    private bool _seeking;
    private EditorPalette _palette;

    /// <summary>设计器 / XAML 兜底：不带设置存储时不做位置记忆。</summary>
    public SubtitleEditorWindow() : this(null)
    {
    }

    public SubtitleEditorWindow(ISettingsStore? settings)
    {
        _settings = settings;

        // 配色必须先于 InitializeComponent 注入窗口级资源：XAML 里的 Editor*Brush 都是 DynamicResource，
        // 写进窗口资源后既能覆盖全局，也能在切换时靠同名覆盖实时刷新（U20）。
        _palette = EditorPalettes.Parse(settings?.Current.SubtitleEditorPalette);
        EditorPalettes.Apply(Resources, _palette);

        InitializeComponent();

        _playTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(33), DispatcherPriority.Render, OnPlayTick);

        Timeline.SeekRequested += (_, seconds) => _viewModel?.Seek(seconds);
        Timeline.CueSelected += (_, id) => _viewModel?.SelectCue(id);
        Timeline.CueAdjusted += (_, adjustment) =>
            _viewModel?.AdjustCue(adjustment.Id, adjustment.Mode, adjustment.Start, adjustment.End);
        Timeline.CueDragCompleted += (_, _) => _viewModel?.CommitTimelineEdit();
        Timeline.ScrubStarted += (_, _) => _viewModel?.BeginScrub();
        Timeline.ScrubCompleted += (_, _) => _viewModel?.EndScrub();
        Timeline.ZoomRequested += (_, request) => _viewModel?.Zoom(request.Factor, request.AnchorSeconds);
        Timeline.PanRequested += (_, seconds) => _viewModel?.Pan(seconds);
        Timeline.CueNudgeRequested += (_, nudge) => _viewModel?.NudgeCue(nudge.Id, nudge.Mode, nudge.DeltaSeconds);
        Timeline.UndoRequested += (_, _) => RunHistory(undo: true);
        Timeline.RedoRequested += (_, _) => RunHistory(undo: false);

        // 进度条按下/抬起必须在隧道阶段注册：Slider 的拇指（Thumb）会把 PointerPressed 标成已处理，
        // 冒泡阶段（XAML 里直接写 PointerPressed="..."）收不到，_seeking 永远为 false，
        // 拖动就只改了滑块外观、不触发定位（表现为「拖不动播放进度」）。
        SeekSlider.AddHandler(PointerPressedEvent, OnSeekSliderPointerPressed, RoutingStrategies.Tunnel);
        // 抬起在窗口层兜底：指针可能在滑块外释放，或拇指吃掉事件后没人复位 _seeking。
        AddHandler(PointerReleasedEvent, OnSeekSliderPointerReleased,
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble, handledEventsToo: true);

        // Delete 删除选中字幕（U24）：必须在隧道阶段抢在 TextBox 之前拿事件，理由见 OnEditorKeyDown。
        AddHandler(KeyDownEvent, OnEditorKeyDown, RoutingStrategies.Tunnel);
    }

    // ==================== 窗口位置 / 尺寸记忆 ====================

    /// <summary>
    /// 回到上次关闭时的位置与尺寸。必须在 Show 之前调用：窗口已经显示再挪会看到一跳。
    /// 返回 false 表示没有可用记录（首次打开），由调用方决定居中方式。
    /// </summary>
    public bool RestoreSavedBounds()
    {
        if (_settings is not { } settings)
        {
            return false;
        }

        var saved = settings.Current;
        if (saved.SubtitleEditorWindowWidthPx < MinWidth || saved.SubtitleEditorWindowHeightPx < MinHeight)
        {
            return false;
        }

        PixelPoint? savedPoint = saved.SubtitleEditorWindowLeftPx is { } left
                                 && saved.SubtitleEditorWindowTopPx is { } top
            ? new PixelPoint(left, top)
            : null;

        // 判屏优先用上次的位置：窗口还没 Show，ScreenFromWindow 拿到的多半是主屏，
        // 直接拿它比对会把「上次停在副屏」误判成离屏。
        var screen = (savedPoint is { } point ? Screens.ScreenFromPoint(point) : null)
                     ?? Screens.ScreenFromWindow(this)
                     ?? Screens.Primary;

        var scaling = screen is { Scaling: > 0 } known ? known.Scaling : 1d;
        var width = saved.SubtitleEditorWindowWidthPx;
        var height = saved.SubtitleEditorWindowHeightPx;

        // 换了显示器（或分辨率变了）时，别让窗口比工作区还大
        if (screen is { } current)
        {
            width = Math.Min(width, current.WorkingArea.Width / scaling - 24);
            height = Math.Min(height, current.WorkingArea.Height / scaling - 24);
        }

        Width = Math.Max(MinWidth, width);
        Height = Math.Max(MinHeight, height);

        // 没记位置、或上次的左上角已经不在任何屏幕上（拔掉副屏）：只恢复尺寸，位置退回屏幕居中
        if (savedPoint is not { } target)
        {
            CenterOnScreen();
            return true;
        }

        Position = target;
        return true;
    }

    private void SaveWindowBounds()
    {
        if (_settings is not { } settings)
        {
            return;
        }

        // 最大化 / 最小化时保存的矩形不是用户摆的那个，保留上一次的记录
        if (WindowState == WindowState.Normal)
        {
            var current = settings.Current;
            current.SubtitleEditorWindowLeftPx = Position.X;
            current.SubtitleEditorWindowTopPx = Position.Y;
            current.SubtitleEditorWindowWidthPx = Bounds.Width;
            current.SubtitleEditorWindowHeightPx = Bounds.Height;
        }

        settings.Save();
    }

    /// <summary>首次打开：居中到主窗口上（编辑器不设 Owner，见 <see cref="SubtitleEditorService"/>）。</summary>
    public void CenterOver(Window owner)
    {
        var scaling = owner.RenderScaling > 0 ? owner.RenderScaling : 1d;
        var ownerSize = owner.Bounds.Size;
        Position = new PixelPoint(
            owner.Position.X + (int)Math.Round((ownerSize.Width - Width) * scaling / 2),
            owner.Position.Y + (int)Math.Round((ownerSize.Height - Height) * scaling / 2));
    }

    /// <summary>首次打开且没有主窗口可参照时，居中到当前屏幕。</summary>
    public void CenterOnScreen()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is not { Scaling: > 0 } current)
        {
            return;
        }

        var work = current.WorkingArea;
        var width = (int)Math.Round(Width * current.Scaling);
        var height = (int)Math.Round(Height * current.Scaling);
        Position = new PixelPoint(work.X + (work.Width - width) / 2, work.Y + (work.Height - height) / 2);
    }

    // ==================== U16：两条分隔条的拖拽 ====================
    // 用 Border + 指针事件自己实现，而不是 GridSplitter：目标尺寸是绑定出来的，
    // GridSplitter/Thumb 直接写列宽或行高会被绑定覆盖，拖了没反应。

    private bool _draggingCueSplitter;
    private bool _draggingTimelineSplitter;
    private Point _splitterOrigin;


    private void OnCueSplitterPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control handle || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _draggingCueSplitter = true;
        _splitterOrigin = e.GetPosition(this);
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    /// <summary>
    /// 分隔条拖动统一在窗口层处理：9px 的命中区很窄，指针一离开就收不到事件，
    /// 所以按下后改由窗口跟随指针位移（不依赖子控件继续命中）。
    /// </summary>
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (!_draggingCueSplitter && !_draggingTimelineSplitter)
        {
            return;
        }

        if (_viewModel is not { } viewModel)
        {
            return;
        }

        var current = e.GetPosition(this);
        if (_draggingCueSplitter)
        {
            viewModel.CuePanelWidth += _splitterOrigin.X - current.X;
        }

        if (_draggingTimelineSplitter)
        {
            viewModel.TimelineHeight += _splitterOrigin.Y - current.Y;
        }

        _splitterOrigin = current;
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        if (!_draggingCueSplitter && !_draggingTimelineSplitter)
        {
            return;
        }

        _draggingCueSplitter = false;
        _draggingTimelineSplitter = false;
        _viewModel?.PersistLayout();
    }

    private void OnTimelineSplitterPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Control handle || !e.GetCurrentPoint(handle).Properties.IsLeftButtonPressed)
        {
            return;
        }

        _draggingTimelineSplitter = true;
        _splitterOrigin = e.GetPosition(this);
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    /// <summary>「另存为」收在下拉里：点箭头才展开，主按钮仍然是保存。</summary>
    private void OnSaveMenuClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Flyout: { } flyout } target)
        {
            flyout.ShowAt(target);
        }
    }

    /// <summary>
    /// 标题栏「配色」：青蓝相近色 ⇄ 中性炭黑提亮（U20）。
    /// 改写窗口级同名资源即可让 DynamicResource 重新求值，无需重建窗口；时间轴是自绘控件，单独通知。
    /// </summary>
    private void OnTogglePaletteClick(object? sender, RoutedEventArgs e)
    {
        _palette = EditorPalettes.Toggle(_palette);
        EditorPalettes.Apply(Resources, _palette);
        Timeline.ReloadPalette();

        if (_settings is { } settings)
        {
            settings.Current.SubtitleEditorPalette = EditorPalettes.Serialize(_palette);
            settings.Save();
        }
    }

    /// <summary>Ctrl+Z / Ctrl+Y：命令带 CanExecute，先判断再执行，避免空栈时白跑一趟。</summary>
    private void RunHistory(bool undo)
    {
        var command = undo ? _viewModel?.UndoCommand : _viewModel?.RedoCommand;
        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
        }
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _viewModel = DataContext as SubtitleEditorViewModel;

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        }

        base.OnDataContextChanged(e);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        // 关窗前把位置尺寸记下来；关闭后再读 Bounds 已经是空的
        SaveWindowBounds();
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _playTimer.Stop();

        if (_viewModel is not null)
        {
            _viewModel.PropertyChanged -= OnViewModelPropertyChanged;
            _viewModel.Dispose();
            _viewModel = null;
        }

        base.OnClosed(e);
    }

    /// <summary>列表项里的输入框获得焦点时同步选中该条（与设计稿一致）。</summary>
    private void OnCueListGotFocus(object? sender, FocusChangedEventArgs e)
    {
        if (_viewModel is null || e.Source is not Control control)
        {
            return;
        }

        if (control.DataContext is SubtitleCueItemViewModel cue)
        {
            _viewModel.SelectedCue = cue;
        }
    }

    /// <summary>
    /// Delete 删除当前选中的字幕（U24）。
    /// 注册在隧道阶段是必须的：TextBox 有字符可删时会自己吃掉 Delete，冒泡阶段就再也收不到；
    /// 反过来若在冒泡阶段兜底，光标停在文本末尾时 TextBox 不标记 Handled，编辑文本就会误删整条字幕。
    /// 所以先收事件、再判断焦点是否落在文本输入里，是文本输入就原样放行给 TextBox。
    /// </summary>
    private void OnEditorKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Delete || _viewModel is not { } viewModel)
        {
            return;
        }

        if (IsTextInputFocused(e.Source as Visual))
        {
            return;
        }

        if (viewModel.DeleteSelectedCueCommand.CanExecute(null))
        {
            viewModel.DeleteSelectedCueCommand.Execute(null);
            e.Handled = true;
        }
    }

    /// <summary>焦点是否在文本输入控件里（含输入框内部的模板子元素）。</summary>
    private bool IsTextInputFocused(Visual? source)
    {
        var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Visual ?? source;

        for (var visual = focused; visual is not null; visual = visual.GetVisualParent())
        {
            if (visual is TextBox)
            {
                return true;
            }
        }

        return false;
    }

    private void OnSeekSliderValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_viewModel is not { } viewModel)
        {
            return;
        }

        if (_seeking)
        {
            // 用户拖动进度条：真正定位（播放中会被临时暂停）。
            viewModel.Seek(e.NewValue);
            return;
        }

        // 兜底：按下事件万一没走到（拇指吃掉事件、或指针在窗口外按下），
        // 「滑块值与播放位置不一致」本身就说明是用户在拖，而不是播放推进。
        if (Math.Abs(e.NewValue - viewModel.Position) > 0.001)
        {
            viewModel.Seek(e.NewValue);
            return;
        }

        // 播放/时间轴引起的值变化：只保证播放头不出可视范围。
        viewModel.RevealPosition();
    }

    private void OnSeekSliderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_seeking)
        {
            return;
        }

        _seeking = true;
        _viewModel?.BeginScrub();
    }

    private void OnSeekSliderPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_seeking)
        {
            return;
        }

        _seeking = false;
        _viewModel?.EndScrub();
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SubtitleEditorViewModel.IsPlaying) || _viewModel is null)
        {
            return;
        }

        if (_viewModel.IsPlaying)
        {
            _lastTick = DateTime.UtcNow;
            _playTimer.Start();
        }
        else
        {
            _playTimer.Stop();
        }
    }

    private void OnPlayTick(object? sender, EventArgs e)
    {
        if (_viewModel is not { IsPlaying: true })
        {
            _playTimer.Stop();
            return;
        }

        var now = DateTime.UtcNow;
        var elapsed = (now - _lastTick).TotalSeconds;
        _lastTick = now;
        _viewModel.Tick(elapsed);
    }
}
