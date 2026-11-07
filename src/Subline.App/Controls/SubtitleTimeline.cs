using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.TextFormatting;
using Subline.Services;

namespace Subline.Controls;

/// <summary>时间轴上的一段字幕（ViewModel 组装的只读快照）。</summary>
public readonly record struct TimelineCue(string Id, double Start, double End, string Text, bool IsSelected);

/// <summary>拖动时间轴字幕块的结果：<paramref name="Mode"/> 0=整体移动，1=改开始，2=改结束。</summary>
public readonly record struct TimelineCueAdjustment(string Id, int Mode, double Start, double End);

/// <summary>时间轴缩放请求：<paramref name="Factor"/> &gt; 1 表示放大（可见区间变短）。</summary>
public readonly record struct TimelineZoomRequest(double Factor, double AnchorSeconds);

/// <summary>键盘微调请求：<paramref name="Mode"/> 0=整体移动，1=只改开始，2=只改结束。</summary>
public readonly record struct TimelineCueNudge(string Id, int Mode, double DeltaSeconds);

/// <summary>
/// 字幕时间轴：标尺 + 字幕块 + 播放头。支持点击定位、拖动块移动、拖两侧改时长、滚轮缩放、Shift+滚轮平移。
/// </summary>
public sealed class SubtitleTimeline : Control
{
    private const double RulerHeight = 18;
    private const double BlockPadding = 4;

    /// <summary>刻度轴横条（时间码 + 小竖杠）与轨道之间的分界：这条线以上都算「点哪跳哪」。</summary>
    private const double RulerBandHeight = RulerHeight + 2;
    private const double HandleWidth = 9;
    private const double ScrollbarHeight = 8;
    private const double ScrollbarGap = 5;

    /// <summary>刻度轴在可见区间内至少铺满这么多格，越大刻度越密。</summary>
    private const int RulerTickCount = 12;

    /// <summary>吸附判定距离（像素）：拖拽端点进入这个范围就贴到相邻字幕边界。</summary>
    private const double SnapPixels = 7;

    /// <summary>刻度步长候选（秒）。整数步长才能被 <see cref="FormatTick"/> 正确显示成 m:ss。</summary>
    private static readonly double[] Steps =
    {
        0.01, 0.02, 0.05, 0.1, 0.2, 0.25, 0.5, 1, 2, 3, 5, 10, 15, 30, 60, 120, 300, 600
    };

    // 面层色来自主题令牌：自绘控件吃不到 DynamicResource，所以在附加到视觉树 / 主题切换时
    // （ReloadPalette）主动取一次；取不到就退回暗色主题的那组常量。
    private const string EdgeKey = "BorderBrush";
    private const string TrackKey = "EditorTrackBrush";
    private const string ScrollTrackKey = "EditorScrollTrackBrush";
    private const string ScrollThumbKey = "EditorScrollThumbBrush";

