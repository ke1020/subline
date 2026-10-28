using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Ai.Speech;
using Subline.Ai.Subtitles;
using Subline.Controls;
using Subline.Core;
using Subline.Localization;
using Subline.Services;

namespace Subline.ViewModels;

/// <summary>字幕编辑器中的单条字幕（时间以文本编辑，保存时再解析/校验）。</summary>
public sealed partial class SubtitleCueItemViewModel : ObservableObject
{
    private readonly Action _dirty;
    private readonly Action<SubtitleCueItemViewModel> _remove;
    private readonly Action<double> _seek;
    private bool _applyingTimes;

    public SubtitleCueItemViewModel(
        int id,
        SubtitleCue cue,
        Action dirty,
        Action<SubtitleCueItemViewModel> remove,
        Action<double> seek)
    {
        Id = id;
        _dirty = dirty;
        _remove = remove;
        _seek = seek;
        _startText = SubtitleTimeText.Format(cue.Start);
        _endText = SubtitleTimeText.Format(cue.End);
        _text = cue.Text;
        Start = cue.Start;
        End = cue.End;
        HasValidTimes = cue.End > cue.Start;
    }

    public int Id { get; }

    [ObservableProperty]
    private int _index;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeRangeText))]
    private string _startText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TimeRangeText))]
    private string _endText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewText))]
    private string _text;

    [ObservableProperty]
    private bool _hasValidTimes = true;

    public TimeSpan Start { get; private set; }

    public TimeSpan End { get; private set; }

    /// <summary>列表里显示的时间段。</summary>
    public string TimeRangeText => $"{SubtitleTimeText.Format(Start)} → {SubtitleTimeText.Format(End)}";

    /// <summary>列表里显示的单行文本预览。</summary>
    public string PreviewText => Text.Replace('\n', ' ').Trim();

    public TimeSpan Duration => End > Start ? End - Start : TimeSpan.Zero;

    /// <summary>时间轴拖拽后回写起止时间（秒），同步刷新文本输入框。</summary>
    public void SetTimes(double startSeconds, double endSeconds)
    {
        var start = Math.Max(0, startSeconds);
        var end = Math.Max(start + 0.1, endSeconds);

        Start = TimeSpan.FromSeconds(start);
        End = TimeSpan.FromSeconds(end);

        _applyingTimes = true;
        try
        {
            StartText = SubtitleTimeText.Format(Start);
            EndText = SubtitleTimeText.Format(End);
        }
        finally
        {
            _applyingTimes = false;
        }

        HasValidTimes = true;
        OnPropertyChanged(nameof(Duration));
        _dirty();
    }

    partial void OnStartTextChanged(string value) => ParseTimes();

    partial void OnEndTextChanged(string value) => ParseTimes();

    partial void OnTextChanged(string value) => _dirty();

    [RelayCommand]
    private void Seek() => _seek(Start.TotalSeconds);

    [RelayCommand]
    private void Delete() => _remove(this);

    private void ParseTimes()
    {
        if (_applyingTimes)
        {
            return;
        }

        var hasStart = SubtitleTimeText.TryParse(StartText, out var start);
        var hasEnd = SubtitleTimeText.TryParse(EndText, out var end);

        if (hasStart)
        {
            Start = start;
        }

        if (hasEnd)
        {
            End = end;
        }

        HasValidTimes = hasStart && hasEnd && End > Start;
        OnPropertyChanged(nameof(Duration));
        _dirty();
    }
}

/// <summary>字幕时间文本的解析与格式化（<c>hh:mm:ss.mmm</c>，兼容逗号分隔毫秒）。</summary>
internal static class SubtitleTimeText
{
    private static readonly string[] Formats =
    {
        @"hh\:mm\:ss\.fff",
        @"h\:mm\:ss\.fff",
        @"hh\:mm\:ss\.ff",
        @"mm\:ss\.fff"
    };

    public static string Format(TimeSpan value)
    {
        if (value < TimeSpan.Zero)
        {
            value = TimeSpan.Zero;
        }

        // TimeSpan 的 fff 是截断：1.64s 内部存成 1.6399999s，直接格式化会显示成 .639。
        // 先对齐到整毫秒，界面显示和保存出来的时间才是同一个值。
        var milliseconds = (long)Math.Round(value.TotalMilliseconds, MidpointRounding.AwayFromZero);
        return TimeSpan.FromMilliseconds(milliseconds).ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);
    }

    public static string Format(double seconds) =>
        Format(TimeSpan.FromSeconds(Math.Max(0, seconds)));

    public static bool TryParse(string? text, out TimeSpan value)
    {
        value = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var normalized = text.Trim().Replace(',', '.');
        return TimeSpan.TryParseExact(normalized, Formats, CultureInfo.InvariantCulture, out value)
               || TimeSpan.TryParse(normalized, CultureInfo.InvariantCulture, out value);
    }
}

/// <summary>播放速度选项。</summary>
public sealed record SpeedOption(double Rate, string Label);

/// <summary>字幕编辑器窗口的视图模型：读取 / 编辑 / 保存 SRT · ASS · VTT，并驱动时间轴。</summary>
public sealed partial class SubtitleEditorViewModel : ObservableObject, IDisposable
{
    /// <summary>时间轴最大放大倍数（可见区间最小为总时长 / 该值）。</summary>
    private const double MaxZoom = 80;

    /// <summary>字幕列表列宽的默认值与可用区间（像素，U16）。</summary>
    private const double DefaultCuePanelWidth = 400;
    private const double MinCuePanelWidth = 300;
    private const double MaxCuePanelWidth = 720;

