using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Core;

namespace Subline.ViewModels;

public sealed class OpChipViewModel
{
    public OpChipViewModel(string label, bool isOn)
    {
        Label = label;
        IsOn = isOn;
    }

    public string Label { get; }
    public bool IsOn { get; }
}

public sealed partial class BatchFileItemViewModel : ObservableObject
{
    private readonly MainViewModel _owner;

    [ObservableProperty]
    private bool _isChecked;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private BatchStatus _status;

    [ObservableProperty]
    private double _progress;

    public BatchFileItemViewModel(BatchFileData data, FileOverrides overrides, MainViewModel owner)
    {
        _owner = owner;
        Id = data.Id;
        Name = data.Name;
        Type = data.Type;
        Size = data.Size;
        Duration = data.Duration;
        Info = data.Info;
        Overrides = overrides;
        _status = data.Status;
        _progress = data.Progress;
    }

    public string Id { get; }
    public string? SourcePath { get; init; }
    public string Name { get; }
    public BatchFileType Type { get; }
    public string Size { get; }
    public string Duration { get; }
    public string Info { get; }
    public FileOverrides Overrides { get; }

    public ObservableCollection<OpChipViewModel> Chips { get; } = new();

    public string TypeLabel => FileVisuals.Label(Type);

    public IBrush AccentBrush => FileVisuals.Accent(Type);
    public IBrush IconBackground => FileVisuals.IconBackground(Type);
    public IBrush IconBorder => FileVisuals.IconBorder(Type);
    public IBrush StatusBrush => FileVisuals.Status(Status);

    public string MetaText => $"{Size} · {Duration} · {Info}";
    public bool HasOverrides => Overrides.Count > 0;
    public string OverrideBadge => $"{Overrides.Count} 项覆盖";

    public string StatusLabel => Status switch
    {
        BatchStatus.Running => "运行中",
        BatchStatus.Done => "已完成",
        BatchStatus.Failed => "失败",
        BatchStatus.Stale => "待更新",
        _ => "排队中"
    };

    public bool IsPending => Status == BatchStatus.Pending;
    public bool IsRunning => Status == BatchStatus.Running;
    public bool IsDone => Status == BatchStatus.Done;
    public bool IsFailed => Status == BatchStatus.Failed;
    public bool IsStale => Status == BatchStatus.Stale;

    [RelayCommand]
    private void Select() => _owner.SelectFileFromRow(this);

    [RelayCommand]
    private void Enqueue() => _owner.EnqueueSingle(this);

    partial void OnIsCheckedChanged(bool value) => _owner.OnFileCheckChanged();

    partial void OnStatusChanged(BatchStatus value)
    {
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(IsPending));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsDone));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(IsStale));
    }

    public void RefreshChips(ParameterSet group)
    {
        Chips.Clear();
        foreach (var section in ParamSchema.For(Type))
        {
            var isOn = Overrides.Ops.TryGetValue(section.OpKey, out var overridden)
                ? overridden
                : group.Ops.GetValueOrDefault(section.OpKey);

            var label = section.Label;
            if (section.OpKey == "extractSegments")
            {
                var count = (Overrides.Segments ?? group.Segments).Count;
                label = $"片段 ×{count}";
            }

            Chips.Add(new OpChipViewModel(label, isOn));
        }
    }

    public void NotifyOverridesChanged()
    {
        OnPropertyChanged(nameof(HasOverrides));
        OnPropertyChanged(nameof(OverrideBadge));
    }
}