using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Localization;

namespace Subline.ViewModels;

public enum ModelsTab
{
    Local,
    Api
}

public sealed partial class ModelsViewModel : ObservableObject
{
    private readonly Localizer _localizer;
    private readonly Action<string> _notify;
    private readonly Action _close;

    public ModelsViewModel(Localizer localizer, Action<string> notify, Action close)
    {
        _localizer = localizer;
        _notify = notify;
        _close = close;

        LocalModels = new ObservableCollection<LocalModelViewModel>
        {
            new("Faster-Whisper large-v3", "Models.Kind.Asr", "3.1 GB", "4.6 GB",
                LocalModelState.Loaded, localizer, notify),
            new("Qwen2.5-14B-Instruct", "Models.Kind.Proofread", "8.2 GB", "11.4 GB",
                LocalModelState.Downloaded, localizer, notify),
            new("Qwen2.5-14B-Instruct", "Models.Kind.Translate", "8.2 GB", "11.4 GB",
                LocalModelState.Downloading, localizer, notify),
            new("CosyVoice2-0.5B", "Models.Kind.Tts", "1.4 GB", "2.2 GB",
                LocalModelState.NotDownloaded, localizer, notify)
        };

        ApiProviders = new ObservableCollection<ApiProviderViewModel>
        {
            new("DeepSeek", "https://api.deepseek.com/v1", "deepseek-chat", localizer, notify),
            new("OpenAI", "https://api.openai.com/v1", "gpt-4o-mini", localizer, notify),
            new("阿里云百炼", "https://dashscope.aliyuncs.com/compatible-mode/v1", "qwen-plus",
                localizer, notify)
        };
    }

    public ObservableCollection<LocalModelViewModel> LocalModels { get; }

    public ObservableCollection<ApiProviderViewModel> ApiProviders { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLocalTabActive))]
    [NotifyPropertyChangedFor(nameof(IsApiTabActive))]
    private ModelsTab _activeTab = ModelsTab.Local;

    public bool IsLocalTabActive => ActiveTab == ModelsTab.Local;

    public bool IsApiTabActive => ActiveTab == ModelsTab.Api;

    public string Title => _localizer.Get("Models.Title");

    public string Subtitle => _localizer.Get("Models.Subtitle");

    public string LocalTabText => _localizer.Get("Models.Tab.Local");

    public string ApiTabText => _localizer.Get("Models.Tab.Api");

    public string LocalHint => _localizer.Get("Models.Local.Hint");

    public string ApiHint => _localizer.Get("Models.Api.Hint");

    public string CloseText => _localizer.Get("Models.Close");

    public string EndpointLabel => _localizer.Get("Models.Api.Endpoint");

    public string ModelLabel => _localizer.Get("Models.Api.Model");

    public string ApiKeyLabel => _localizer.Get("Models.Api.Key");

    public string TestText => _localizer.Get("Models.Api.Test");

    public string StorageText => _localizer.Format("Models.Local.Storage", "9.4 GB");

    [RelayCommand]
    private void SelectTab(string? key)
        => ActiveTab = key == "api" ? ModelsTab.Api : ModelsTab.Local;

    [RelayCommand]
    private void Close() => _close();

    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(LocalTabText));
        OnPropertyChanged(nameof(ApiTabText));
        OnPropertyChanged(nameof(LocalHint));
        OnPropertyChanged(nameof(ApiHint));
        OnPropertyChanged(nameof(CloseText));
        OnPropertyChanged(nameof(EndpointLabel));
        OnPropertyChanged(nameof(ModelLabel));
        OnPropertyChanged(nameof(ApiKeyLabel));
        OnPropertyChanged(nameof(TestText));
        OnPropertyChanged(nameof(StorageText));

        foreach (var model in LocalModels)
        {
            model.NotifyLanguageChanged();
        }

        foreach (var provider in ApiProviders)
        {
            provider.NotifyLanguageChanged();
        }
    }
}

public enum LocalModelState
{
    Loaded,
    Downloaded,
    NotDownloaded,
    Downloading
}

public sealed partial class LocalModelViewModel : ObservableObject
{
    private static readonly IBrush OkBrush = new SolidColorBrush(Color.Parse("#3DDC97"));
    private static readonly IBrush IdleBrush = new SolidColorBrush(Color.Parse("#8B93A4"));
    private static readonly IBrush AccentBrush = new SolidColorBrush(Color.Parse("#5B8CFF"));

    private readonly Localizer _localizer;
    private readonly Action<string> _notify;
    private readonly string _kindKey;
    private readonly string _memory;

    public LocalModelViewModel(string name, string kindKey, string size, string memory,
        LocalModelState state, Localizer localizer, Action<string> notify)
    {
        Name = name;
        _kindKey = kindKey;
        SizeText = size;
        _memory = memory;
        _state = state;
        _progress = state == LocalModelState.Downloading ? 42 : 0;
        _localizer = localizer;
        _notify = notify;
        _selectedDevice = DeviceOptions[0];
    }

    public string Name { get; }

    public string SizeText { get; }

    public System.Collections.Generic.IReadOnlyList<string> DeviceOptions { get; } =
        new[] { "GPU 0", "GPU 1", "CPU" };

    public string KindText => _localizer.Get(_kindKey);

    public string DeviceLabel => _localizer.Get("Models.Local.Device");

