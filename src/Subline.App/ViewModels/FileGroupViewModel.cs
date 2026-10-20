using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Core;

namespace Subline.ViewModels;

public sealed partial class FileGroupViewModel : ObservableObject
{
    private readonly MainViewModel _owner;
    private bool _syncing;

    [ObservableProperty]
    private BatchFileItemViewModel? _selectedFile;

    public FileGroupViewModel(MainViewModel owner, BatchFileType type, IEnumerable<BatchFileItemViewModel> files)
    {
        _owner = owner;
        Type = type;
        foreach (var file in files)
        {
            Files.Add(file);
        }
    }

    public BatchFileType Type { get; }
    public ObservableCollection<BatchFileItemViewModel> Files { get; } = new();

    public string TypeKey => Type switch
    {
        BatchFileType.Video => "video",
        BatchFileType.Audio => "audio",
        _ => "subtitle"
    };

    public string Label => _owner.Localize(FileVisuals.LabelKey(Type));

    public IBrush AccentBrush => FileVisuals.Accent(Type);
    public string DoneText => _owner.Localize("Group.Done",
        Files.Count(f => f.Status == BatchStatus.Done), Files.Count);

    public void NotifyLanguageChanged() => OnPropertyChanged(nameof(Label));

    public void SyncSelection(BatchFileItemViewModel? file)
    {
        _syncing = true;
        SelectedFile = file;
        _syncing = false;
    }

    public void NotifyCounts() => OnPropertyChanged(nameof(DoneText));

    [RelayCommand]
    private void OpenParams() => _owner.SelectGroupParams(Type);

    partial void OnSelectedFileChanged(BatchFileItemViewModel? value)
    {
        if (_syncing || value is null)
        {
            return;
        }

        _owner.SelectFileFromRow(value);
    }
}