using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Core;
using Subline.Localization;

namespace Subline.ViewModels;

/// <summary>「添加提示词」窗口：收集名称 / 分类 / 内容，保存由 <see cref="ModelsViewModel"/> 完成。</summary>
public sealed partial class AddPromptViewModel : ObservableObject
{
    private readonly Localizer _localizer;

    public AddPromptViewModel(Localizer localizer, PromptCategory? category = null)
    {
        _localizer = localizer;
        _name = localizer.Get("Models.Prompts.NewName");

        CategoryOptions = new ObservableCollection<PromptCategoryOption>
        {
            new(PromptCategory.Proofread, localizer.Get("Prompt.Category.Proofread")),
            new(PromptCategory.ProofreadTranslate, localizer.Get("Prompt.Category.ProofreadTranslate"))
        };

        _selectedCategory = CategoryOptions.First(option => option.Value == (category ?? PromptCategory.Proofread));
    }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _content = string.Empty;

    [ObservableProperty]
    private PromptCategoryOption? _selectedCategory;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorText;

    public ObservableCollection<PromptCategoryOption> CategoryOptions { get; }

    /// <summary>窗口请求关闭：<c>true</c> 表示确认，<c>false</c> 表示取消。</summary>
    public event EventHandler<bool>? CloseRequested;

    /// <summary>确认后的结果；取消或校验失败时为 <c>null</c>。</summary>
    public PromptTemplate? Draft { get; private set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorText);

    public string Title => _localizer.Get("Models.Prompts.Add");

    public string NameLabel => _localizer.Get("Models.Prompts.Name");

    public string CategoryLabel => _localizer.Get("Models.Prompts.Category");

    public string ContentLabel => _localizer.Get("Models.Prompts.Content");

    public string ConfirmText => _localizer.Get("Common.Add");

    public string CancelText => _localizer.Get("Common.Cancel");

    [RelayCommand]
    private void Confirm()
    {
        if (string.IsNullOrWhiteSpace(Name))
        {
            ErrorText = _localizer.Get("Models.Prompts.NameRequired");
            return;
        }

        Draft = new PromptTemplate($"prompt-{Guid.NewGuid():N}", Name.Trim(),
            SelectedCategory?.Value ?? PromptCategory.Proofread, Content ?? string.Empty);

        ErrorText = null;
        CloseRequested?.Invoke(this, true);
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, false);
}
