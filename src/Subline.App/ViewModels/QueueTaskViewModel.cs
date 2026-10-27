using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Core;

namespace Subline.ViewModels;


public enum TaskLogLevel
{
    Info,
    Success,
    Warn,
    Error
}

/// <summary>队列任务的一条执行日志。</summary>
public sealed class TaskLogEntryViewModel
{
    public TaskLogEntryViewModel(DateTime timestamp, string message, TaskLogLevel level)
    {
        TimeText = timestamp.ToString("HH:mm:ss");
        Message = message;
        Level = level;
    }

    public string TimeText { get; }
    public string Message { get; }
    public TaskLogLevel Level { get; }

    public bool IsError => Level == TaskLogLevel.Error;
    public bool IsWarn => Level == TaskLogLevel.Warn;
    public bool IsSuccess => Level == TaskLogLevel.Success;
}


public sealed partial class QueueStepViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private readonly string _labelKey;
    private readonly object?[] _labelArgs;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChipText), nameof(IsDone), nameof(IsRunning), nameof(IsPending))]
    private QueueStepStatus _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChipText))]
    private double _progress;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChipText))]
    private string _detailText = string.Empty;

    public QueueStepViewModel(MainViewModel owner, string labelKey, params object?[] labelArgs)
    {
        _owner = owner;
        _labelKey = labelKey;
        _labelArgs = labelArgs;
    }

    public string LabelKey => _labelKey;

    public string Label => _owner.Localize(_labelKey, _labelArgs);

    public string ChipText => Status switch
    {
        QueueStepStatus.Done => $"✓ {Label}",
        QueueStepStatus.Running => string.IsNullOrEmpty(DetailText)
            ? $"● {Label} {Math.Round(Progress)}%"
            : $"● {Label} · {DetailText} {Math.Round(Progress)}%",
        _ => $"○ {Label}"
    };

    public bool IsDone => Status == QueueStepStatus.Done;
    public bool IsRunning => Status == QueueStepStatus.Running;
    public bool IsPending => Status == QueueStepStatus.Pending;

    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(ChipText));
    }
}