    /// <summary>时间轴画布高度的默认值与可用区间（像素，U16）。</summary>
    private const double DefaultTimelineHeight = 118;
    private const double MinTimelineHeight = 72;
    private const double MaxTimelineHeight = 320;

    /// <summary>
    /// 时间轴除画布以外的固定开销（工具条 24 + 行距 4 + 边框上下内边距 18 + 下外边距 12）。
    /// 行高 = 画布高度 + 该值，分隔条拖出来的行高换算回画布高度时同样减掉它。
    /// </summary>
    private const double TimelineChromeHeight = 58;

    /// <summary>编辑历史的撤销深度上限（时间调整 / 删除 / 插入共用一条栈）。</summary>
    private const int MaxUndoDepth = 60;

    /// <summary>两条分隔条的统一厚度：横竖一致，同时就是分栏间距（左右沿用原来的 12px）。</summary>
    public const double SplitterThickness = 12;

    private readonly IDialogService _dialogs;
    private readonly Localizer _localizer;
    private readonly ISettingsStore _settings;
    private readonly IAudioPlaybackFactory _audioFactory;

    /// <summary>
    /// 编辑历史（U17 / U25）。存的是整份字幕表快照而非单条时间：删除、插入属于结构性变化，
    /// 只记时间的话撤销时集合里已经没有这一条，等于什么都没恢复。
    /// </summary>
    private readonly List<EditorSnapshot> _undoStack = new();

    private readonly List<EditorSnapshot> _redoStack = new();

    private IAudioPlayback? _audio;
    private int _nextCueId = 1;
    private bool _syncingZoom;
    private bool _draggingOnTimeline;
    private bool _resumeAfterScrub;
    private bool _restoringTimes;
    private double _cuePanelWidth = DefaultCuePanelWidth;
    private double _timelineHeight = DefaultTimelineHeight;

    public SubtitleEditorViewModel(
        IDialogService dialogs,
        Localizer localizer,
        ISettingsStore settings,
        IAudioPlaybackFactory audioFactory)
    {
        _dialogs = dialogs;
        _localizer = localizer;
        _settings = settings;
        _audioFactory = audioFactory;
        _selectedSpeed = SpeedOptions[2];

        // 上一次的分栏尺寸 / 时间轴状态（U16 / U17）：0 视为「没设置过」，用默认值。
        var current = settings.Current;
        _cuePanelWidth = Math.Clamp(
            current.SubtitleEditorCueWidthPx > 0 ? current.SubtitleEditorCueWidthPx : DefaultCuePanelWidth,
            MinCuePanelWidth,
            MaxCuePanelWidth);
        _timelineHeight = Math.Clamp(
            current.SubtitleEditorTimelineHeightPx > 0
                ? current.SubtitleEditorTimelineHeightPx
                : DefaultTimelineHeight,
            MinTimelineHeight,
            MaxTimelineHeight);
        _isTimelineCollapsed = current.SubtitleEditorTimelineCollapsed;
        _isSnapEnabled = current.SubtitleEditorSnapEnabled;
    }

    public ObservableCollection<SubtitleCueItemViewModel> Cues { get; } = new();

    public IReadOnlyList<SpeedOption> SpeedOptions { get; } = new[]
    {
        new SpeedOption(0.5, "0.5×"),
        new SpeedOption(0.75, "0.75×"),
        new SpeedOption(1, "1×"),
        new SpeedOption(1.25, "1.25×"),
        new SpeedOption(1.5, "1.5×"),
        new SpeedOption(2, "2×")
    };

    [ObservableProperty]
    private string _filePath = string.Empty;

    [ObservableProperty]
    private string _fileName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    [NotifyCanExecuteChangedFor(nameof(DeleteSelectedCueCommand))]
    private SubtitleCueItemViewModel? _selectedCue;

    [ObservableProperty]
    private bool _isDirty;

    /// <summary>读取 / 保存失败时的提示文本（界面仅在出错时显示）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    /// <summary>是否已有字幕。保存类命令以此作为 CanExecute：快捷键（Ctrl+S 等）会绕过按钮的
    /// IsEnabled 门禁，没有字幕时不应该弹出「另存为」对话框或报「无字幕可保存」。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    [NotifyCanExecuteChangedFor(nameof(ReloadCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    [NotifyCanExecuteChangedFor(nameof(SaveAsCommand))]
    private bool _hasCues;

    /// <summary>时间轴上渲染的字幕块快照。</summary>
    [ObservableProperty]
    private IReadOnlyList<TimelineCue>? _timelineCues;

    /// <summary>播放头位置（秒）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionText))]
    [NotifyPropertyChangedFor(nameof(CurrentSubtitleText))]
    [NotifyPropertyChangedFor(nameof(HasPreviewText))]
    private double _position;

    /// <summary>时间轴总时长（秒）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PositionText))]
    private double _duration = 20;

    /// <summary>时间轴可见窗口起点（秒）。</summary>
    [ObservableProperty]
    private double _viewStart;

    /// <summary>时间轴可见窗口跨度（秒）。</summary>
    [ObservableProperty]
    private double _viewSpan = 20;

    /// <summary>缩放滑杆位置（0 = 适配全部，1 = 最大放大）。</summary>
    [ObservableProperty]
    private double _zoomPosition;

    [ObservableProperty]
    private bool _isPlaying;

    [ObservableProperty]
    private SpeedOption _selectedSpeed;

