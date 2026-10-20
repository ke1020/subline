using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Subline.ViewModels;

public enum PreferencesTab
{
    General,
    Video
}

public sealed partial class PreferencesTabViewModel : ObservableObject
{
    private readonly Func<string, string> _localize;

    public PreferencesTabViewModel(PreferencesTab tab, string labelKey,
        Func<string, string> localize, Action<PreferencesTab> select)
    {
        Tab = tab;
        LabelKey = labelKey;
        _localize = localize;
        SelectCommand = new RelayCommand(() => select(Tab));
    }

    public PreferencesTab Tab { get; }

    public string LabelKey { get; }

    public string Label => _localize(LabelKey);

    public bool IsVideo => Tab == PreferencesTab.Video;

    public IRelayCommand SelectCommand { get; }

    [ObservableProperty]
    private bool _isSelected;

    public void NotifyLanguageChanged() => OnPropertyChanged(nameof(Label));
}