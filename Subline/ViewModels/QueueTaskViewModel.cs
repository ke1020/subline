using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Models;

namespace Subline.ViewModels;

public enum QueueStepStatus
{
    Pending,
    Running,
    Done
}

public sealed partial class QueueStepViewModel : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChipText), nameof(IsDone), nameof(IsRunning), nameof(IsPending))]
    private QueueStepStatus _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ChipText))]
    private double _progress;

    public QueueStepViewModel(string label)
    {
        Label = label;
    }

    public string Label { get; }

    public string ChipText => Status switch
    {
        QueueStepStatus.Done => $"✓ {Label}",
        QueueStepStatus.Running => $"● {Label} {Math.Round(Progress)}%",
        _ => $"○ {Label}"
    };

    public bool IsDone => Status == QueueStepStatus.Done;
    public bool IsRunning => Status == QueueStepStatus.Running;
    public bool IsPending => Status == QueueStepStatus.Pending;
}

public sealed partial class QueueTaskViewModel : ObservableObject
{
    private readonly MainViewModel _owner;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusLabel), nameof(StatusBrush), nameof(IsRunning), nameof(IsDone),
        nameof(IsPending), nameof(IsFailed), nameof(IsStale))]
    private BatchStatus _status;

    [ObservableProperty]
    private double _progress;

    [ObservableProperty]
    private int _index;

    [ObservableProperty]
    private bool _canMoveUp;

    [ObservableProperty]
    private bool _canMoveDown;

    public QueueTaskViewModel(string fileId, string name, BatchFileType type,
        IEnumerable<QueueStepViewModel> steps, MainViewModel owner)
    {
        _owner = owner;
        FileId = fileId;
        Name = name;
        Type = type;
        Steps = new ObservableCollection<QueueStepViewModel>(steps);
    }

    public string FileId { get; }
    public string Name { get; }
    public BatchFileType Type { get; }
    public ObservableCollection<QueueStepViewModel> Steps { get; }


    public IBrush AccentBrush => FileVisuals.Accent(Type);
    public IBrush StatusBrush => FileVisuals.Status(Status);
    public bool IsRunning => Status == BatchStatus.Running;
    public bool IsDone => Status == BatchStatus.Done;
    public bool IsPending => Status == BatchStatus.Pending;
    public bool IsFailed => Status == BatchStatus.Failed;
    public bool IsStale => Status == BatchStatus.Stale;

    public string StatusLabel => Status switch
    {
        BatchStatus.Running => "运行中",
        BatchStatus.Done => "已完成",
        BatchStatus.Failed => "失败",
        BatchStatus.Stale => "待更新",
        _ => "排队中"
    };

    public string StepInfo
    {
        get
        {
            var current = Steps.FirstOrDefault(s => s.Status == QueueStepStatus.Running)
                          ?? Steps.FirstOrDefault(s => s.Status == QueueStepStatus.Pending);

            if (Status == BatchStatus.Done)
            {
                return "全部步骤已完成";
            }

            if (Status == BatchStatus.Running && current is not null)
            {
                return $"步骤 {Steps.IndexOf(current) + 1}/{Steps.Count} · {current.Label}";
            }

            if (current is not null)
            {
                return $"待执行 · {current.Label} 等 {Steps.Count} 个步骤";
            }

            return "等待调度";
        }
    }

    [RelayCommand]
    private void MoveUpTask() => _owner.MoveTaskBy(this, -1);

    [RelayCommand]
    private void MoveDownTask() => _owner.MoveTaskBy(this, 1);

    public void Refresh()
    {
        OnPropertyChanged(nameof(StepInfo));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsDone));
        OnPropertyChanged(nameof(IsPending));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(IsStale));
    }
}