    /// <summary>媒体正在提取音频（视频文件先经 ffmpeg 转出音轨）。</summary>
    [ObservableProperty]
    private bool _isAudioLoading;

    /// <summary>是否已载入可播放的音频；为 false 时回退到静音预览（本地时钟推进）。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanChangeSpeed))]
    [NotifyPropertyChangedFor(nameof(IsAudioPlaceholderVisible))]
    [NotifyPropertyChangedFor(nameof(ShowEmptyState))]
    private bool _hasAudio;

    /// <summary>当前载入的媒体文件名（未载入时为空）。</summary>
    [ObservableProperty]
    private string _mediaName = string.Empty;

    /// <summary>时间轴是否收起（U16）：收起后整行高度归零，用播放控制条右侧的按钮展开。</summary>
    [ObservableProperty]
    private bool _isTimelineCollapsed;

    /// <summary>拖拽字幕块时是否吸附到相邻字幕边界（U17）。</summary>
    [ObservableProperty]
    private bool _isSnapEnabled;

    /// <summary>
    /// 字幕列表列宽（U16）。View 通过 <c>PixelsToGridLength</c> 双向绑定到列宽，
    /// 拖拽结束后由 View 调 <see cref="PersistLayout"/> 落盘。
    /// </summary>
    public double CuePanelWidth
    {
        get => _cuePanelWidth;
        set => SetProperty(ref _cuePanelWidth, Math.Clamp(value, MinCuePanelWidth, MaxCuePanelWidth));
    }

    /// <summary>时间轴画布高度（U16）。</summary>
    public double TimelineHeight
    {
        get => _timelineHeight;
        set
        {
            if (SetProperty(ref _timelineHeight, Math.Clamp(value, MinTimelineHeight, MaxTimelineHeight)))
            {
                OnPropertyChanged(nameof(TimelineRowHeight));
            }
        }
    }

    /// <summary>时间轴所在行的高度：收起时为 0（整块隐藏），否则是画布高度加上工具条与内边距。</summary>
    public double TimelineRowHeight
    {
        get => IsTimelineCollapsed ? 0 : _timelineHeight + TimelineChromeHeight;
        set
        {
            // 分隔条拖拽会回写行高，这里换算成画布高度再夹一次。
            if (!IsTimelineCollapsed)
            {
                TimelineHeight = value - TimelineChromeHeight;
            }
        }
    }

    public double TimelineRowMinHeight => IsTimelineCollapsed ? 0 : MinTimelineHeight + TimelineChromeHeight;

    public double TimelineRowMaxHeight => IsTimelineCollapsed ? 0 : MaxTimelineHeight + TimelineChromeHeight;

    public bool IsTimelineCanvasVisible => !IsTimelineCollapsed;

    /// <summary>变速目前只作用于静音预览，音频播放保持原速。</summary>
    public bool CanChangeSpeed => !HasAudio;

    /// <summary>已载入媒体时常驻显示「仅音频」占位：视频区域始终有内容，字幕叠在其上方。</summary>
    public bool IsAudioPlaceholderVisible => HasAudio;

    /// <summary>既没有字幕、也没有媒体时才显示引导空状态，避免与音频占位重叠。</summary>
    public bool ShowEmptyState => !HasCues && !HasAudio;

