using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Core;

namespace Subline.ViewModels;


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
        nameof(IsPending), nameof(IsFailed), nameof(IsStale), nameof(CanDrag), nameof(CanRemove))]
    private BatchStatus _status;

    [ObservableProperty]
    private double _progress;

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
    public bool CanDrag => Status != BatchStatus.Running;
    public bool CanRemove => Status != BatchStatus.Running;

    public string StatusLabel => Status switch
    {
        BatchStatus.Running => _owner.Localize("Status.Running"),
        BatchStatus.Done => _owner.Localize("Status.Done"),
        BatchStatus.Failed => _owner.Localize("Status.Failed"),
        BatchStatus.Stale => _owner.Localize("Status.Stale"),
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