using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Core;
using Subline.Media;
using Subline.Services;

namespace Subline.ViewModels;

public sealed partial class MainViewModel : ViewModelBase, IDisposable
{
    private static readonly IBrush AccentDotBrush = new SolidColorBrush(Color.Parse("#5B8CFF"));
    private static readonly IBrush AmberDotBrush = new SolidColorBrush(Color.Parse("#F5B942"));
    private static readonly IBrush GreenDotBrush = new SolidColorBrush(Color.Parse("#3DDC97"));

    private readonly IUiDispatcher _dispatcher;
    private readonly IDialogService _dialogs;
    private readonly IMediaProbe _probe;
    private readonly Dictionary<BatchFileType, ParameterSet> _groupParams;
    private readonly List<BatchFileItemViewModel> _files = new();
    private readonly List<QueueTaskViewModel> _queue = new();
    private readonly Timer _timer;
    private int _nextFileId;

    private CancellationTokenSource? _toastCts;
    private BatchFileType _currentType = BatchFileType.Video;
    private bool _syncingSelection;
    private bool _syncingCheckAll;

    [ObservableProperty]
    private string _filter = "all";

    [ObservableProperty]
    private bool _isInspectorCollapsed;

    [ObservableProperty]
    private bool _isFileMode;

    [ObservableProperty]
    private BatchFileItemViewModel? _activeFile;

    [ObservableProperty]
    private bool _isQueueOpen;

    [ObservableProperty]
    private bool _queueRunning;

    [ObservableProperty]
    private bool _isDragOver;

    [ObservableProperty]
    private string _toastMessage = string.Empty;

    [ObservableProperty]
    private bool _isToastVisible;

    [ObservableProperty]
    private int _selectedCount;

    [ObservableProperty]
    private string _queueHintText = string.Empty;

    [ObservableProperty]
    private bool _isQueueHintWarn;

    [ObservableProperty]
    private bool _hasQueueHint;

    [ObservableProperty]
    private string _inspectorSubject = string.Empty;

    [ObservableProperty]
    private string _inspectorDescription = string.Empty;

    [ObservableProperty]
    private BatchFileType _inspectorType = BatchFileType.Video;

    [ObservableProperty]
    private IBrush _inspectorAccentBrush = AccentDotBrush;

    [ObservableProperty]
    private bool _canUseFileMode;

    [ObservableProperty]
    private bool _isResetVisible;

    [ObservableProperty]
    private QueueTaskViewModel? _nowTask;

    [ObservableProperty]
    private string _nowEmptyText = string.Empty;

    public MainViewModel(IUiDispatcher dispatcher, IDialogService dialogs, IMediaProbe probe)
    {
        _dispatcher = dispatcher;
        _dialogs = dialogs;
        _probe = probe;
        _groupParams = BatchData.CreateGroupParams();

        foreach (var (data, overrides) in BatchData.CreateFiles())
        {
            var file = new BatchFileItemViewModel(data, overrides, this);
            file.RefreshChips(_groupParams[data.Type]);
            _files.Add(file);
        }

        Filter = "all";

        RebuildGroups();
        BuildInspector();
        NotifyCounts();
        RefreshQueue();


        _timer = new Timer(_ => _dispatcher.Post(Tick), null, 220, 220);
    }

    public string ProjectTitle => "批量任务 · 旅行vlog";
    public string ProjectSummary => $"{_files.Count} 个文件 · 视频 {CountOf(BatchFileType.Video)} / 音频 {CountOf(BatchFileType.Audio)} / 字幕 {CountOf(BatchFileType.Subtitle)}";
    public string SavedText => "已自动保存 12:04";

    public string AllCountText => _files.Count.ToString(CultureInfo.InvariantCulture);
    public string VideoCountText => CountOf(BatchFileType.Video).ToString(CultureInfo.InvariantCulture);
    public string AudioCountText => CountOf(BatchFileType.Audio).ToString(CultureInfo.InvariantCulture);
    public string SubtitleCountText => CountOf(BatchFileType.Subtitle).ToString(CultureInfo.InvariantCulture);

    public ObservableCollection<FileGroupViewModel> Groups { get; } = new();
    public ObservableCollection<ParamSectionViewModel> Sections { get; } = new();
    public ObservableCollection<QueueTaskViewModel> QueueTasks { get; } = new();

    public bool IsAllFilter => Filter == "all";
    public bool IsVideoFilter => Filter == "video";
    public bool IsAudioFilter => Filter == "audio";
    public bool IsSubtitleFilter => Filter == "subtitle";

    public bool IsGroupTabActive => !IsFileMode;
    public bool IsFileTabActive => IsFileMode;
    public double InspectorWidth => IsInspectorCollapsed ? 44 : 342;

