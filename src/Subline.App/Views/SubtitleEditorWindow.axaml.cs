using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Subline.ViewModels;

namespace Subline.Views;

public partial class SubtitleEditorWindow : Window
{
    private readonly DispatcherTimer _playTimer;
    private SubtitleEditorViewModel? _viewModel;
    private DateTime _lastTick;
    private bool _seeking;

    public SubtitleEditorWindow()
    {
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

    private void OnSeekSliderValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_seeking)
        {
            // 用户拖动进度条：真正定位（播放中会被临时暂停）。
            _viewModel?.Seek(e.NewValue);
            return;
        }

        // 播放/时间轴引起的值变化：只保证播放头不出可视范围。
        _viewModel?.RevealPosition();
    }

    private void OnSeekSliderPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _seeking = true;
        _viewModel?.BeginScrub();
    }

    private void OnSeekSliderPointerReleased(object? sender, RoutedEventArgs e)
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