    public bool HasSelection => SelectedCue is not null;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);

    public int CueCount => Cues.Count;

    public string WindowTitle => string.IsNullOrEmpty(FileName)
        ? _localizer.Get("SubtitleEditor.Title")
        : $"{FileName}{(IsDirty ? " *" : string.Empty)} — {_localizer.Get("SubtitleEditor.Title")}";

    public string PositionText =>
        $"{SubtitleTimeText.Format(Position)} / {SubtitleTimeText.Format(Duration)}";

    /// <summary>当前播放位置上的字幕文本（预览用）。</summary>
    public string CurrentSubtitleText
    {
        get
        {
            if (Cues.Count == 0)
            {
                return string.Empty;
            }

            var builder = new StringBuilder();
            var time = Position;
            foreach (var cue in Cues)
            {
                if (cue.Text.Length == 0 || time < cue.Start.TotalSeconds || time >= cue.End.TotalSeconds)
                {
                    continue;
                }

                if (builder.Length > 0)
                {
                    builder.Append('\n');
                }

                builder.Append(cue.Text.Trim());
            }

            return builder.ToString();
        }
    }

    public bool HasPreviewText => CurrentSubtitleText.Length > 0;

    public string ZoomText => $"{EffectiveDuration / Math.Max(1e-6, ViewSpan):0.0}×";

    private double EffectiveDuration => Math.Max(1, Duration);

    private double MinSpan => Math.Min(EffectiveDuration, Math.Max(0.25, EffectiveDuration / MaxZoom));

    /// <summary>载入指定字幕文件并刷新列表。</summary>
    public async Task LoadAsync(string path)
    {
        try
        {
            var cues = await SubtitleDocumentReader.ReadAsync(path, CancellationToken.None)
                .ConfigureAwait(true);

            FilePath = path;
            FileName = Path.GetFileName(path);
            Cues.Clear();
            foreach (var cue in cues)
            {
                Cues.Add(CreateItem(cue));
            }

            // 换文件后旧的历史没有意义（条目的 Id 会重新编号）。
            _undoStack.Clear();
            _redoStack.Clear();
            NotifyHistory();

            Renumber();
            SelectedCue = Cues.FirstOrDefault();
            IsDirty = false;
            HasCues = Cues.Count > 0;
            ErrorMessage = null;
            Position = 0;
            RefreshTimeline();
            RecalculateDuration();
            ResetView();
            NotifyLayout();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            ErrorMessage = _localizer.Format("SubtitleEditor.LoadFailed", ex.Message);
        }
    }

    [RelayCommand]
    private async Task OpenAsync()
    {
        var files = await _dialogs.PickOpenFilesAsync(_localizer.Get("SubtitleEditor.OpenPickTitle"))
            .ConfigureAwait(true);
        if (files.Count > 0)
        {
            await LoadAsync(files[0]).ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(HasCues))]
    private async Task ReloadAsync()
    {
        if (!string.IsNullOrEmpty(FilePath))
        {
            await LoadAsync(FilePath).ConfigureAwait(true);
        }
    }

    [RelayCommand(CanExecute = nameof(HasCues))]
    private async Task SaveAsync()
    {
        if (string.IsNullOrEmpty(FilePath))
        {
            await SaveAsAsync().ConfigureAwait(true);
            return;
        }

        await WriteAsync(FilePath).ConfigureAwait(true);
    }

    /// <summary>另存为：按目标扩展名决定写出 SRT / ASS / VTT，成功后切换到新文件。</summary>
    [RelayCommand(CanExecute = nameof(HasCues))]
    private async Task SaveAsAsync()
    {
        var suggested = string.IsNullOrEmpty(FileName) ? "subtitle.srt" : FileName;
        var target = await _dialogs
            .PickSaveFileAsync(_localizer.Get("SubtitleEditor.SaveAsTitle"), suggested)
            .ConfigureAwait(true);

        if (string.IsNullOrEmpty(target))
        {
            return;
        }

        await WriteAsync(target).ConfigureAwait(true);
    }

    private async Task WriteAsync(string path)
    {
        try
        {
            var cues = BuildCues();
            if (cues.Count == 0)
            {
                ErrorMessage = _localizer.Get("SubtitleEditor.NoCuesToSave");
                return;
            }

            var format = ResolveFormat(path);
            var content = format switch
            {
                SubtitleFormat.Ass => SubtitleWriter.ToAss(cues,
                    Path.GetFileNameWithoutExtension(path), _settings.Current.SubtitleStyle),
                SubtitleFormat.Vtt => SubtitleWriter.ToVtt(cues),
                _ => SubtitleWriter.ToSrt(cues)
            };

            await File.WriteAllTextAsync(path, content, new UTF8Encoding(false)).ConfigureAwait(true);

            FilePath = path;
            FileName = Path.GetFileName(path);
            IsDirty = false;
            ErrorMessage = null;
            NotifyLayout();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            ErrorMessage = _localizer.Format("SubtitleEditor.SaveFailed", ex.Message);
        }
    }

    /// <summary>在播放头位置新建一条两秒字幕，并插到列表里对应的时间顺序位置上。</summary>
    [RelayCommand]
    private void AddCue()
    {
        var start = Math.Clamp(Position, 0, Math.Max(0, Duration - 0.2));
        var cue = new SubtitleCue(TimeSpan.FromSeconds(start),
            TimeSpan.FromSeconds(start + 2), string.Empty);

        // 插入同样是结构性变化：撤销要能把这条整个去掉。
        PushUndo();

        var item = CreateItem(cue);

        // 列表按开始时间排序：插到第一条比它晚的字幕之前，别让新条目永远沉到末尾。
        var index = 0;
        while (index < Cues.Count && Cues[index].Start <= item.Start)
        {
            index++;
        }

        Cues.Insert(index, item);
        SelectedCue = item;
        Renumber();
        OnCueEdited();
        EnsureVisible(start);
        NotifyLayout();
    }

    [RelayCommand]
    private void TogglePlay()
    {
        if (HasAudio && _audio is { IsLoaded: true })
        {
            if (IsPlaying)
            {
                _audio.Pause();
                IsPlaying = false;
                return;
            }

            if (Position >= Duration - 0.01)
            {
                Position = 0;
                ViewStart = 0;
                _audio.Seek(TimeSpan.Zero);
            }

            _audio.Play();
            IsPlaying = true;
            return;
        }

        if (!IsPlaying && Position >= Duration - 0.01)
        {
            Position = 0;
            ViewStart = 0;
        }

        IsPlaying = !IsPlaying;
    }

    /// <summary>选择并载入媒体文件（视频会先提取音轨）。</summary>
    [RelayCommand]
    private async Task OpenMediaAsync()
    {
        var path = await _dialogs
            .PickMediaAsync(_localizer.Get("SubtitleEditor.LoadMediaTitle"))
            .ConfigureAwait(true);

        if (!string.IsNullOrEmpty(path))
        {
            await LoadMediaAsync(path).ConfigureAwait(true);
        }
    }

    /// <summary>载入音视频：成功则用真实时长驱动时间轴，失败降级为静音预览。</summary>
    public async Task LoadMediaAsync(string mediaPath)
    {
        if (string.IsNullOrWhiteSpace(mediaPath))
        {
            return;
        }

        IsAudioLoading = true;
        MediaName = Path.GetFileName(mediaPath);

        if (!_audioFactory.IsSupported)
        {
            // 没有音频后端就不要假装能播：明确告诉用户「只能静音编辑」，字幕本身完全不受影响。
            IsAudioLoading = false;
            HasAudio = false;
            ErrorMessage = _localizer.Get("SubtitleEditor.AudioPlaybackUnsupported");
            return;
        }

        try
        {
            _audio ??= CreateAudio();
            var loaded = await _audio.LoadAsync(mediaPath).ConfigureAwait(true);
            HasAudio = loaded;

            if (!loaded)
            {
                ErrorMessage = _localizer.Format("SubtitleEditor.AudioLoadFailed", MediaName);
                return;
            }

            ErrorMessage = null;
            ApplyMediaDuration(_audio.Duration.TotalSeconds);
        }
        finally
        {
            IsAudioLoading = false;
        }
    }

    [RelayCommand]
    private void ZoomIn() => ApplySpan(ViewSpan / 1.6, ViewStart + ViewSpan / 2);

    [RelayCommand]
    private void ZoomOut() => ApplySpan(ViewSpan * 1.6, ViewStart + ViewSpan / 2);

    [RelayCommand]
    private void FitAll() => ResetView();

    /// <summary>
    /// 时间轴点击/拖拽定位。这里刻意不移动可视窗口：拖动时视图一旦跟着平移，
    /// 指针下的时间就会变化，播放头会跟不上鼠标。
    /// </summary>
    public void Seek(double seconds)
    {
        Position = Math.Clamp(seconds, 0, EffectiveDuration);

        if (HasAudio && _audio is not null)
        {
            _audio.Seek(TimeSpan.FromSeconds(Position));
        }
    }

    /// <summary>让播放头重新出现在可见窗口内（播放中由自动跟随接管，此处不做处理）。</summary>
    public void RevealPosition()
    {
        if (!IsPlaying)
        {
            EnsureVisible(Position);
        }
    }

    /// <summary>开始拖动进度条：暂停音频，避免边播边 seek 产生爆音。</summary>
    public void BeginScrub()
    {
        if (!HasAudio || _audio is not { IsLoaded: true } || !IsPlaying)
        {
            _resumeAfterScrub = false;
            return;
        }

        _resumeAfterScrub = true;
        _audio.Pause();
        IsPlaying = false;
    }

    /// <summary>结束拖动进度条：恢复到拖动前的播放状态，并把播放头带回可视范围。</summary>
    public void EndScrub()
    {
        if (!_resumeAfterScrub)
        {
            RevealPosition();
            return;
        }

        _resumeAfterScrub = false;
        _audio?.Play();
        IsPlaying = true;
    }

    /// <summary>播放推进（由视图计时器驱动，<paramref name="elapsedSeconds"/> 为真实经过时间）。</summary>
    public void Tick(double elapsedSeconds)
    {
        // 有音频时播放头由播放器回传位置驱动，不再用本地时钟推进。
        if (!IsPlaying || HasAudio)
        {
            return;
        }

        var next = Position + elapsedSeconds * Math.Max(0.05, SelectedSpeed.Rate);
        if (next >= Duration)
        {
            Position = Duration;
            IsPlaying = false;
            return;
        }

        Position = next;
        AutoFollow();
    }

    /// <summary>时间轴选中字幕块。</summary>
    public void SelectCue(string id)
    {
        if (FindCue(id) is { } item)
        {
            SelectedCue = item;
        }
    }

    /// <summary>时间轴拖动字幕块（<paramref name="mode"/> 0=移动 1=改开始 2=改结束）。</summary>
    public void AdjustCue(string id, int mode, double start, double end)
    {
        if (FindCue(id) is not { } item)
        {
            return;
        }

        // 一次拖拽只记一条历史：按下时拍一次快照，拖动过程中的每次位移都基于它。
        if (!_draggingOnTimeline)
        {
            PushUndo();
            _draggingOnTimeline = true;
        }

        // 拖动过程中不改总时长，否则可见区间会跟着变化导致块“跟不上”光标。
        item.SetTimes(start, end);
    }

    /// <summary>
    /// 键盘微调（U17）：<paramref name="mode"/> 0=整体移动，1=只改起点，2=只改终点。
    /// 每次按键记一条历史，方便不满意时连按 Ctrl+Z 退回去。
    /// </summary>
    public void NudgeCue(string id, int mode, double deltaSeconds)
    {
        if (FindCue(id) is not { } item || Math.Abs(deltaSeconds) < 1e-9)
        {
            return;
        }

        var start = item.Start.TotalSeconds;
        var end = item.End.TotalSeconds;
        var length = Math.Max(0.1, end - start);

        PushUndo();

        switch (mode)
        {
            case 1:
                start = Math.Clamp(start + deltaSeconds, 0, end - 0.1);
                break;
            case 2:
                end = Math.Max(start + 0.1, end + deltaSeconds);
                break;
            default:
                start = Math.Max(0, start + deltaSeconds);
                end = start + length;
                break;
        }

        item.SetTimes(start, end);
        SelectedCue = item;
        EnsureVisible(start);
    }

    /// <summary>时间轴拖动结束：此时再重算总时长，避免拖动过程中缩放跳动。</summary>
    public void CommitTimelineEdit()
    {
        if (!_draggingOnTimeline)
        {
            return;
        }

        _draggingOnTimeline = false;
        RecalculateDuration();
        RefreshTimeline();
    }

    /// <summary>滚轮缩放：<paramref name="factor"/> &gt; 1 表示放大，锚点时间保持不动。</summary>
    public void Zoom(double factor, double anchorSeconds)
    {
        if (factor <= 0)
        {
            return;
        }

        ApplySpan(ViewSpan / factor, anchorSeconds);
    }

    /// <summary>Shift+滚轮平移（正数向后）。</summary>
    public void Pan(double seconds)
    {
        ViewStart += seconds;
        ClampView();
        SyncZoom();
    }

    // ==================== U17 / U25：编辑历史（时间调整 · 删除 · 插入） ====================

    public bool CanUndo => _undoStack.Count > 0;

    public bool CanRedo => _redoStack.Count > 0;

    /// <summary>
    /// 一条字幕的完整快照。文本必须入栈，否则删掉的条目无法原样放回来；
    /// 但回写时只有「缺失的条目」才用快照文本重建，仍存在的条目只回写时间，
    /// 免得撤销一次拖动就把用户刚敲、尚未入栈的文本一起吃回去。
    /// </summary>
    private readonly record struct CueSnapshot(int Id, double Start, double End, string Text);

    /// <summary>整份字幕表 + 当次选中项，删除 / 插入靠它整体对齐。</summary>
    private readonly record struct EditorSnapshot(CueSnapshot[] Cues, int SelectedId);

    [RelayCommand(CanExecute = nameof(CanUndo))]
    private void Undo()
    {
        if (_undoStack.Count == 0)
        {
            return;
        }

        var index = _undoStack.Count - 1;
        var snapshot = _undoStack[index];
        _undoStack.RemoveAt(index);
        _redoStack.Add(CaptureSnapshot());
        ApplySnapshot(snapshot);
        NotifyHistory();
    }

    [RelayCommand(CanExecute = nameof(CanRedo))]
    private void Redo()
    {
        if (_redoStack.Count == 0)
        {
            return;
        }

        var index = _redoStack.Count - 1;
        var snapshot = _redoStack[index];
        _redoStack.RemoveAt(index);
        _undoStack.Add(CaptureSnapshot());
        ApplySnapshot(snapshot);
        NotifyHistory();
    }

    /// <summary>
    /// 分栏 / 时间轴尺寸与吸附开关落盘（U16 / U17）。
    /// 与主界面 <c>PersistLayout</c> 同一套路：拖拽结束由 View 调一次，避免拖动过程中反复写盘。
    /// </summary>
    public void PersistLayout()
    {
        var current = _settings.Current;
        if (Math.Abs(current.SubtitleEditorCueWidthPx - CuePanelWidth) < 0.5
            && Math.Abs(current.SubtitleEditorTimelineHeightPx - TimelineHeight) < 0.5
            && current.SubtitleEditorTimelineCollapsed == IsTimelineCollapsed
            && current.SubtitleEditorSnapEnabled == IsSnapEnabled)
        {
            return;
        }

        current.SubtitleEditorCueWidthPx = CuePanelWidth;
        current.SubtitleEditorTimelineHeightPx = TimelineHeight;
        current.SubtitleEditorTimelineCollapsed = IsTimelineCollapsed;
        current.SubtitleEditorSnapEnabled = IsSnapEnabled;
        _settings.Save();
    }

    /// <summary>时间轴展开 / 收起（U16）。</summary>
    [RelayCommand]
    private void ToggleTimeline()
    {
        IsTimelineCollapsed = !IsTimelineCollapsed;
        PersistLayout();
    }

    /// <summary>吸附开关（U17）。</summary>
    [RelayCommand]
    private void ToggleSnap()
    {
        IsSnapEnabled = !IsSnapEnabled;
        PersistLayout();
    }

    partial void OnIsTimelineCollapsedChanged(bool value)
    {
        OnPropertyChanged(nameof(TimelineRowHeight));
        OnPropertyChanged(nameof(TimelineRowMinHeight));
        OnPropertyChanged(nameof(TimelineRowMaxHeight));
        OnPropertyChanged(nameof(IsTimelineCanvasVisible));
    }

    private EditorSnapshot CaptureSnapshot()
    {
        var cues = new CueSnapshot[Cues.Count];
        for (var i = 0; i < Cues.Count; i++)
        {
            var item = Cues[i];
            cues[i] = new CueSnapshot(item.Id, item.Start.TotalSeconds, item.End.TotalSeconds, item.Text);
        }

        return new EditorSnapshot(cues, SelectedCue?.Id ?? 0);
    }

    private void PushUndo()
    {
        _undoStack.Add(CaptureSnapshot());
        if (_undoStack.Count > MaxUndoDepth)
        {
            _undoStack.RemoveAt(0);
        }

        // 新的调整作废「重做」分支。
        _redoStack.Clear();
        NotifyHistory();
    }

    /// <summary>
    /// 把列表整体对齐到快照：多出来的（撤销插入 / 重做删除）移除，缺的（撤销删除）按原 Id 与文本重建，
    /// 顺序与时间逐条回写。删除能撤销全靠这一步 —— 只回写时间的话集合里早已没有那一条。
    /// </summary>
    private void ApplySnapshot(EditorSnapshot snapshot)
    {
        _restoringTimes = true;
        try
        {
            // 1) 先摘掉快照之外的多余条目（从后往前，避免索引漂移）。
            for (var i = Cues.Count - 1; i >= 0; i--)
            {
                if (!ContainsCue(snapshot.Cues, Cues[i].Id))
                {
                    Cues.RemoveAt(i);
                }
            }

            // 2) 按快照顺序回写：缺的重建（沿用原 Id，时间轴与新快照才认得出同一条），
            //    有的只改时间并挪回原位。
            for (var i = 0; i < snapshot.Cues.Length; i++)
            {
                var want = snapshot.Cues[i];
                var item = Cues.FirstOrDefault(cue => cue.Id == want.Id);
                if (item is null)
                {
                    item = CreateItem(want.Id, new SubtitleCue(
                        TimeSpan.FromSeconds(want.Start),
                        TimeSpan.FromSeconds(want.End),
                        want.Text));
                    Cues.Insert(Math.Min(i, Cues.Count), item);
                }
                else
                {
                    var current = Cues.IndexOf(item);
                    if (current != i)
                    {
                        Cues.Move(current, i);
                    }

                    item.SetTimes(want.Start, want.End);
                }
            }

            // 3) 选中项尽量还原成快照里的那条（撤销删除后用户能直接看到恢复的条目）。
            var restored = snapshot.SelectedId > 0
                ? Cues.FirstOrDefault(cue => cue.Id == snapshot.SelectedId)
                : null;

            if (restored is not null)
            {
                SelectedCue = restored;
            }
            else if (SelectedCue is null || !Cues.Contains(SelectedCue))
            {
                SelectedCue = Cues.FirstOrDefault();
            }
        }
        finally
        {
            _restoringTimes = false;
        }

        Renumber();
        MarkDirty();
        RecalculateDuration();
        RefreshTimeline();
        NotifyLayout();
    }

    private static bool ContainsCue(CueSnapshot[] cues, int id)
    {
        foreach (var cue in cues)
        {
            if (cue.Id == id)
            {
                return true;
            }
        }

        return false;
    }

    private void NotifyHistory()
    {
        UndoCommand.NotifyCanExecuteChanged();
        RedoCommand.NotifyCanExecuteChanged();
    }

    /// <summary>释放播放器（窗口关闭时由视图调用）。</summary>
    public void Dispose()
    {
        if (_audio is null)
        {
            return;
        }

        _audio.PositionChanged -= OnAudioPositionChanged;
        _audio.PlaybackEnded -= OnAudioEnded;
        _audio.Dispose();
        _audio = null;
    }

    private IAudioPlayback CreateAudio()
    {
        var audio = _audioFactory.Create();
        audio.PositionChanged += OnAudioPositionChanged;
        audio.PlaybackEnded += OnAudioEnded;
        return audio;
    }

    private void OnAudioPositionChanged(object? sender, TimeSpan position)
    {
        if (!IsPlaying)
        {
            return;
        }

        var seconds = position.TotalSeconds;
        if (Math.Abs(seconds - Position) < 0.001)
        {
            return;
        }

        Position = Math.Clamp(seconds, 0, EffectiveDuration);
        AutoFollow();
    }

    private void OnAudioEnded(object? sender, EventArgs e)
    {
        // 只有确实播到结尾才把播放头推到末尾；否则忽略（seek 引起的停止事件不应移动播放头）。
        var audio = _audio;
        var atEnd = audio is { IsLoaded: true }
                    && audio.Duration > TimeSpan.Zero
                    && audio.Position >= audio.Duration - TimeSpan.FromSeconds(0.5);

        if (!atEnd)
        {
            return;
        }

        Position = EffectiveDuration;
        IsPlaying = false;
    }

    /// <summary>用媒体真实时长替换估算的总时长；原先处于「适配全部」时保持全览。</summary>
    private void ApplyMediaDuration(double seconds)
    {
        if (seconds <= 0 || Math.Abs(seconds - Duration) < 0.5)
        {
            return;
        }

        var wasFull = ViewSpan >= Duration - 1e-6;
        Duration = seconds;

        if (wasFull)
        {
            ViewStart = 0;
            ViewSpan = seconds;
        }
        else
        {
            ClampView();
        }

        SyncZoom();
    }

    partial void OnSelectedCueChanged(SubtitleCueItemViewModel? value) => RefreshTimeline();

    partial void OnZoomPositionChanged(double value)
    {
        if (_syncingZoom)
        {
            return;
        }

        var target = EffectiveDuration / Math.Pow(MaxZoom, Math.Clamp(value, 0, 1));
        ApplySpan(target, ViewStart + ViewSpan / 2);
    }

    /// <summary>把编辑结果整理成可写出的字幕列表（丢弃空文本，丢弃非法时间）。</summary>
    private List<SubtitleCue> BuildCues()
    {
        var cues = new List<SubtitleCue>(Cues.Count);
        foreach (var item in Cues)
        {
            var text = item.Text.Trim();
            if (text.Length == 0 || !item.HasValidTimes)
            {
                continue;
            }

            var start = item.Start < TimeSpan.Zero ? TimeSpan.Zero : item.Start;
            var end = item.End > start ? item.End : start + TimeSpan.FromMilliseconds(200);
            cues.Add(new SubtitleCue(start, end, text));
        }

        return cues;
    }

    private SubtitleCueItemViewModel CreateItem(SubtitleCue cue) =>
        CreateItem(_nextCueId++, cue);

    /// <summary>按指定 Id 造条目：撤销删除时沿用原 Id，时间轴与后续快照才认得出是同一条。</summary>
    private SubtitleCueItemViewModel CreateItem(int id, SubtitleCue cue)
    {
        if (id >= _nextCueId)
        {
            _nextCueId = id + 1;
        }

        return new SubtitleCueItemViewModel(id, cue, OnCueEdited, RemoveCue, SeekFromCue);
    }

    private void OnCueEdited()
    {
        MarkDirty();

        // 撤销/重做还原时逐条回写，统一在 ApplyTimes 末尾刷新一次，避免 N 条字幕刷 N 次时间轴。
        if (_restoringTimes)
        {
            return;
        }

        if (!_draggingOnTimeline)
        {
            RecalculateDuration();
        }

        RefreshTimeline();
    }

    /// <summary>列表里的「跳到此处」：定位、把播放头带进可视范围，并直接从这里开始播放。</summary>
    private void SeekFromCue(double seconds)
    {
        Seek(seconds);
        EnsureVisible(Position);

        if (!IsPlaying)
        {
            TogglePlay();
        }
    }

    /// <summary>删除当前选中的字幕：Delete 键与列表项的删除按钮走同一条路径。</summary>
    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void DeleteSelectedCue()
    {
        if (SelectedCue is { } cue)
        {
            RemoveCue(cue);
        }
    }

    private void RemoveCue(SubtitleCueItemViewModel item)
    {
        var index = Cues.IndexOf(item);
        if (index < 0)
        {
            return;
        }

        // 删除是结构性变化，先拍快照，Ctrl+Z 才能把这条原样放回来（U25）。
        PushUndo();

        Cues.RemoveAt(index);
        if (ReferenceEquals(SelectedCue, item))
        {
            SelectedCue = Cues.Count > 0 ? Cues[Math.Clamp(index, 0, Cues.Count - 1)] : null;
        }

        Renumber();
        MarkDirty();
        RecalculateDuration();
        RefreshTimeline();
        NotifyLayout();
    }

    private SubtitleCueItemViewModel? FindCue(string id) =>
        int.TryParse(id, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? Cues.FirstOrDefault(item => item.Id == value)
            : null;

    private void RefreshTimeline()
    {
        if (Cues.Count == 0)
        {
            TimelineCues = Array.Empty<TimelineCue>();
            return;
        }

        var cues = new TimelineCue[Cues.Count];
        for (var i = 0; i < Cues.Count; i++)
        {
            var item = Cues[i];
            cues[i] = new TimelineCue(
                item.Id.ToString(CultureInfo.InvariantCulture),
                item.Start.TotalSeconds,
                item.End.TotalSeconds,
                item.PreviewText,
                ReferenceEquals(item, SelectedCue));
        }

        TimelineCues = cues;
    }

    private void RecalculateDuration()
    {
        var last = 0d;
        foreach (var cue in Cues)
        {
            last = Math.Max(last, cue.End.TotalSeconds);
        }

        var next = Math.Max(last + 3, 20);
        if (Math.Abs(next - Duration) < 1e-3)
        {
            return;
        }

        var wasFull = ViewSpan >= Duration - 1e-6;
        Duration = next;

        if (wasFull)
        {
            ViewStart = 0;
            ViewSpan = next;
        }
        else
        {
            ClampView();
        }

        SyncZoom();
    }

    private void ApplySpan(double span, double anchorSeconds)
    {
        var duration = EffectiveDuration;
        span = Math.Clamp(span, MinSpan, duration);

        var ratio = (anchorSeconds - ViewStart) / Math.Max(1e-6, ViewSpan);
        ViewStart = anchorSeconds - ratio * span;
        ViewSpan = span;

        ClampView();
        SyncZoom();
    }

    private void ClampView()
    {
        var duration = EffectiveDuration;
        ViewSpan = Math.Clamp(ViewSpan, MinSpan, duration);

        if (ViewSpan >= duration - 1e-6)
        {
            ViewSpan = duration;
            ViewStart = 0;
            return;
        }

        ViewStart = Math.Clamp(ViewStart, 0, duration - ViewSpan);
    }

    private void SyncZoom()
    {
        var factor = Math.Max(1, EffectiveDuration / Math.Max(1e-6, ViewSpan));

        _syncingZoom = true;
        ZoomPosition = Math.Clamp(Math.Log(factor) / Math.Log(MaxZoom), 0, 1);
        _syncingZoom = false;

        OnPropertyChanged(nameof(ZoomText));
    }

    private void ResetView()
    {
        Position = Math.Min(Position, Duration);
        ViewStart = 0;
        ViewSpan = EffectiveDuration;
        SyncZoom();
    }

    /// <summary>保证某时间点在可见窗口内，否则居中显示。</summary>
    private void EnsureVisible(double seconds)
    {
        if (seconds >= ViewStart && seconds <= ViewStart + ViewSpan)
        {
            return;
        }

        ViewStart = seconds - ViewSpan * 0.5;
        ClampView();
        SyncZoom();
    }

    /// <summary>播放时让播放头保持在窗口内（留出 8% 余量）。</summary>
    private void AutoFollow()
    {
        var end = ViewStart + ViewSpan;
        if (Position >= ViewStart && Position <= end - ViewSpan * 0.08)
        {
            return;
        }

        ViewStart = Position - ViewSpan * 0.15;
        ClampView();
        SyncZoom();
    }

    private static SubtitleFormat ResolveFormat(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".ass" or ".ssa" => SubtitleFormat.Ass,
        ".vtt" => SubtitleFormat.Vtt,
        _ => SubtitleFormat.Srt
    };

    private void MarkDirty()
    {
        IsDirty = true;
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(CurrentSubtitleText));
        OnPropertyChanged(nameof(HasPreviewText));
    }

    private void Renumber()
    {
        for (var i = 0; i < Cues.Count; i++)
        {
            Cues[i].Index = i + 1;
        }
    }

    private void NotifyLayout()
    {
        OnPropertyChanged(nameof(WindowTitle));
        OnPropertyChanged(nameof(CueCount));
        OnPropertyChanged(nameof(CurrentSubtitleText));
        OnPropertyChanged(nameof(HasPreviewText));
        // HasCues 上的 NotifyPropertyChangedFor(ShowEmptyState) 会连带刷新空状态。
        HasCues = Cues.Count > 0;
    }
}