    public string MiniName
    {
        get
        {
            if (_queue.Count == 0)
            {
                return "队列为空";
            }

            var current = CurrentTask;
            if (current is not null)
            {
                return current.Name;
            }

            return QueueAllDone ? "全部任务已完成" : QueueRunning ? "正在调度…" : "队列已就绪";
        }
    }

    public string MiniStep
    {
        get
        {
            if (_queue.Count == 0)
            {
                return "添加文件后加入队列";
            }

            var current = CurrentTask;
            if (current is not null)
            {
                var step = current.Steps.FirstOrDefault(s => s.Status == QueueStepStatus.Running);
                var index = step is not null ? current.Steps.IndexOf(step) + 1 : current.Steps.Count;
                return $"步骤 {index}/{current.Steps.Count} · {step?.Label ?? "收尾中"}";
            }

            if (QueueAllDone)
            {
                return $"共 {_queue.Count} 个任务";
            }

            return QueueRunning ? "准备下一个任务" : "点击右侧 ▶ 开始执行";
        }
    }

    public double MiniProgress => CurrentTask?.Progress ?? (QueueAllDone && _queue.Count > 0 ? 100 : 0);
    public string MiniPct => $"{Math.Round(MiniProgress)}%";
    public string MiniQueueText => $"{_queue.Count(q => q.Status == BatchStatus.Done)} / {_queue.Count}";

    public IBrush MiniDotBrush => IsMiniIdle ? GreenDotBrush : IsMiniPaused ? AmberDotBrush : AccentDotBrush;

    public bool IsMiniEmpty => _queue.Count == 0;
    public bool IsMiniRunning => CurrentTask is not null && QueueRunning;
    public bool IsMiniPaused => (CurrentTask is not null && !QueueRunning) || (CurrentTask is null && _queue.Count > 0 && !QueueAllDone);
    public bool IsMiniIdle => _queue.Count == 0 || QueueAllDone;

    public bool HasNowTask => NowTask is not null;
    public bool NowEmptyVisible => NowTask is null;
    public string QueueStatsText => $"串行执行 · {_queue.Count(q => q.Status == BatchStatus.Done)} / {_queue.Count} 已完成";
    public string NowTagText => QueueRunning ? "正在执行" : "已暂停";
    public string QueuePauseText => QueueRunning ? "暂停" : "开始";
    public bool CanToggleQueue => _queue.Count > 0 && !(QueueAllDone && !QueueRunning);

    private QueueTaskViewModel? CurrentTask => _queue.FirstOrDefault(q => q.Status == BatchStatus.Running);
    private bool QueueAllDone => _queue.Count > 0 && _queue.All(q => q.Status == BatchStatus.Done);

    public bool IsAllChecked
    {
        get
        {
            var visible = VisibleFiles();
            return visible.Count > 0 && visible.All(f => f.IsChecked);
        }
        set
        {
            if (_syncingCheckAll)
            {
                return;
            }

            _syncingCheckAll = true;
            foreach (var file in VisibleFiles())
            {
                file.IsChecked = value;
            }

            _syncingCheckAll = false;
            RefreshSelectionCounts();
            OnPropertyChanged();
        }
    }

    public void SelectFileFromRow(BatchFileItemViewModel file)
    {
        if (_syncingSelection)
        {
            return;
        }

        ActiveFile = file;
        _currentType = file.Type;
        IsFileMode = true;
        IsInspectorCollapsed = false;
        SyncSelection(file);
        UpdateActiveRows();
        BuildInspector();
    }

    public void OnFileCheckChanged()
    {
        if (_syncingCheckAll)
        {
            return;
        }

        RefreshSelectionCounts();
    }

    public void EnqueueSingle(BatchFileItemViewModel file)
    {
        var added = EnqueueFiles(new[] { file });
        ShowToast(added > 0 ? $"已加入队列：{file.Name}（点击 ▶ 开始执行）" : "该文件已在队列中");
    }

    public void SelectGroupParams(BatchFileType type)
    {
        _currentType = type;
        IsFileMode = false;
        ActiveFile = null;
        IsInspectorCollapsed = false;
        SyncSelection(null);
        UpdateActiveRows();
        BuildInspector();
    }

    public void MoveTaskBy(QueueTaskViewModel? task, int direction) => MoveTask(task, direction);

    public void ApplyParam(string key, string value)
    {
        if (IsFileMode && ActiveFile is not null)
        {
            ActiveFile.Overrides.Values[key] = value;
        }
        else
        {
            _groupParams[_currentType].Values[key] = value;
        }

        OnParamsEdited();
    }

