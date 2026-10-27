using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Core;
using Subline.Localization;
using Subline.Services;

namespace Subline.ViewModels;

/// <summary>「添加平台」窗口：只收集表单，真正落库由 <see cref="ModelsViewModel"/> 完成。</summary>
public sealed partial class AddProviderViewModel : ObservableObject
{
    private readonly Localizer _localizer;

    public AddProviderViewModel(Localizer localizer)
    {
        _localizer = localizer;
        _name = localizer.Get("Models.Api.Custom");
        _endpoint = "https://api.openai.com/v1";
        _modelName = "gpt-4o-mini";
    }

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _endpoint;

    [ObservableProperty]
    private string _modelName;

    /// <summary>只写不读：窗口关闭后只把明文交给调用方去加密保存。</summary>
    [ObservableProperty]
    private string _apiKeyDraft = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorText;

    /// <summary>窗口请求关闭：<c>true</c> 表示确认，<c>false</c> 表示取消。</summary>
    public event EventHandler<bool>? CloseRequested;

    /// <summary>确认后的结果；取消或校验失败时为 <c>null</c>。</summary>
    public ProviderDraft? Draft { get; private set; }

    public bool HasError => !string.IsNullOrEmpty(ErrorText);

    public string Title => _localizer.Get("Models.Api.Add");

    public string NameLabel => _localizer.Get("Models.Api.Name");

    public string EndpointLabel => _localizer.Get("Models.Api.Endpoint");

    public string ModelLabel => _localizer.Get("Models.Api.Model");

    public string ApiKeyLabel => _localizer.Get("Models.Api.Key");

    public string ApiKeyHint => _localizer.Get("Models.Api.KeyHint");

    public string ConfirmText => _localizer.Get("Common.Add");

    public string CancelText => _localizer.Get("Common.Cancel");

    [RelayCommand]
    private void Confirm()
    {
        if (string.IsNullOrWhiteSpace(Name) || string.IsNullOrWhiteSpace(ModelName))
        {
            ErrorText = _localizer.Get("Models.Api.FieldRequired");
            return;
        }

        var endpoint = (Endpoint ?? string.Empty).Trim();
        if (!Uri.TryCreate(endpoint, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            ErrorText = _localizer.Get("Models.Api.InvalidEndpoint");
            return;
        }

        Draft = new ProviderDraft(new LlmProviderProfile
        {
            Name = Name.Trim(),
            Endpoint = endpoint,
            Model = ModelName.Trim(),
        }, string.IsNullOrWhiteSpace(ApiKeyDraft) ? null : ApiKeyDraft.Trim());

        ErrorText = null;
        CloseRequested?.Invoke(this, true);
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke(this, false);
}