    private static readonly IBrush RulerBrush = new SolidColorBrush(Color.Parse("#8A93A8"));
    private IBrush _edgeBrush = Fallback(EdgeKey);
    private static readonly IBrush BlockBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse("#C05B8CFF"), 0),
            new GradientStop(Color.Parse("#8C3F6BE0"), 1)
        }
    };

    private static readonly IBrush ActiveBlockBrush = new LinearGradientBrush
    {
        StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
        EndPoint = new RelativePoint(0, 1, RelativeUnit.Relative),
        GradientStops =
        {
            new GradientStop(Color.Parse("#FF8AA6FF"), 0),
            new GradientStop(Color.Parse("#FF5F7DFF"), 1)
        }
    };

    private static readonly IBrush BlockTextBrush = new SolidColorBrush(Colors.White);
    private static readonly IBrush HandleBrush = new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush HandleSoftBrush = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
    private static readonly IBrush PlayheadBrush = new SolidColorBrush(Color.Parse("#FF5C7A"));
    private IBrush _trackBrush = Fallback(TrackKey);
    private IBrush _scrollTrackBrush = Fallback(ScrollTrackKey);
    private IBrush _scrollThumbBrush = Fallback(ScrollThumbKey);
    private static readonly Typeface LabelFace = new(FontFamily.Default);
    private static readonly Typeface MonoFace = new("Consolas, Menlo, monospace");

    private static readonly IBrush GrabFillBrush = new SolidColorBrush(Colors.White);
    // 抓取光标位图只在系统缩放变化时重建，这里的描边色不跟随编辑器配色切换。
    private static readonly IBrush GrabOutlineBrush = new SolidColorBrush(Color.Parse("#FF1E3444"));

    private static readonly Cursor CrossCursor = new(StandardCursorType.Cross);
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly Cursor ResizeCursor = new(StandardCursorType.SizeWestEast);

    /// <summary>
    /// 悬停态：Icon.HandLeft，表示播放头/字幕块可以抓住。
    /// 位图按物理像素渲染，因此不能在静态字段里一次算完——缩放变化时由
    /// <see cref="UpdateIconCursors"/> 重建。
    /// </summary>
    private Cursor _grabCursor = HandCursor;

    /// <summary>按下拖动中：Icon.HandGrab，按下即生效，比张开手略小一圈。</summary>
    private Cursor _grabbingCursor = HandCursor;

    /// <summary>光标位图当前对应的缩放比；0 表示还没建过。</summary>
    private double _cursorScaling;

    private TimelineCue? _dragCue;
    private int _dragMode;
    private double _dragOriginX;
    private double _dragStart;
    private double _dragEnd;
    private bool _scrubbing;
    private bool _scrollDragging;
    private double _scrollOriginX;
    private string? _hoverCueId;
    private bool _hoverPlayhead;

    static SubtitleTimeline()
    {
        AffectsRender<SubtitleTimeline>(CuesProperty, DurationProperty, ViewStartProperty, ViewSpanProperty,
            PositionProperty);
    }

    public SubtitleTimeline()
    {
        ClipToBounds = true;
        Cursor = CrossCursor;
        // 键盘微调（U17）要求控件自己能拿到焦点：点一下时间轴即可。
        Focusable = true;
    }

    /// <summary>主题切换后重新取一次面层画笔（自绘控件不参与 DynamicResource，需要显式通知）。</summary>
    public void ReloadPalette()
    {
        _edgeBrush = Resolve(EdgeKey, _edgeBrush);
        _trackBrush = Resolve(TrackKey, _trackBrush);
        _scrollTrackBrush = Resolve(ScrollTrackKey, _scrollTrackBrush);
        _scrollThumbBrush = Resolve(ScrollThumbKey, _scrollThumbBrush);
        InvalidateVisual();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ReloadPalette();

        // 光标位图是按物理像素渲染的：缩放变了必须重做，否则 200% 下只有一半大小且发虚。
        if (TopLevel.GetTopLevel(this) is { } topLevel)
        {
            UpdateIconCursors(topLevel.RenderScaling);
            topLevel.ScalingChanged += OnTopLevelScalingChanged;
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is { } topLevel)
        {
            topLevel.ScalingChanged -= OnTopLevelScalingChanged;
        }

        base.OnDetachedFromVisualTree(e);
    }

    private void OnTopLevelScalingChanged(object? sender, EventArgs e)
    {
        if (sender is TopLevel topLevel)
        {
            UpdateIconCursors(topLevel.RenderScaling);
        }
    }

    /// <summary>
    /// 按当前缩放重建手形光标位图。位图尺寸与自动 DPI 都乘缩放比，
    /// 这样 100% / 150% / 200% 下光标的<b>逻辑尺寸</b>一致（以前固定 32px@96dpi）。
    /// </summary>
    private void UpdateIconCursors(double scaling)
    {
        if (scaling <= 0 || Math.Abs(scaling - _cursorScaling) < 0.01)
        {
            return;
        }

        var previousGrab = _grabCursor;
        var previousGrabbing = _grabbingCursor;
        _cursorScaling = scaling;

        // 热点与内边距都在「16 逻辑像素」的画布坐标系里，与 CreateIconCursor 的 logicalSize 对应。
        _grabCursor = CreateIconCursor("Icon.HandLeft", new PixelPoint(10, 8), 1, scaling);
        _grabbingCursor = CreateIconCursor("Icon.HandGrab", new PixelPoint(8, 8), 2.5, scaling);

        // 正在显示的光标也要换掉，否则要等下一次 hover 才更新。
        if (ReferenceEquals(Cursor, previousGrab))
        {
            Cursor = _grabCursor;
        }
        else if (ReferenceEquals(Cursor, previousGrabbing))
        {
            Cursor = _grabbingCursor;
        }
    }

    private IBrush Resolve(string key, IBrush fallback) =>
        this.TryFindResource(key, out var value) && value is IBrush brush ? brush : fallback;

    /// <summary>取不到主题资源时的兜底（暗色主题的对应色值）。</summary>
    private static IBrush Fallback(string key) => new SolidColorBrush(key switch
    {
        TrackKey => Color.Parse("#1E232C"),
        ScrollTrackKey => Color.Parse("#1A1F27"),
        ScrollThumbKey => Color.Parse("#3A4353"),
        _ => Color.Parse("#333A46")
    });

    public static readonly StyledProperty<IReadOnlyList<TimelineCue>?> CuesProperty =
        AvaloniaProperty.Register<SubtitleTimeline, IReadOnlyList<TimelineCue>?>(nameof(Cues));

    public static readonly StyledProperty<double> DurationProperty =
        AvaloniaProperty.Register<SubtitleTimeline, double>(nameof(Duration), 30d);

    public static readonly StyledProperty<double> ViewStartProperty =
        AvaloniaProperty.Register<SubtitleTimeline, double>(nameof(ViewStart));

    public static readonly StyledProperty<double> ViewSpanProperty =
        AvaloniaProperty.Register<SubtitleTimeline, double>(nameof(ViewSpan), 30d);

    public static readonly StyledProperty<double> PositionProperty =
        AvaloniaProperty.Register<SubtitleTimeline, double>(nameof(Position));

    public IReadOnlyList<TimelineCue>? Cues
    {
        get => GetValue(CuesProperty);
        set => SetValue(CuesProperty, value);
    }

    public double Duration
    {
        get => GetValue(DurationProperty);
        set => SetValue(DurationProperty, value);
    }

    public double ViewStart
    {
        get => GetValue(ViewStartProperty);
        set => SetValue(ViewStartProperty, value);
    }

    public double ViewSpan
    {
        get => GetValue(ViewSpanProperty);
        set => SetValue(ViewSpanProperty, value);
    }

    public double Position
    {
        get => GetValue(PositionProperty);
        set => SetValue(PositionProperty, value);
    }

    public static readonly StyledProperty<bool> IsSnapEnabledProperty =
        AvaloniaProperty.Register<SubtitleTimeline, bool>(nameof(IsSnapEnabled), true);

    public static readonly StyledProperty<double> FrameSecondsProperty =
        AvaloniaProperty.Register<SubtitleTimeline, double>(nameof(FrameSeconds), 1 / 25d);

    /// <summary>拖拽时是否吸附到相邻字幕边界（U17，界面上可开关）。</summary>
    public bool IsSnapEnabled
    {
        get => GetValue(IsSnapEnabledProperty);
        set => SetValue(IsSnapEnabledProperty, value);
    }

    /// <summary>键盘微调的「一帧」时长（秒）。编辑器只有音频预览，取 25fps 的固定网格。</summary>
    public double FrameSeconds
    {
        get => GetValue(FrameSecondsProperty);
        set => SetValue(FrameSecondsProperty, value);
    }

    /// <summary>请求把播放头移到指定秒数（点击/拖拽空白处）。</summary>
    public event EventHandler<double>? SeekRequested;

    public event EventHandler<string>? CueSelected;

    public event EventHandler<TimelineCueAdjustment>? CueAdjusted;

    /// <summary>拖动字幕块结束（参数为块的 Id），用于提交时长重算。</summary>
    public event EventHandler<string>? CueDragCompleted;

    /// <summary>开始在空白轨道上擦洗定位（按下）。</summary>
    public event EventHandler? ScrubStarted;

    /// <summary>结束擦洗定位（松开或失去捕获）。</summary>
    public event EventHandler? ScrubCompleted;

    public event EventHandler<TimelineZoomRequest>? ZoomRequested;

    /// <summary>Shift+滚轮平移：参数为要平移的秒数（正数向后）。</summary>
    public event EventHandler<double>? PanRequested;

    /// <summary>键盘微调选中的字幕块（U17）。</summary>
    public event EventHandler<TimelineCueNudge>? CueNudgeRequested;

    /// <summary>Ctrl+Z / Ctrl+Y（U17）：撤销、重做时间调整。</summary>
    public event EventHandler? UndoRequested;

    public event EventHandler? RedoRequested;

    public override void Render(DrawingContext context)
    {
        var width = Bounds.Width;
        var height = Bounds.Height;
        if (width <= 0 || height <= 0)
        {
            return;
        }

        // 自绘控件的命中测试基于“实际绘制的像素”：先铺一层透明底，
        // 否则刻度轴横条上时间码与小竖杠之间的空白处收不到指针事件，点击无法定位播放头。
        context.DrawRectangle(Brushes.Transparent, null, new Rect(0, 0, width, height));

        var scrollTop = height - ScrollbarHeight;
        var trackTop = RulerBandHeight;
        var trackHeight = Math.Max(0, scrollTop - ScrollbarGap - trackTop);
        if (trackHeight <= 4)
        {
            return;
        }

        context.DrawRectangle(_trackBrush, null,
            new RoundedRect(new Rect(0, trackTop, width, trackHeight), 8));

        DrawRuler(context, width);

        if (Cues is { Count: > 0 } cues)
        {
            foreach (var cue in cues)
            {
                DrawCue(context, cue, width, trackTop, trackHeight);
            }
        }

        DrawPlayhead(context, width, trackTop + trackHeight);
        DrawScrollbar(context, width, scrollTop);
    }

    private void DrawRuler(DrawingContext context, double width)
    {
        var span = Math.Max(0.001, ViewSpan);
        // 取「仍能铺满 RulerTickCount 格的最大步长」：步长越小刻度越密，同时避免标签挤在一起。
        var step = Steps.LastOrDefault(value => span / value >= RulerTickCount, Steps[0]);
        var start = ViewStart;
        var end = ViewStart + span;
        var first = Math.Ceiling(start / step - 1e-9);

        for (var i = first;; i++)
        {
            var time = i * step;
            if (time > end + 1e-9)
            {
                break;
            }

            var x = (time - start) / span * width;
            context.DrawRectangle(_edgeBrush, null, new Rect(x, RulerHeight - 4, 1, 4));

            using var layout = new TextLayout(FormatTick(time, step), MonoFace, 10, RulerBrush);
            layout.Draw(context, new Point(Math.Clamp(x + 3, 0, Math.Max(0, width - layout.Width)), 1));
        }
    }

    private void DrawCue(DrawingContext context, TimelineCue cue, double width, double trackTop, double trackHeight)
    {
        var span = Math.Max(0.001, ViewSpan);
        var left = (cue.Start - ViewStart) / span * width;
        var right = (cue.End - ViewStart) / span * width;
        if (right < 0 || left > width)
        {
            return;
        }

        var blockWidth = Math.Max(4, right - left);
        var rect = new Rect(left, trackTop + BlockPadding, blockWidth,
            Math.Max(6, trackHeight - BlockPadding * 2));

        var radius = new CornerRadius(6);
        context.DrawRectangle(cue.IsSelected ? ActiveBlockBrush : BlockBrush, null,
            new RoundedRect(rect, radius));

        if (cue.IsSelected)
        {
            context.DrawRectangle(null, new Pen(BlockTextBrush, 1.5), new RoundedRect(rect, radius));
        }

        // 左右拖拽手柄：选中时高亮显示，悬停时淡显，提示可拖动改起止时间。
        var hovered = string.Equals(_hoverCueId, cue.Id, StringComparison.Ordinal);
        if ((cue.IsSelected || hovered) && rect.Width >= 14)
        {
            DrawHandles(context, rect, cue.IsSelected ? HandleBrush : HandleSoftBrush, cue.IsSelected);
        }

        if (rect.Width < 24)
        {
            return;
        }

        using (context.PushClip(new Rect(rect.X + 8, rect.Y, Math.Max(0, rect.Width - 16), rect.Height)))
        {
            using var layout = new TextLayout(Shorten(cue.Text), LabelFace, 11, BlockTextBrush);
            layout.Draw(context, new Point(rect.X + 8, rect.Y + (rect.Height - layout.Height) / 2));
        }
    }

    /// <summary>绘制块左右两侧的竖向手柄（中间一条实心竖线）。</summary>
    private static void DrawHandles(DrawingContext context, Rect rect, IBrush brush, bool emphasized)
    {
        var barHeight = rect.Height * (emphasized ? 0.54 : 0.42);
        var top = rect.Y + (rect.Height - barHeight) / 2;
        var barWidth = emphasized ? 2.5 : 2;

        context.DrawRectangle(brush, null,
            new RoundedRect(new Rect(rect.X + 3.5, top, barWidth, barHeight), barWidth / 2));
        context.DrawRectangle(brush, null,
            new RoundedRect(new Rect(rect.Right - 3.5 - barWidth, top, barWidth, barHeight), barWidth / 2));
    }

    private void DrawPlayhead(DrawingContext context, double width, double height)
    {
        var x = PlayheadX();
        if (x < -8 || x > width + 8)
        {
            return;
        }

        // 悬停/拖动时加粗并补一个圆点，提示播放头本身可以被抓住拖动。
        var emphasized = _hoverPlayhead || _scrubbing;
        var lineWidth = emphasized ? 2.5 : 2;
        var headHalf = emphasized ? 6 : 5;
        var headHeight = emphasized ? 9 : 7;

        context.DrawRectangle(PlayheadBrush, null, new Rect(x - lineWidth / 2, 0, lineWidth, height));

        var head = new StreamGeometry();
        using (var geometry = head.Open())
        {
            geometry.BeginFigure(new Point(x - headHalf, 0), true);
            geometry.LineTo(new Point(x + headHalf, 0));
            geometry.LineTo(new Point(x, headHeight));
            geometry.EndFigure(true);
        }

        context.DrawGeometry(PlayheadBrush, null, head);

        if (emphasized)
        {
            context.DrawEllipse(PlayheadBrush, null, new Point(x, height - 2), 4, 4);
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        var point = e.GetPosition(this);
        if (Bounds.Width <= 0)
        {
            return;
        }

        // 点一下就接管键盘（U17）：Ctrl/Shift/Alt+←/→ 的微调、Ctrl+Z 都以此为前提。
        Focus();

        if (point.Y >= Bounds.Height - ScrollbarHeight)
        {
            Cursor = _grabCursor;
            var (thumbX, thumbWidth) = GetScrollThumb(Bounds.Width);
            if (point.X >= thumbX && point.X <= thumbX + thumbWidth)
            {
                _scrollDragging = true;
                _scrollOriginX = point.X;
                Cursor = _grabbingCursor;
            }
            else
            {
                var span = Math.Max(0.001, ViewSpan);
                PanRequested?.Invoke(this, TimeAt(point.X) - span / 2 - ViewStart);
            }

            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        // 播放头优先于刻度轴与字幕块：它压在最上层，抓住后可直接拖动定位。
        // 放在刻度轴判定之前，保证抓播放头（含顶部三角头）时仍保留抓取光标。
        if (HitTestPlayhead(point))
        {
            // 按下即进入拖动态（Icon.HandGrab），不需要先移动。
            SetHoverPlayhead(true);
            StartScrub(e.Pointer, point.X, grabCursor: true);
            e.Handled = true;
            return;
        }

        // 刻度轴横条（时间码 + 小竖杠）：点哪跳哪，空白处同样生效；按住后可继续拖动定位。
        if (point.Y < RulerBandHeight)
        {
            StartScrub(e.Pointer, point.X);
            e.Handled = true;
            return;
        }

        if (HitTestCue(point) is { } hit)
        {
            CueSelected?.Invoke(this, hit.Id);
            _dragCue = hit;
            _dragOriginX = point.X;
            _dragStart = hit.Start;
            _dragEnd = hit.End;
            var span = Math.Max(0.001, ViewSpan);
            var left = (hit.Start - ViewStart) / span * Bounds.Width;
            var right = (hit.End - ViewStart) / span * Bounds.Width;
            var edge = Math.Min(HandleWidth, Math.Max(4, (right - left) / 3));
            _dragMode = point.X - left <= edge ? 1 : right - point.X <= edge ? 2 : 0;
            Cursor = _dragMode == 0 ? _grabbingCursor : ResizeCursor;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        // 轨道空白处按下＝直接定位播放头。
        StartScrub(e.Pointer, point.X);
        e.Handled = true;
    }

    /// <summary>
    /// 开始擦洗定位：捕获指针、通知视图暂停，并按 <paramref name="x"/> 立即跳转播放头。
    /// <paramref name="grabCursor"/> 为 <c>true</c> 时切换成抓取手形（仅抓住播放头时），刻度轴与轨道空白保持默认光标。
    /// </summary>
    private void StartScrub(IPointer pointer, double x, bool grabCursor = false)
    {
        _scrubbing = true;

        if (grabCursor)
        {
            Cursor = _grabbingCursor;
        }
        pointer.Capture(this);
        ScrubStarted?.Invoke(this, EventArgs.Empty);
        SeekRequested?.Invoke(this, TimeAt(Math.Clamp(x, 0, Bounds.Width)));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        var width = Bounds.Width;
        if (width <= 0)
        {
            return;
        }

        var point = e.GetPosition(this);
        var span = Math.Max(0.001, ViewSpan);

        if (_scrollDragging)
        {
            var step = (point.X - _scrollOriginX) / width * Math.Max(0.001, Duration);
            _scrollOriginX = point.X;

            if (Math.Abs(step) > 1e-6)
            {
                PanRequested?.Invoke(this, step);
            }

            return;
        }

        if (_scrubbing)
        {
            SeekRequested?.Invoke(this, TimeAt(point.X));
            return;
        }

        if (_dragCue is not { } cue)
        {
            UpdateHover(point);
            return;
        }

        var delta = (point.X - _dragOriginX) / width * span;
        var length = _dragEnd - _dragStart;
        var start = _dragStart;
        var end = _dragEnd;

        switch (_dragMode)
        {
            case 1:
                start = Math.Max(0, _dragStart + delta);
                start = Math.Min(start, end - 0.1);
                break;
            case 2:
                end = Math.Max(start + 0.1, _dragEnd + delta);
                break;
            default:
                start = Math.Max(0, _dragStart + delta);
                end = start + length;
                break;
        }

        if (IsSnapEnabled)
        {
            (start, end) = SnapTimes(cue, _dragMode, start, end);
        }

        CueAdjusted?.Invoke(this, new TimelineCueAdjustment(cue.Id, _dragMode, start, end));
    }

    /// <summary>
    /// 拖拽吸附（U17）：把正在拖的端点拉到相邻字幕边界或播放头上。
    /// 整体移动时比较「贴起点」与「贴终点」两个方案，取位移更小的那个，避免块在吸附点之间来回跳。
    /// </summary>
    private (double Start, double End) SnapTimes(TimelineCue cue, int mode, double start, double end)
    {
        if (Cues is not { Count: > 0 } cues || Bounds.Width <= 0)
        {
            return (start, end);
        }

        var tolerance = SnapPixels / Bounds.Width * Math.Max(0.001, ViewSpan);
        var targets = new List<double>(cues.Count * 2 + 1);

        foreach (var other in cues)
        {
            if (string.Equals(other.Id, cue.Id, StringComparison.Ordinal))
            {
                continue;
            }

            targets.Add(other.Start);
            targets.Add(other.End);
        }

        targets.Add(Position);

        switch (mode)
        {
            case 1:
                start = Snap(start, targets, tolerance);
                break;
            case 2:
                end = Snap(end, targets, tolerance);
                break;
            default:
                var (snapStart, startShift) = SnapWithShift(start, targets, tolerance);
                var (snapEnd, endShift) = SnapWithShift(end, targets, tolerance);
                var absStart = Math.Abs(startShift);
                var absEnd = Math.Abs(endShift);

                if (absStart > 0 && (absEnd <= 0 || absStart <= absEnd))
                {
                    end = snapStart + (end - start);
                    start = snapStart;
                }
                else if (absEnd > 0)
                {
                    start = snapEnd - (end - start);
                    end = snapEnd;
                }

                break;
        }

        if (start < 0)
        {
            end -= start;
            start = 0;
        }

        return (start, Math.Max(start + 0.1, end));
    }

    private static double Snap(double time, List<double> targets, double tolerance)
    {
        var (value, _) = SnapWithShift(time, targets, tolerance);
        return value;
    }

    /// <summary>返回吸附后的时间与位移量（位移为 0 表示没吸上）。</summary>
    private static (double Value, double Shift) SnapWithShift(double time, List<double> targets, double tolerance)
    {
        var best = time;
        var bestDistance = tolerance;

        foreach (var target in targets)
        {
            var distance = Math.Abs(target - time);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = target;
            }
        }

        return (best, best - time);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);

        if (_dragCue is null && !_scrubbing && !_scrollDragging)
        {
            SetHoverCue(null);
            SetHoverPlayhead(false);
            Cursor = CrossCursor;
        }
    }

    /// <summary>
    /// 键盘微调（U17）：不拖鼠标也能对轴。
    /// <c>Ctrl+←/→</c> 整体 ±1 帧、<c>Shift+←/→</c> 整体 ±10 帧、
    /// <c>Alt+←/→</c> 只改起点、<c>Ctrl+Alt+←/→</c> 只改终点；<c>Ctrl+Z</c> / <c>Ctrl+Y</c> 撤销重做。
    /// </summary>
    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled)
        {
            return;
        }

        var control = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        if (control && !alt && e.Key is Key.Z or Key.Y)
        {
            // Ctrl+Shift+Z 也当重做：与多数编辑器一致。
            if (e.Key == Key.Y || shift)
            {
                RedoRequested?.Invoke(this, EventArgs.Empty);
            }
            else
            {
                UndoRequested?.Invoke(this, EventArgs.Empty);
            }

            e.Handled = true;
            return;
        }

        if (e.Key is not (Key.Left or Key.Right) || Cues is not { Count: > 0 } cues)
        {
            return;
        }

        var direction = e.Key == Key.Right ? 1 : -1;
        var frame = FrameSeconds > 0 ? FrameSeconds : 1 / 25d;
        int mode;
        double delta;

        if (alt)
        {
            mode = control ? 2 : 1;
            delta = direction * frame;
        }
        else if (control)
        {
            mode = 0;
            delta = direction * frame;
        }
        else if (shift)
        {
            mode = 0;
            delta = direction * frame * 10;
        }
        else
        {
            return;
        }

        var selected = cues.FirstOrDefault(cue => cue.IsSelected);
        if (string.IsNullOrEmpty(selected.Id))
        {
            return;
        }

        CueNudgeRequested?.Invoke(this, new TimelineCueNudge(selected.Id, mode, delta));
        e.Handled = true;
    }

    /// <summary>更新悬停块与光标：播放头/块中央为 Icon.HandLeft（可抓取），块两侧为左右调整光标。</summary>
    private void UpdateHover(Point point)
    {
        var onScrollbar = point.Y >= Bounds.Height - ScrollbarHeight;
        // 播放头贯穿刻度轴，顶部三角头也落在横条内，所以这里不按 RulerBandHeight 截断。
        var onPlayhead = !onScrollbar && HitTestPlayhead(point);
        var hit = !onScrollbar && !onPlayhead && point.Y >= RulerBandHeight ? HitTestCue(point) : null;

        SetHoverCue(hit?.Id);
        SetHoverPlayhead(onPlayhead);

        if (hit is { } cue)
        {
            Cursor = IsOnEdge(point, cue) ? ResizeCursor : _grabCursor;
        }
        else if (onPlayhead || onScrollbar)
        {
            Cursor = _grabCursor;
        }
        else
        {
            // 刻度轴横条只是「点哪跳哪」，不显示手形，保持系统默认光标；
            // 轨道空白处仍用十字，提示这里可以点击定位。
            Cursor = point.Y < RulerBandHeight ? null : CrossCursor;
        }
    }

    /// <summary>播放头命中区（±6px），比视觉线宽更宽容，便于抓取。</summary>
    private bool HitTestPlayhead(Point point) =>
        Math.Abs(point.X - PlayheadX()) <= 6;

    private double PlayheadX()
    {
        var width = Bounds.Width;
        var span = Math.Max(0.001, ViewSpan);
        return (Position - ViewStart) / span * width;
    }

    private void SetHoverPlayhead(bool hovered)
    {
        if (_hoverPlayhead == hovered)
        {
            return;
        }

        _hoverPlayhead = hovered;
        InvalidateVisual();
    }

    private void SetHoverCue(string? id)
    {
        if (string.Equals(_hoverCueId, id, StringComparison.Ordinal))
        {
            return;
        }

        _hoverCueId = id;
        InvalidateVisual();
    }

    private bool IsOnEdge(Point point, TimelineCue cue)
    {
        var span = Math.Max(0.001, ViewSpan);
        var left = (cue.Start - ViewStart) / span * Bounds.Width;
        var right = (cue.End - ViewStart) / span * Bounds.Width;
        var edge = Math.Min(HandleWidth, Math.Max(4, (right - left) / 3));
        return point.X - left <= edge || right - point.X <= edge;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);

        var wasScrubbing = _scrubbing;
        _scrubbing = false;
        _scrollDragging = false;
        var dragged = _dragCue;
        _dragCue = null;
        e.Pointer.Capture(null);

        if (dragged is { } cue)
        {
            CueDragCompleted?.Invoke(this, cue.Id);
        }

        if (wasScrubbing)
        {
            ScrubCompleted?.Invoke(this, EventArgs.Empty);
        }

        UpdateHover(e.GetPosition(this));
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);

        var wasScrubbing = _scrubbing;
        _scrubbing = false;
        _scrollDragging = false;
        var dragged = _dragCue;
        _dragCue = null;
        Cursor = CrossCursor;
        SetHoverPlayhead(false);

        if (dragged is { } cue)
        {
            CueDragCompleted?.Invoke(this, cue.Id);
        }

        if (wasScrubbing)
        {
            ScrubCompleted?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);

        if (Bounds.Width <= 0)
        {
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            var fraction = Math.Abs(e.Delta.Y) > 0.001 ? e.Delta.Y : e.Delta.X;
            PanRequested?.Invoke(this, fraction * ViewSpan * 0.12);
        }
        else
        {
            var factor = Math.Pow(1.25, e.Delta.Y == 0 ? e.Delta.X : e.Delta.Y);
            ZoomRequested?.Invoke(this, new TimelineZoomRequest(factor, TimeAt(e.GetPosition(this).X)));
        }

        e.Handled = true;
    }

    /// <summary>底部时间窗滚动条：总时长中当前可见区间的比例与位置。</summary>
    private void DrawScrollbar(DrawingContext context, double width, double top)
    {
        var (thumbX, thumbWidth) = GetScrollThumb(width);

        context.DrawRectangle(_scrollTrackBrush, null,
            new RoundedRect(new Rect(0, top, width, ScrollbarHeight), ScrollbarHeight / 2));
        context.DrawRectangle(_scrollThumbBrush, null,
            new RoundedRect(new Rect(thumbX, top, thumbWidth, ScrollbarHeight), ScrollbarHeight / 2));
    }

    private (double X, double Width) GetScrollThumb(double width)
    {
        var duration = Math.Max(0.001, Duration);
        var span = Math.Clamp(ViewSpan, 0.001, duration);
        var thumbWidth = Math.Min(width, Math.Max(16, width * span / duration));
        var x = Math.Clamp(width * ViewStart / duration, 0, Math.Max(0, width - thumbWidth));
        return (x, thumbWidth);
    }

    /// <summary>把控件 x 坐标换算成时间（秒）。</summary>
    public double TimeAt(double x)
    {
        var width = Bounds.Width;
        if (width <= 0)
        {
            return ViewStart;
        }

        var ratio = Math.Clamp(x / width, 0, 1);
        return ViewStart + ratio * ViewSpan;
    }

    private TimelineCue? HitTestCue(Point point)
    {
        if (Cues is not { Count: > 0 } cues)
        {
            return null;
        }

        // 只命中字幕块实际绘制的竖向区间：刻度轴横条与块下留白都算“空白处”，点它应定位播放头。
        var trackTop = RulerBandHeight;
        var trackHeight = Math.Max(0, Bounds.Height - ScrollbarHeight - ScrollbarGap - trackTop);
        if (point.Y < trackTop + BlockPadding || point.Y > trackTop + trackHeight - BlockPadding)
        {
            return null;
        }

        var span = Math.Max(0.001, ViewSpan);
        var width = Bounds.Width;

        for (var i = cues.Count - 1; i >= 0; i--)
        {
            var cue = cues[i];
            var left = (cue.Start - ViewStart) / span * width;
            var right = (cue.End - ViewStart) / span * width;
            if (point.X >= left - 2 && point.X <= Math.Max(right, left + 4) + 2)
            {
                return cue;
            }
        }

        return null;
    }

    /// <summary>
    /// 用图标几何渲染一张手形光标（16 逻辑像素，按墨迹范围等比居中，白底深边）。
    /// <paramref name="scaling"/> 为当前渲染缩放：位图按物理像素放大、DPI 同比设置，
    /// 但绘制坐标系是 DIP（仍为 16 逻辑像素），拟合与居中必须按逻辑尺寸算。
    /// <paramref name="hotspot"/> 与 <paramref name="padding"/> 都以这 16 逻辑像素为基准。
    /// 资源或渲染不可用时退回系统手形。
    /// </summary>
    private static Cursor CreateIconCursor(string resourceKey, PixelPoint hotspot, double padding, double scaling)
    {
        // 位图像素数 = 16×scaling、DPI = 96×scaling，系统按「16 逻辑像素」显示，各缩放下视觉大小一致。
        // 注意 RenderTargetBitmap.CreateDrawingContext() 的坐标是 DIP（16 见方），不是位图像素：
        // 用 pixelSize 去算缩放会让内容在高分屏上按物理像素溢出，被位图边界裁掉（2x 下只剩四分之一）。
        const double logicalSize = 16;
        const double outlineWidth = 1.1;
        var ratio = scaling > 0 ? scaling : 1d;

        try
        {
            if (Application.Current is not { } app
                || !app.TryFindResource(resourceKey, out var resource)
                || resource is not Geometry geometry)
            {
                return HandCursor;
            }

            var bounds = geometry.Bounds;
            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                return HandCursor;
            }

            var pixelSize = Math.Max(8, (int)Math.Round(logicalSize * ratio));
            var scale = Math.Min((logicalSize - padding * 2) / bounds.Width,
                (logicalSize - padding * 2) / bounds.Height);
            var offsetX = (logicalSize - bounds.Width * scale) / 2 - bounds.X * scale;
            var offsetY = (logicalSize - bounds.Height * scale) / 2 - bounds.Y * scale;

            // 光标为进程级单例，位图随光标一直存活，不释放。
            var bitmap = new RenderTargetBitmap(new PixelSize(pixelSize, pixelSize),
                new Vector(96 * ratio, 96 * ratio));

            using (var context = bitmap.CreateDrawingContext())
            {
                var transform = Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(offsetX, offsetY);
                using (context.PushTransform(transform))
                {
                    // 笔宽按逻辑单位给：DPI 缩放后是 1.1×scaling 物理像素，
                    // 与同尺寸的其他 16px 光标描边粗细一致。
                    context.DrawGeometry(null, new Pen(GrabOutlineBrush, outlineWidth / scale), geometry);
                    context.DrawGeometry(GrabFillBrush, null, geometry);
                }
            }

            // 热点坐标是位图像素，同样要乘缩放。
            var scaledHotspot = new PixelPoint(
                (int)Math.Round(hotspot.X * ratio),
                (int)Math.Round(hotspot.Y * ratio));

            return new Cursor(bitmap, scaledHotspot);
        }
        catch (Exception ex) when (ex is InvalidOperationException or NotSupportedException
                                       or ArgumentException or IOException)
        {
            return HandCursor;
        }
    }

    private static string Shorten(string text)
    {
        var line = text.Replace('\n', ' ').Trim();
        return line.Length <= 60 ? line : line[..60] + "…";
    }

    private static string FormatTick(double time, double step)
    {
        if (time < 0)
        {
            time = 0;
        }

        if (step < 1)
        {
            var minutes = Math.Floor(time / 60);
            var seconds = time - minutes * 60;
            var decimals = step < 0.1 ? 2 : 1;
            return string.Create(CultureInfo.InvariantCulture,
                $"{minutes:0}:{seconds.ToString($"F{decimals}", CultureInfo.InvariantCulture).PadLeft(decimals + 2, '0')}");
        }

        var totalMinutes = (int)Math.Floor(time / 60);
        var rest = (int)Math.Floor(time % 60);
        return string.Create(CultureInfo.InvariantCulture, $"{totalMinutes}:{rest:00}");
    }
}