    public void ApplySegments(string key, IReadOnlyList<SegmentRange> segments)
    {
        var clones = segments.Select(s => new SegmentRange(s.Start, s.End)).ToList();

        if (IsFileMode && ActiveFile is not null)
        {
            ActiveFile.Overrides.Segments = clones;
        }
        else
        {
            var target = _groupParams[_currentType].Segments;
            target.Clear();
            target.AddRange(clones);
        }

        OnParamsEdited();
    }

    public void ApplyOp(string opKey, bool enabled)
    {
        if (IsFileMode && ActiveFile is not null)
        {
            ActiveFile.Overrides.Ops[opKey] = enabled;
        }
        else
        {
            _groupParams[_currentType].Ops[opKey] = enabled;
        }

        OnParamsEdited();
    }

    [RelayCommand]
    private void SelectFilter(string? filter)
    {
        Filter = filter ?? "all";
        RebuildGroups();
        RefreshSelectionCounts();
    }

    [RelayCommand]
    private void SetInspectorMode(string? mode)
    {
        if (mode == "file" && ActiveFile is null)
        {
            return;
        }

        IsFileMode = mode == "file";
        BuildInspector();
    }

    [RelayCommand]
    private void ToggleInspector() => IsInspectorCollapsed = !IsInspectorCollapsed;

    [RelayCommand]
    private void EnqueueSelected()
    {
        var targets = _files.Where(f => f.IsChecked).ToList();
        if (targets.Count == 0)
        {
            ShowToast("请先勾选文件");
            return;
        }

        var added = EnqueueFiles(targets);
        ShowToast(added > 0 ? $"已加入队列 {added} 个文件（点击状态栏 ▶ 开始）" : "所选文件已在队列中");
        IsQueueOpen = true;
    }

    [RelayCommand]
    private void RemoveSelected()
    {
        var targets = _files.Where(f => f.IsChecked).ToList();
        if (targets.Count == 0)
        {
            ShowToast("请先勾选文件");
            return;
        }

        foreach (var file in targets)
        {
            _files.Remove(file);
            _queue.RemoveAll(q => q.FileId == file.Id);
        }

        if (ActiveFile is not null && targets.Contains(ActiveFile))
        {
            ActiveFile = null;
            IsFileMode = false;
        }

        if (_queue.Count == 0)
        {
            QueueRunning = false;
        }

        RebuildGroups();
        BuildInspector();
        RefreshQueue();
        NotifyCounts();
        RefreshSelectionCounts();
        ShowToast($"已移除 {targets.Count} 个文件");
    }

    [RelayCommand]
    private void ToggleQueue()
    {
        if (_queue.Count == 0)
        {
            ShowToast("队列为空，请先加入任务");
            return;
        }

        if (!QueueRunning && QueueAllDone)
        {
            ShowToast("队列已完成，请添加新任务");
            return;
        }

        QueueRunning = !QueueRunning;
        ShowToast(QueueRunning ? "队列开始执行" : "队列已暂停");
        NowTask = CurrentTask;
        RefreshQueueRows();
        UpdateQueueHint();
    }

    [RelayCommand]
    private void OpenQueue() => IsQueueOpen = true;

    [RelayCommand]
    private void CloseQueue() => IsQueueOpen = false;

    [RelayCommand]
    private void ResetOverrides()
    {
        if (ActiveFile is null)
        {
            return;
        }

        ActiveFile.Overrides.Clear();
        OnParamsEdited();
        BuildInspector();
        ShowToast("已清除本文件的覆盖，恢复为组共享参数");
    }

    [RelayCommand]
    private async Task AddFilesAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<string> paths;
        try
        {
            paths = await _dialogs.PickOpenFilesAsync("添加文件", cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            ShowToast($"打开文件选择器失败：{ex.Message}");
            return;
        }

        if (paths.Count == 0)
        {
            return;
        }

        await ImportFilesAsync(paths, cancellationToken);
    }

    public async Task<int> ImportFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        var added = 0;
        var duplicated = 0;
        var unsupported = 0;
        BatchFileItemViewModel? lastAdded = null;

        foreach (var path in paths)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            var type = BatchFileTypes.FromPath(path);
            if (type is null)
            {
                unsupported++;
                continue;
            }

            if (_files.Any(f => string.Equals(f.SourcePath, path, StringComparison.OrdinalIgnoreCase)))
            {
                duplicated++;
                continue;
            }

            var name = Path.GetFileName(path);
            var fileSize = TryGetFileSize(path);
            var data = type == BatchFileType.Subtitle
                ? new BatchFileData($"n{++_nextFileId}", name, type.Value, FormatSize(fileSize), "—", BuildSubtitleInfo(path))
                : await BuildMediaFileDataAsync(path, name, type.Value, fileSize, cancellationToken);

