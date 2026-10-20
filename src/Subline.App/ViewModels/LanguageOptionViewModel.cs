using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Localization;

namespace Subline.ViewModels;

public sealed partial class LanguageOptionViewModel : ObservableObject
{
    private readonly Action<AppLanguage> _select;

    public LanguageOptionViewModel(AppLanguage language, Action<AppLanguage> select)
    {
        Language = language;
        _select = select;
    }

    public AppLanguage Language { get; }

    public string CultureName => Language.ToCultureName();

    public string Display => Language.ToDisplayName();

    [ObservableProperty]
    private bool _isSelected;

    [RelayCommand]
    private void Select() => _select(Language);
}