public sealed partial class QueueTaskViewModel : ObservableObject
{
    private readonly MainViewModel _owner;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusLabel), nameof(StatusBrush), nameof(IsRunning), nameof(IsDone),
        nameof(IsPending), nameof(IsFailed), nameof(IsStale), nameof(IsCancelled), nameof(CanDrag),
        nameof(CanRemove), nameof(CanEditMerge), nameof(CanRetry))]
    [NotifyCanExecuteChangedFor(nameof(RetryCommand))]
    private BatchStatus _status;

    [ObservableProperty]
    private double _progress;

    /// <summary>失败/取消原因的一行摘要，直接显示在队列行上，便于不打开日志也能看到问题。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StepInfo))]
    private string? _failureSummary;

    /// <summary>
    /// 剩余时间估算（U8）。按「已完成步骤的平均耗时 × 剩余步骤数」推算，
    /// 样本不足或已完成时为空，宁可不说也不乱报。
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasEta))]
    private string? _etaText;

    public bool HasEta => !string.IsNullOrEmpty(EtaText);

    [ObservableProperty]
    private int _index;

    [ObservableProperty]
    private bool _isDragging;

    [ObservableProperty]
    private bool _isDropTarget;

    [ObservableProperty]
    private bool _isDropBefore;

    [ObservableProperty]
    private bool _isDropAfter;

    public QueueTaskViewModel(string fileId, string name, BatchFileType type,
        IEnumerable<QueueStepViewModel> steps, MainViewModel owner, MergeJob? merge = null)
    {
        _owner = owner;
        FileId = fileId;
        Name = name;
        Type = type;
        Steps = new ObservableCollection<QueueStepViewModel>(steps);
        Merge = merge;
    }

    public string FileId { get; }
    public string Name { get; }
    public BatchFileType Type { get; }
    public ObservableCollection<QueueStepViewModel> Steps { get; }

    /// <summary>合并任务的编辑态；普通文件任务为 <c>null</c>。</summary>
    public MergeJob? Merge { get; }

    public bool IsMerge => Merge is not null;

    public bool CanEditMerge => IsMerge && Status != BatchStatus.Running;

    public ObservableCollection<TaskLogEntryViewModel> Logs { get; } = new();

    public DateTime? StartedAt { get; set; }

    public DateTime? FinishedAt { get; set; }

    public bool HasLogs => Logs.Count > 0;

    public int LogCount => Logs.Count;

    public string DurationText
    {
        get
        {
            if (StartedAt is not { } started)
            {
                return string.Empty;
            }

            var span = (FinishedAt ?? DateTime.Now) - started;
            if (span < TimeSpan.Zero)
            {
                span = TimeSpan.Zero;
            }

            return span.TotalSeconds < 60
                ? $"{span.TotalSeconds:0.0}s"
                : $"{(int)span.TotalMinutes:00}:{span.Seconds:00}";
        }
    }

    /// <summary>
    /// 每完成一步后刷新剩余时间（U8）。至少一步且平均单步 ≥1.5 秒才给出数字，
    /// 避免逐句合成的短步骤让 ETA 来回跳。
    /// </summary>
    public void UpdateEta(double completedSteps, int totalSteps)
    {
        if (Status != BatchStatus.Running || StartedAt is not { } started
            || completedSteps <= 0 || totalSteps <= 0 || completedSteps >= totalSteps)
        {
            EtaText = null;
            return;
        }

        var elapsed = DateTime.Now - started;
        var averageSeconds = elapsed.TotalSeconds / completedSteps;
        if (averageSeconds < 1.5)
        {
            EtaText = null;
            return;
        }

        var remaining = TimeSpan.FromSeconds(averageSeconds * (totalSteps - completedSteps));
        EtaText = remaining.TotalMinutes < 1
            ? _owner.Localize("Queue.EtaSoon")
            : _owner.Localize("Queue.Eta", (int)Math.Round(remaining.TotalMinutes));
    }

    public void AddLog(string message, TaskLogLevel level = TaskLogLevel.Info)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        Logs.Add(new TaskLogEntryViewModel(DateTime.Now, message, level));
        OnPropertyChanged(nameof(HasLogs));
        OnPropertyChanged(nameof(LogCount));
    }

    public void ClearLogs()
    {
        Logs.Clear();
        StartedAt = null;
        FinishedAt = null;
        OnPropertyChanged(nameof(HasLogs));
        OnPropertyChanged(nameof(LogCount));
        OnPropertyChanged(nameof(DurationText));
    }

    [RelayCommand]
    private void ShowLog() => _owner.OpenTaskLog(this);

    /// <summary>从队列恢复编辑：重新打开合并窗口并带入该任务的参数。</summary>
    [RelayCommand]
    private void EditMerge() => _owner.EditMergeTask(this);

    public IBrush AccentBrush => FileVisuals.Accent(Type);
    public IBrush StatusBrush => FileVisuals.Status(Status);
    public bool IsRunning => Status == BatchStatus.Running;
    public bool IsDone => Status == BatchStatus.Done;
    public bool IsPending => Status == BatchStatus.Pending;
    public bool IsFailed => Status == BatchStatus.Failed;
    public bool IsStale => Status == BatchStatus.Stale;
    public bool IsCancelled => Status == BatchStatus.Cancelled;
    public bool CanDrag => Status != BatchStatus.Running;
    public bool CanRemove => Status != BatchStatus.Running;

    public string StatusLabel => Status switch
    {
        BatchStatus.Running => _owner.Localize("Status.Running"),
        BatchStatus.Done => _owner.Localize("Status.Done"),
        BatchStatus.Failed => _owner.Localize("Status.Failed"),
        BatchStatus.Stale => _owner.Localize("Status.Stale"),
        BatchStatus.Cancelled => _owner.Localize("Status.Cancelled"),
        _ => _owner.Localize("Status.Pending")
    };

    public string StepInfo
    {
        get
        {
            var current = Steps.FirstOrDefault(s => s.Status == QueueStepStatus.Running)
                          ?? Steps.FirstOrDefault(s => s.Status == QueueStepStatus.Pending);

            if (Status == BatchStatus.Done)
            {
                return _owner.Localize("Queue.AllStepsDone");
            }

            if (Status is (BatchStatus.Failed or BatchStatus.Cancelled)
                && !string.IsNullOrWhiteSpace(FailureSummary))
            {
                return FailureSummary!;
            }

            if (Status == BatchStatus.Running && current is not null)
            {
                return _owner.Localize("Queue.StepInfo", Steps.IndexOf(current) + 1, Steps.Count, current.Label);
            }

            if (current is not null)
            {
                return _owner.Localize("Queue.PendingInfo", current.Label, Steps.Count);
            }

            return _owner.Localize("Queue.Waiting");
        }
    }

    [RelayCommand]
    private void RemoveTask() => _owner.RemoveTask(this);

    /// <summary>把失败 / 取消的任务重新排到队首并重置步骤状态。</summary>
    [RelayCommand(CanExecute = nameof(CanRetry))]
    private void Retry() => _owner.RetryTask(this);

    public bool CanRetry => Status is BatchStatus.Failed or BatchStatus.Cancelled;

    public void Refresh()
    {
        if (Status != BatchStatus.Running)
        {
            EtaText = null;
        }

        OnPropertyChanged(nameof(StepInfo));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsDone));
        OnPropertyChanged(nameof(IsPending));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(IsStale));
        OnPropertyChanged(nameof(IsCancelled));
        OnPropertyChanged(nameof(CanRetry));
        RetryCommand.NotifyCanExecuteChanged();
    }

    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(StepInfo));

        foreach (var step in Steps)
        {
            step.NotifyLanguageChanged();
        }
    }
}