            var file = new BatchFileItemViewModel(data, new FileOverrides(), this) { SourcePath = path };
            file.RefreshChips(_groupParams[type.Value]);
            _files.Add(file);
            lastAdded = file;
            added++;
        }

        if (added == 0)
        {
            ShowToast(duplicated > 0
                ? "所选文件已在列表中"
                : unsupported > 0 ? "未识别到支持的媒体或字幕文件" : "未添加任何文件");
            return 0;
        }

        if (lastAdded is not null && Filter != "all" && Filter != FilterKeyOf(lastAdded.Type))
        {
            Filter = "all";
        }

        RebuildGroups();
        NotifyCounts();
        RefreshSelectionCounts();

        if (lastAdded is not null)
        {
            SelectFileFromRow(lastAdded);
        }

        var summary = $"已添加 {added} 个文件";
        if (duplicated > 0)
        {
            summary += $" · 跳过 {duplicated} 个重复";
        }

        if (unsupported > 0)
        {
            summary += $" · 跳过 {unsupported} 个不支持";
        }

        ShowToast(summary);
        return added;
    }

    public Task<int> ImportDroppedFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        var expanded = new List<string>(paths.Count);
        var foldersScanned = 0;

        foreach (var path in paths)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if (!Directory.Exists(path))
            {
                expanded.Add(path);
                continue;
            }

            foldersScanned++;
            try
            {
                expanded.AddRange(Directory.EnumerateFiles(path, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = true,
                }).Where(file => BatchFileTypes.FromPath(file) is not null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowToast($"文件夹无法读取：{Path.GetFileName(path)}");
            }
        }

        if (expanded.Count == 0)
        {
            if (foldersScanned > 0)
            {
                ShowToast("拖入的文件夹中没有支持的媒体或字幕文件");
            }
            else
            {
                ShowToast("未识别到支持的媒体或字幕文件");
            }

            return Task.FromResult(0);
        }

        return ImportFilesAsync(expanded, cancellationToken);
    }

    private async Task<BatchFileData> BuildMediaFileDataAsync(string path, string name, BatchFileType type,
        long fileSize, CancellationToken cancellationToken)
    {
        MediaProbeInfo? info;
        try
        {
            info = await _probe.ProbeAsync(path, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            info = null;
        }

        var size = info?.SizeBytes > 0 ? info.SizeBytes : fileSize;
        return new BatchFileData($"n{++_nextFileId}", name, type, FormatSize(size),
            FormatDuration(info?.Duration), BuildMediaInfo(type, info));
    }

    private static long TryGetFileSize(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch
        {
            return 0;
        }
    }

    private static string FormatSize(long bytes)
    {
        const double kilobyte = 1024;
        const double megabyte = kilobyte * 1024;
        const double gigabyte = megabyte * 1024;

        if (bytes >= gigabyte)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / gigabyte:0.##} GB");
        }

        if (bytes >= megabyte)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / megabyte:0.#} MB");
        }

        if (bytes >= kilobyte)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / kilobyte:0.#} KB");
        }

        return $"{bytes} B";
    }

    private static string FormatDuration(TimeSpan? duration)
    {
        if (duration is null)
        {
            return "—";
        }

        var value = duration.Value;
        return $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}";
    }

    private static string BuildMediaInfo(BatchFileType type, MediaProbeInfo? info)
    {
        if (info is null)
        {
            return "未知";
        }

        if (type == BatchFileType.Video && info.Width is int width && info.Height is int height)
        {
            return info.VideoCodec is null ? $"{width}×{height}" : $"{width}×{height} · {info.VideoCodec}";
        }

        if (type == BatchFileType.Audio && info.SampleRate is int sampleRate)
        {
            var kilohertz = string.Create(CultureInfo.InvariantCulture, $"{sampleRate / 1000.0:0.#} kHz");
            return info.Channels switch
            {
                1 => $"{kilohertz} · 单声道",
                2 => $"{kilohertz} · 立体声",
                > 2 => $"{kilohertz} · {info.Channels} 声道",
                _ => kilohertz
            };
        }

        return info.VideoCodec ?? info.AudioCodec ?? "未知";
    }

    private static string BuildSubtitleInfo(string path)
    {
        try
        {
            var extension = Path.GetExtension(path);
            var isTimedText = extension.Equals(".srt", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".vtt", StringComparison.OrdinalIgnoreCase);

            var count = 0;
            foreach (var line in File.ReadLines(path))
            {
                var matched = isTimedText
                    ? line.Contains("-->", StringComparison.Ordinal)
                    : line.TrimStart().StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase);

                if (matched)
                {
                    count++;
                }
            }

            return count > 0 ? $"{count} 条" : "空字幕";
        }
        catch
        {
            return "—";
        }
    }

    private static string FilterKeyOf(BatchFileType type) => type switch
    {
        BatchFileType.Video => "video",
        BatchFileType.Audio => "audio",
        _ => "subtitle"
    };

    [RelayCommand]
    private void ShowModels() => ShowToast("模型管理：本地模型 / 远程 API");

    [RelayCommand]
    private void ShowLogs() => ShowToast("运行日志：可查看队列执行明细");

    private void MoveTask(QueueTaskViewModel? task, int direction)
    {
        if (task is null)
        {
            return;
        }

        var index = _queue.IndexOf(task);
        var target = index + direction;
        if (index < 0 || target < 0 || target >= _queue.Count)
        {
            return;
        }

        if (task.Status == BatchStatus.Running || _queue[target].Status == BatchStatus.Running)
        {
            return;
        }

        (_queue[index], _queue[target]) = (_queue[target], _queue[index]);
        RefreshQueue();
    }

    private void Tick()
    {
        if (!QueueRunning)
        {
            return;
        }

        var current = CurrentTask;
        if (current is null)
        {
            current = _queue.FirstOrDefault(q => q.Status == BatchStatus.Pending);
            if (current is null)
            {
                NotifyMini();
                return;
            }

            current.Status = BatchStatus.Running;
            for (var i = 0; i < current.Steps.Count; i++)
            {
                current.Steps[i].Status = i == 0 ? QueueStepStatus.Running : QueueStepStatus.Pending;
                current.Steps[i].Progress = 0;
            }

            var next = FindFile(current.FileId);
            if (next is not null)
            {
                next.Status = BatchStatus.Running;
                next.Progress = 0;
            }

            NowTask = current;
            RefreshQueueRows();
            UpdateQueueHint();
        }

        var step = current.Steps.FirstOrDefault(s => s.Status == QueueStepStatus.Running);
        if (step is null)
        {
            FinishTask(current);
            return;
        }

        step.Progress = Math.Min(100, step.Progress + 2 + Random.Shared.NextDouble() * 4.5);

        if (step.Progress >= 100)
        {
            step.Progress = 100;
            step.Status = QueueStepStatus.Done;

            var following = current.Steps.FirstOrDefault(s => s.Status == QueueStepStatus.Pending);
            if (following is null)
            {
                FinishTask(current);
                return;
            }

            following.Status = QueueStepStatus.Running;
        }

        current.Progress = Math.Round(current.Steps.Average(s => s.Status == QueueStepStatus.Done ? 100 : s.Progress));
        current.Refresh();

        var file = FindFile(current.FileId);
        if (file is not null)
        {
            file.Status = BatchStatus.Running;
            file.Progress = current.Progress;
        }

        NotifyMini();
        OnPropertyChanged(nameof(QueueStatsText));
    }

    private void FinishTask(QueueTaskViewModel task)
    {
        task.Status = BatchStatus.Done;
        task.Progress = 100;
        foreach (var step in task.Steps)
        {
            step.Status = QueueStepStatus.Done;
            step.Progress = 100;
        }

        var file = FindFile(task.FileId);
        if (file is not null)
        {
            file.Status = BatchStatus.Done;
            file.Progress = 100;
        }

        if (_queue.Count > 0 && _queue.All(q => q.Status == BatchStatus.Done))
        {
            QueueRunning = false;
        }

        RefreshQueue();
        NotifyGroupCounts();
    }

    private int EnqueueFiles(IReadOnlyList<BatchFileItemViewModel> files)
    {
        var added = 0;

        foreach (var file in files)
        {
            var existing = _queue.FirstOrDefault(q => q.FileId == file.Id);
            if (existing is null)
            {
                _queue.Add(CreateQueueTask(file));
                added++;
            }
            else if (existing.Status is BatchStatus.Done or BatchStatus.Failed)
            {
                existing.Steps.Clear();
                foreach (var step in BuildSteps(file))
                {
                    existing.Steps.Add(step);
                }

                existing.Status = BatchStatus.Pending;
                existing.Progress = 0;
                added++;
            }
            else if (existing.Status == BatchStatus.Running)
            {
                continue;
            }

            file.Status = BatchStatus.Pending;
            file.Progress = 0;
        }

        RefreshQueue();
        return added;
    }

    private QueueTaskViewModel CreateQueueTask(BatchFileItemViewModel file)
        => new(file.Id, file.Name, file.Type, BuildSteps(file), this);

    private IReadOnlyList<QueueStepViewModel> BuildSteps(BatchFileItemViewModel file)
    {
        var group = _groupParams[file.Type];

        bool IsOn(string op) => file.Overrides.Ops.TryGetValue(op, out var value)
            ? value
            : group.Ops.GetValueOrDefault(op);

        var steps = new List<QueueStepViewModel>();

        if (file.Type == BatchFileType.Video)
        {
            if (IsOn("transcode"))
            {
                steps.Add(new QueueStepViewModel("视频转码"));
            }

            if (IsOn("extractSegments"))
            {
                steps.Add(new QueueStepViewModel($"片段抽取（{(file.Overrides.Segments ?? group.Segments).Count} 段）"));
            }

            if (IsOn("extractAudio"))
            {
                steps.Add(new QueueStepViewModel("抽取音频"));
            }
        }
        else if (file.Type == BatchFileType.Audio)
        {
            if (IsOn("transcode"))
            {
                steps.Add(new QueueStepViewModel("音频转码"));
            }

            if (IsOn("extractSegments"))
            {
                steps.Add(new QueueStepViewModel($"片段抽取（{(file.Overrides.Segments ?? group.Segments).Count} 段）"));
            }

            if (IsOn("asr"))
            {
                steps.Add(new QueueStepViewModel("语音转写"));
            }
        }
        else
        {
            if (IsOn("proofread"))
            {
                steps.Add(new QueueStepViewModel("字幕纠错"));
            }

            if (IsOn("translate"))
            {
                steps.Add(new QueueStepViewModel("字幕翻译"));
            }

            if (IsOn("tts"))
            {
                steps.Add(new QueueStepViewModel("TTS 配音"));
            }
        }

        if (steps.Count == 0)
        {
            steps.Add(new QueueStepViewModel("无启用操作"));
        }

        return steps;
    }

    private void OnParamsEdited()
    {
        var affected = IsFileMode && ActiveFile is not null
            ? new List<BatchFileItemViewModel> { ActiveFile }
            : _files.Where(f => f.Type == _currentType).ToList();

        SyncQueueParams(affected);

        foreach (var file in affected)
        {
            file.RefreshChips(_groupParams[file.Type]);
            file.NotifyOverridesChanged();
        }

        RefreshInspectorMarks();
        UpdateQueueHint();
    }

    private void SyncQueueParams(IReadOnlyList<BatchFileItemViewModel> affected)
    {
        var synced = 0;
        var running = 0;
        var finished = 0;

        foreach (var file in affected)
        {
            var item = _queue.FirstOrDefault(q => q.FileId == file.Id);
            if (item is null)
            {
                continue;
            }

            if (item.Status == BatchStatus.Running)
            {
                running++;
            }
            else if (item.Status == BatchStatus.Pending)
            {
                item.Steps.Clear();
                foreach (var step in BuildSteps(file))
                {
                    item.Steps.Add(step);
                }

                item.Progress = 0;
                synced++;
            }
            else
            {
                finished++;
            }
        }

        if (synced == 0 && running == 0 && finished == 0)
        {
            return;
        }

        RefreshQueue();

        if (running > 0 && synced > 0)
        {
            ShowToast($"已同步 {synced} 个待执行任务；{running} 个正在执行，变更将在重新加入队列后生效");
        }
        else if (running > 0)
        {
            ShowToast($"{running} 个任务正在执行，参数变更将在重新加入队列后生效");
        }
        else if (synced > 0)
        {
            ShowToast($"参数变更已同步到队列（{synced} 个待执行任务）");
        }
        else if (finished > 0)
        {
            ShowToast("参数已更新，重新加入队列后生效");
        }
    }

    private void RefreshInspectorMarks()
    {
        var file = IsFileMode ? ActiveFile : null;

        foreach (var section in Sections)
        {
            foreach (var field in section.Fields)
            {
                field.IsOverridden = file is not null && file.Overrides.Has(field.Key);
            }
        }

        file?.NotifyOverridesChanged();
    }

    private void BuildInspector()
    {
        var file = IsFileMode ? ActiveFile : null;
        var group = _groupParams[_currentType];

        InspectorType = _currentType;
        InspectorSubject = file?.Name ?? FileVisuals.Label(_currentType);
        InspectorAccentBrush = FileVisuals.Accent(_currentType);
        InspectorDescription = file is null
            ? $"{CountOf(_currentType)} 个文件共享同一套参数"
            : "单独覆盖此文件的处理方式";
        CanUseFileMode = file is not null;
        IsResetVisible = file is not null;

        Sections.Clear();

        foreach (var definition in ParamSchema.For(_currentType))
        {
            var isOn = file is not null && file.Overrides.Ops.TryGetValue(definition.OpKey, out var overridden)
                ? overridden
                : group.Ops.GetValueOrDefault(definition.OpKey);

            var section = new ParamSectionViewModel(this, definition, isOn);

            foreach (var field in definition.Fields)
            {
                var isOverridden = file is not null && file.Overrides.Has(field.Key);

                section.Fields.Add(field.Kind switch
                {
                    ParamFieldKind.Select => new SelectFieldViewModel(this, field.Key, field.Label,
                        isOverridden, field.Options, EffectiveValue(field.Key)),
                    ParamFieldKind.Range => new RangeFieldViewModel(this, field.Key, field.Label,
                        isOverridden, field.Minimum, field.Maximum, EffectiveRange(field.Key)),
                    _ => new SegmentsFieldViewModel(this, field.Key, field.Label,
                        isOverridden, EffectiveSegments(file))
                });
            }

            Sections.Add(section);
        }

        UpdateQueueHint();
    }

    private string EffectiveValue(string key)
    {
        var file = IsFileMode ? ActiveFile : null;
        if (file is not null && file.Overrides.Values.TryGetValue(key, out var value))
        {
            return value;
        }

        return _groupParams[_currentType].Values.GetValueOrDefault(key, string.Empty);
    }

    private double EffectiveRange(string key)
    {
        var raw = EffectiveValue(key);
        return double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var value) ? value : 100;
    }

    private List<SegmentRange> EffectiveSegments(BatchFileItemViewModel? file)
    {
        var source = file?.Overrides.Segments ?? _groupParams[_currentType].Segments;
        return source.Select(s => s.Clone()).ToList();
    }

    private void RebuildGroups()
    {
        Groups.Clear();

        var types = Filter switch
        {
            "video" => new[] { BatchFileType.Video },
            "audio" => new[] { BatchFileType.Audio },
            "subtitle" => new[] { BatchFileType.Subtitle },
            _ => new[] { BatchFileType.Video, BatchFileType.Audio, BatchFileType.Subtitle }
        };

        foreach (var type in types)
        {
            var files = _files.Where(f => f.Type == type).ToList();
            if (files.Count == 0)
            {
                continue;
            }

            var group = new FileGroupViewModel(this, type, files);
            group.SyncSelection(ActiveFile is not null && ActiveFile.Type == type ? ActiveFile : null);
            Groups.Add(group);
        }
    }

    private void NotifyGroupCounts()
    {
        foreach (var group in Groups)
        {
            group.NotifyCounts();
        }
    }

    private void SyncSelection(BatchFileItemViewModel? file)
    {
        _syncingSelection = true;
        foreach (var group in Groups)
        {
            group.SyncSelection(file is not null && group.Files.Contains(file) ? file : null);
        }

        _syncingSelection = false;
    }

    private void UpdateActiveRows()
    {
        foreach (var file in _files)
        {
            file.IsActive = ReferenceEquals(file, ActiveFile);
        }
    }

    private void RefreshQueue()
    {
        QueueTasks.Clear();

        for (var i = 0; i < _queue.Count; i++)
        {
            _queue[i].Index = i + 1;
            _queue[i].Refresh();
            QueueTasks.Add(_queue[i]);
        }

        RefreshQueueRows();
        NowTask = CurrentTask;
        NowEmptyText = BuildNowEmptyText();
        OnPropertyChanged(nameof(QueueStatsText));
        OnPropertyChanged(nameof(NowTagText));
        OnPropertyChanged(nameof(QueuePauseText));
        OnPropertyChanged(nameof(CanToggleQueue));
        NotifyMini();
        UpdateQueueHint();
    }

    private void RefreshQueueRows()
    {
        for (var i = 0; i < _queue.Count; i++)
        {
            var task = _queue[i];
            task.Index = i + 1;
            task.CanMoveUp = task.Status != BatchStatus.Running && i > 0;
            task.CanMoveDown = task.Status != BatchStatus.Running && i < _queue.Count - 1;
            task.Refresh();
        }

        OnPropertyChanged(nameof(QueueStatsText));
        OnPropertyChanged(nameof(NowTagText));
        OnPropertyChanged(nameof(CanToggleQueue));
        OnPropertyChanged(nameof(QueuePauseText));
    }

    private string BuildNowEmptyText()
    {
        if (_queue.Count == 0)
        {
            return "队列为空\n勾选文件后点击「加入队列」";
        }

        if (QueueAllDone)
        {
            return "全部任务已完成";
        }

        return QueueRunning ? "正在调度…" : "队列已就绪，等待开始";
    }

    private void UpdateQueueHint()
    {
        var affected = IsFileMode && ActiveFile is not null
            ? new List<BatchFileItemViewModel> { ActiveFile }
            : _files.Where(f => f.Type == _currentType).ToList();

        var related = affected
            .Select(file => _queue.FirstOrDefault(q => q.FileId == file.Id))
            .Where(q => q is not null)
            .Cast<QueueTaskViewModel>()
            .ToList();

        if (related.Count == 0)
        {
            HasQueueHint = false;
            QueueHintText = string.Empty;
            return;
        }

        var running = related.Count(q => q.Status == BatchStatus.Running);
        var pending = related.Count(q => q.Status == BatchStatus.Pending);
        var finished = related.Count(q => q.Status is BatchStatus.Done or BatchStatus.Failed);

        if (running > 0)
        {
            IsQueueHintWarn = true;
            QueueHintText = $"队列中有 {running} 个任务正在执行，参数变更将在重新加入队列后生效";
        }
        else if (pending > 0)
        {
            IsQueueHintWarn = false;
            QueueHintText = $"队列中有 {pending} 个待执行任务，参数变更会自动同步";
        }
        else if (finished > 0)
        {
            IsQueueHintWarn = true;
            QueueHintText = $"队列中有 {finished} 个已结束任务，参数变更需重新加入队列才能生效";
        }
        else
        {
            HasQueueHint = false;
            QueueHintText = string.Empty;
            return;
        }

        HasQueueHint = true;
    }

    private void NotifyMini()
    {
        OnPropertyChanged(nameof(MiniName));
        OnPropertyChanged(nameof(MiniStep));
        OnPropertyChanged(nameof(MiniProgress));
        OnPropertyChanged(nameof(MiniPct));
        OnPropertyChanged(nameof(MiniQueueText));
        OnPropertyChanged(nameof(MiniDotBrush));
        OnPropertyChanged(nameof(IsMiniEmpty));
        OnPropertyChanged(nameof(IsMiniRunning));
        OnPropertyChanged(nameof(IsMiniPaused));
        OnPropertyChanged(nameof(IsMiniIdle));
        OnPropertyChanged(nameof(CanToggleQueue));
        OnPropertyChanged(nameof(QueuePauseText));
    }

    private void NotifyCounts()
    {
        OnPropertyChanged(nameof(AllCountText));
        OnPropertyChanged(nameof(VideoCountText));
        OnPropertyChanged(nameof(AudioCountText));
        OnPropertyChanged(nameof(SubtitleCountText));
        OnPropertyChanged(nameof(ProjectSummary));
    }

    private void RefreshSelectionCounts()
    {
        SelectedCount = _files.Count(f => f.IsChecked);
        OnPropertyChanged(nameof(IsAllChecked));
    }

    private List<BatchFileItemViewModel> VisibleFiles()
        => Filter switch
        {
            "video" => _files.Where(f => f.Type == BatchFileType.Video).ToList(),
            "audio" => _files.Where(f => f.Type == BatchFileType.Audio).ToList(),
            "subtitle" => _files.Where(f => f.Type == BatchFileType.Subtitle).ToList(),
            _ => _files.ToList()
        };

    private BatchFileItemViewModel? FindFile(string id) => _files.FirstOrDefault(f => f.Id == id);

    private int CountOf(BatchFileType type) => _files.Count(f => f.Type == type);

    private static BatchFileType ParseType(string? key) => key switch
    {
        "audio" => BatchFileType.Audio,
        "subtitle" => BatchFileType.Subtitle,
        _ => BatchFileType.Video
    };

    private void ShowToast(string message)
    {
        ToastMessage = message;
        IsToastVisible = true;

        _toastCts?.Cancel();
        var cts = new CancellationTokenSource();
        _toastCts = cts;
        _ = HideToastAsync(cts.Token);
    }

    private async Task HideToastAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(2200, token);
            _dispatcher.Post(() => IsToastVisible = false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    partial void OnFilterChanged(string value)
    {
        OnPropertyChanged(nameof(IsAllFilter));
        OnPropertyChanged(nameof(IsVideoFilter));
        OnPropertyChanged(nameof(IsAudioFilter));
        OnPropertyChanged(nameof(IsSubtitleFilter));
        OnPropertyChanged(nameof(IsAllChecked));
    }

    partial void OnIsFileModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsGroupTabActive));
        OnPropertyChanged(nameof(IsFileTabActive));
    }

    partial void OnIsInspectorCollapsedChanged(bool value)
        => OnPropertyChanged(nameof(InspectorWidth));

    partial void OnNowTaskChanged(QueueTaskViewModel? value)
    {
        OnPropertyChanged(nameof(HasNowTask));
        OnPropertyChanged(nameof(NowEmptyVisible));
    }

    partial void OnQueueRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(NowTagText));
        OnPropertyChanged(nameof(QueuePauseText));
        NotifyMini();
    }

    public void Dispose()
    {
        _timer.Dispose();
        _toastCts?.Cancel();
        _toastCts?.Dispose();
    }
}
