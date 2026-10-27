using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Core;

namespace Subline.ViewModels;

public sealed class OpChipViewModel
{
    public OpChipViewModel(string label)
    {
        Label = label;
    }

    public string Label { get; }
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

    public string TypeLabel => _owner.Localize(FileVisuals.LabelKey(Type));

    public IBrush AccentBrush => FileVisuals.Accent(Type);
    public IBrush IconBackground => FileVisuals.IconBackground(Type);
    public IBrush IconBorder => FileVisuals.IconBorder(Type);
    public IBrush StatusBrush => FileVisuals.Status(Status);

    public string MetaText => $"{Size} · {Duration} · {Info}";
    public bool HasOverrides => Overrides.Count > 0;
    public string OverrideBadge => _owner.Localize("Override.Badge", Overrides.Count);

    /// <summary>只有字幕文件在列表里提供「编辑字幕」入口，音视频行不显示该按钮。</summary>
    public bool CanEditSubtitle => Type == BatchFileType.Subtitle;

    public string StatusLabel => Status switch
    {
        BatchStatus.Running => _owner.Localize("Status.Running"),
        BatchStatus.Done => _owner.Localize("Status.Done"),
        BatchStatus.Failed => _owner.Localize("Status.Failed"),
        BatchStatus.Stale => _owner.Localize("Status.Stale"),
        BatchStatus.Cancelled => _owner.Localize("Status.Cancelled"),
        _ => _owner.Localize("Status.Pending")
    };

    public bool IsPending => Status == BatchStatus.Pending;
    public bool IsRunning => Status == BatchStatus.Running;
    public bool IsDone => Status == BatchStatus.Done;
    public bool IsFailed => Status == BatchStatus.Failed;
    public bool IsStale => Status == BatchStatus.Stale;
    public bool IsCancelled => Status == BatchStatus.Cancelled;

    [RelayCommand]
    private void Select() => _owner.SelectFileFromRow(this);

    [RelayCommand]
    private void Enqueue() => _owner.EnqueueSingle(this);

    /// <summary>在独立窗口里编辑该文件的字幕产物。</summary>
    [RelayCommand]
    private void EditSubtitle() => _owner.EditSubtitle(this);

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

        var definitions = ParamSchema.For(Type).ToDictionary(section => section.OpKey);
        foreach (var opKey in _owner.GetSectionOrder(Type))
        {
            if (!definitions.TryGetValue(opKey, out var section) || section.IsAdvanced)
            {
                continue;
            }

            var isOn = Overrides.Ops.TryGetValue(section.OpKey, out var overridden)
                ? overridden
                : group.Ops.GetValueOrDefault(section.OpKey);

            if (!isOn)
            {
                continue;
            }

            var label = _owner.Localize(section.LabelKey);
            if (section.OpKey == "extractSegments")
            {
                var count = (Overrides.Segments ?? group.Segments).Count;
                label = _owner.Localize("Chip.Segments", count);
            }

            Chips.Add(new OpChipViewModel(label));
        }
    }

    public void NotifyOverridesChanged()
    {
        OnPropertyChanged(nameof(HasOverrides));
        OnPropertyChanged(nameof(OverrideBadge));
    }

    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(TypeLabel));
        OnPropertyChanged(nameof(StatusLabel));
        OnPropertyChanged(nameof(OverrideBadge));
    }
}