    public string StatusText => State switch
    {
        LocalModelState.Loaded => _localizer.Get("Models.Local.Loaded"),
        LocalModelState.Downloaded => _localizer.Get("Models.Local.Ready"),
        LocalModelState.Downloading => _localizer.Get("Models.Local.Downloading"),
        _ => _localizer.Get("Models.Local.Missing")
    };

    public string MemoryText => State == LocalModelState.Loaded
        ? _localizer.Format("Models.Local.Memory", _memory)
        : "—";

    public string ActionText => State switch
    {
        LocalModelState.Loaded => _localizer.Get("Models.Local.Unload"),
        LocalModelState.Downloaded => _localizer.Get("Models.Local.Load"),
        LocalModelState.Downloading => _localizer.Get("Models.Local.Downloading"),
        _ => _localizer.Get("Models.Local.Download")
    };

    public IBrush StateBrush => State switch
    {
        LocalModelState.Loaded => OkBrush,
        LocalModelState.Downloading => AccentBrush,
        _ => IdleBrush
    };

    public bool IsLoaded => State == LocalModelState.Loaded;

    public bool IsDownloading => State == LocalModelState.Downloading;

    public bool CanToggle => State != LocalModelState.Downloading;

    public string ProgressText => $"{(int)System.Math.Round(Progress)}%";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(MemoryText))]
    [NotifyPropertyChangedFor(nameof(ActionText))]
    [NotifyPropertyChangedFor(nameof(StateBrush))]
    [NotifyPropertyChangedFor(nameof(IsLoaded))]
    [NotifyPropertyChangedFor(nameof(IsDownloading))]
    [NotifyPropertyChangedFor(nameof(CanToggle))]
    private LocalModelState _state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private double _progress;

    [ObservableProperty]
    private string _selectedDevice;

    [RelayCommand]
    private void Toggle()
    {
        switch (State)
        {
            case LocalModelState.Loaded:
                State = LocalModelState.Downloaded;
                _notify(_localizer.Format("Models.Toast.Unloaded", Name));
                break;
            case LocalModelState.Downloaded:
                State = LocalModelState.Loaded;
                _notify(_localizer.Format("Models.Toast.Loaded", Name));
                break;
            case LocalModelState.NotDownloaded:
                Progress = 42;
                State = LocalModelState.Downloading;
                _notify(_localizer.Format("Models.Toast.DownloadStarted", Name));
                break;
        }
    }

    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(DeviceLabel));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(MemoryText));
        OnPropertyChanged(nameof(ActionText));
    }
}

public enum ApiProviderState
{
    NotConfigured,
    Ready,
    Failed
}

public sealed partial class ApiProviderViewModel : ObservableObject
{
    private static readonly IBrush OkBrush = new SolidColorBrush(Color.Parse("#3DDC97"));
    private static readonly IBrush IdleBrush = new SolidColorBrush(Color.Parse("#8B93A4"));
    private static readonly IBrush WarnBrush = new SolidColorBrush(Color.Parse("#F5B942"));

    private readonly Localizer _localizer;
    private readonly Action<string> _notify;

    public ApiProviderViewModel(string name, string endpoint, string modelName,
        Localizer localizer, Action<string> notify)
    {
        Name = name;
        _endpoint = endpoint;
        _modelName = modelName;
        _localizer = localizer;
        _notify = notify;
    }

    public string Name { get; }

    [ObservableProperty]
    private string _endpoint;

    [ObservableProperty]
    private string _apiKey = string.Empty;

    [ObservableProperty]
    private string _modelName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(StateBrush))]
    [NotifyPropertyChangedFor(nameof(IsReady))]
    private ApiProviderState _state;

    public string StatusText => State switch
    {
        ApiProviderState.Ready => _localizer.Get("Models.Api.Ready"),
        ApiProviderState.Failed => _localizer.Get("Models.Api.Failed"),
        _ => _localizer.Get("Models.Api.Missing")
    };

    public IBrush StateBrush => State switch
    {
        ApiProviderState.Ready => OkBrush,
        ApiProviderState.Failed => WarnBrush,
        _ => IdleBrush
    };

    public bool IsReady => State == ApiProviderState.Ready;

    public string EndpointLabel => _localizer.Get("Models.Api.Endpoint");

    public string ModelLabel => _localizer.Get("Models.Api.Model");

    public string ApiKeyLabel => _localizer.Get("Models.Api.Key");

    public string TestText => _localizer.Get("Models.Api.Test");

    [RelayCommand]
    private void Test()
    {
        if (string.IsNullOrWhiteSpace(ApiKey))
        {
            State = ApiProviderState.NotConfigured;
            _notify(_localizer.Get("Models.Toast.KeyRequired"));
            return;
        }

        if (!Uri.TryCreate(Endpoint, UriKind.Absolute, out _))
        {
            State = ApiProviderState.Failed;
            _notify(_localizer.Format("Models.Toast.ConnectFailed", Name));
            return;
        }

        State = ApiProviderState.Ready;
        _notify(_localizer.Format("Models.Toast.Connected", Name));
    }

    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(EndpointLabel));
        OnPropertyChanged(nameof(ModelLabel));
        OnPropertyChanged(nameof(ApiKeyLabel));
        OnPropertyChanged(nameof(TestText));
    }
}