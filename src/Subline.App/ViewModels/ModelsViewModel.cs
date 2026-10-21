using System.Collections.ObjectModel;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Ai.Models;
using Subline.Localization;
using Subline.Services;

namespace Subline.ViewModels;

public enum ModelsTab
{
    Local,
    Api
}

public sealed partial class ModelsViewModel : ObservableObject
{
    private readonly Localizer _localizer;
    private readonly IModelInstaller _installer;
    private readonly IUiDispatcher _dispatcher;
    private readonly Action<string> _notify;
    private readonly Action _close;

    private int _installedCount;
    private long _installedBytes;

    public ModelsViewModel(IModelInstaller installer, Localizer localizer, IUiDispatcher dispatcher,
        Action<string> notify, Action close)
    {
        _installer = installer;
        _localizer = localizer;
        _dispatcher = dispatcher;
        _notify = notify;
        _close = close;

        LocalModels = new ObservableCollection<LocalModelViewModel>(
            ModelCatalog.All.Select(model =>
                new LocalModelViewModel(model, installer, localizer, dispatcher, notify,
                    RefreshStates)));
        RefreshStateCounters();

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

    public string LocalHint => _localizer.Format("Models.Local.Hint", _installer.ModelsRoot);

    public string ApiHint => _localizer.Get("Models.Api.Hint");

    public string CloseText => _localizer.Get("Models.Close");

    public string EndpointLabel => _localizer.Get("Models.Api.Endpoint");

    public string ModelLabel => _localizer.Get("Models.Api.Model");

    public string ApiKeyLabel => _localizer.Get("Models.Api.Key");

    public string TestText => _localizer.Get("Models.Api.Test");

    public string StorageText => _localizer.Format("Models.Local.Storage", _installedCount,
        FormatSize(_installedBytes));

    [RelayCommand]
    private void SelectTab(string? key)
        => ActiveTab = key == "api" ? ModelsTab.Api : ModelsTab.Local;

    [RelayCommand]
    private void Close() => _close();

    public void RefreshStates()
    {
        foreach (var model in LocalModels)
        {
            model.RefreshState();
        }

        RefreshStateCounters();
        OnPropertyChanged(nameof(StorageText));
    }

    private void RefreshStateCounters()
    {
        _installedCount = LocalModels.Count(m => m.IsInstalled);
        _installedBytes = _installer.GetInstalledSize();
    }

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

    internal static string FormatSize(long bytes) => bytes switch
    {
        >= 1024L * 1024L * 1024L => $"{bytes / 1024d / 1024d / 1024d:0.0} GB",
        >= 1024L * 1024L => $"{bytes / 1024d / 1024d:0.##} MB",
        >= 1024L => $"{bytes / 1024d:0.#} KB",
        _ => $"{bytes} B"
    };
}

public enum LocalModelState
{
    NotInstalled,
    Downloading,
    Installed,
    Failed
}

public sealed partial class LocalModelViewModel : ObservableObject
{
    private static readonly IBrush OkBrush = new SolidColorBrush(Color.Parse("#3DDC97"));
    private static readonly IBrush IdleBrush = new SolidColorBrush(Color.Parse("#8B93A4"));
    private static readonly IBrush AccentBrush = new SolidColorBrush(Color.Parse("#5B8CFF"));
    private static readonly IBrush WarnBrush = new SolidColorBrush(Color.Parse("#F5B942"));

    private readonly ModelDescriptor _descriptor;
    private readonly IModelInstaller _installer;
    private readonly Localizer _localizer;
    private readonly IUiDispatcher _dispatcher;
    private readonly Action<string> _notify;
    private readonly Action _onChanged;

    private CancellationTokenSource? _downloadCts;

    public LocalModelViewModel(ModelDescriptor descriptor, IModelInstaller installer, Localizer localizer,
        IUiDispatcher dispatcher, Action<string> notify, Action onChanged)
    {
        _descriptor = descriptor;
        _installer = installer;
        _localizer = localizer;
        _dispatcher = dispatcher;
        _notify = notify;
        _onChanged = onChanged;
        _state = installer.IsInstalled(descriptor)
            ? LocalModelState.Installed
            : LocalModelState.NotInstalled;
        _selectedDevice = DeviceOptions[2];
    }

    public ModelDescriptor Descriptor => _descriptor;

    public string Name => _descriptor.Name;

    public string Priority => _descriptor.Priority;

    public string LanguagesText => string.Join(" · ",
        _descriptor.Languages.Select(code => _localizer.Get($"Lang.{code}")));

    public string Description => _descriptor.GetDescription(_localizer.Current.ToCultureName());

    public string QuantizationText => _descriptor.Quantization;

    public string SizeText => ModelsViewModel.FormatSize(_descriptor.SizeBytes);

    public IReadOnlyList<string> DeviceOptions { get; } = new[] { "GPU 0", "GPU 1", "CPU" };

    public string KindText => _localizer.Get(_descriptor.IsStreaming
        ? "Models.Kind.Streaming"
        : "Models.Kind.Offline");

    public string DeviceLabel => _localizer.Get("Models.Local.Device");

    public string StatusText => State switch
    {
        LocalModelState.Installed => _localizer.Get("Models.State.Installed"),
        LocalModelState.Downloading => _localizer.Get("Models.State.Downloading"),
        LocalModelState.Failed => _localizer.Get("Models.State.Failed"),
        _ => _localizer.Get("Models.State.NotInstalled")
    };

    public string ActionText => State switch
    {
        LocalModelState.Downloading => _localizer.Get("Models.Action.Cancel"),
        LocalModelState.Installed => _localizer.Get("Models.Action.Delete"),
        LocalModelState.Failed => _localizer.Get("Models.Action.Retry"),
        _ => _localizer.Get("Models.Action.Download")
    };

    public IBrush StateBrush => State switch
    {
        LocalModelState.Installed => OkBrush,
        LocalModelState.Downloading => AccentBrush,
        LocalModelState.Failed => WarnBrush,
        _ => IdleBrush
    };

    public bool IsInstalled => State == LocalModelState.Installed;

    public bool IsDownloading => State == LocalModelState.Downloading;

    public string ProgressText => IsExtracting
        ? _localizer.Get("Models.Progress.Extracting")
        : _localizer.Format("Models.Progress.Format", ModelsViewModel.FormatSize(ReceivedBytes),
            ModelsViewModel.FormatSize(TotalBytes));

    public string PercentText => $"{(int)Math.Round(Progress)}%";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(ActionText))]
    [NotifyPropertyChangedFor(nameof(StateBrush))]
    [NotifyPropertyChangedFor(nameof(IsInstalled))]
    [NotifyPropertyChangedFor(nameof(IsDownloading))]
    private LocalModelState _state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText))]
    private double _progress;

    [ObservableProperty]
    private long _receivedBytes;

    [ObservableProperty]
    private long _totalBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private bool _isExtracting;

    [ObservableProperty]
    private string _selectedDevice;

    [RelayCommand(AllowConcurrentExecutions = true)]
    private async Task ToggleAsync()
    {
        switch (State)
        {
            case LocalModelState.Downloading:
                _downloadCts?.Cancel();
                return;
            case LocalModelState.Installed:
                await DeleteAsync().ConfigureAwait(true);
                return;
        }

        await DownloadAsync().ConfigureAwait(true);
    }

    private async Task DownloadAsync()
    {
        if (_downloadCts is not null)
        {
            return;
        }

        _downloadCts = new CancellationTokenSource();
        IsExtracting = false;
        Progress = 0;
        ReceivedBytes = 0;
        TotalBytes = _descriptor.SizeBytes;
        State = LocalModelState.Downloading;
        _notify(_localizer.Format("Models.Toast.DownloadStarted", Name));

        var progress = new Progress<ModelInstallProgress>(value => _dispatcher.Post(() =>
        {
            ReceivedBytes = value.ReceivedBytes;
            TotalBytes = value.TotalBytes > 0 ? value.TotalBytes : _descriptor.SizeBytes;
            IsExtracting = value.Stage == ModelInstallStage.Extracting;
            Progress = IsExtracting ? 100 : value.Percent;
        }));

        try
        {
            await _installer.InstallAsync(_descriptor, progress, _downloadCts.Token).ConfigureAwait(true);
            State = LocalModelState.Installed;
            Progress = 100;
            _notify(_localizer.Format("Models.Toast.Downloaded", Name));
        }
        catch (OperationCanceledException)
        {
            State = LocalModelState.NotInstalled;
            Progress = 0;
            _notify(_localizer.Get("Models.Toast.Canceled"));
        }
        catch (Exception ex)
        {
            State = LocalModelState.Failed;
            Progress = 0;
            _notify(_localizer.Format("Models.Toast.DownloadFailed", Name, ex.Message));
        }
        finally
        {
            _downloadCts.Dispose();
            _downloadCts = null;
            IsExtracting = false;
            RaiseStorageChanged();
        }
    }

    private async Task DeleteAsync()
    {
        try
        {
            await _installer.DeleteAsync(_descriptor, CancellationToken.None).ConfigureAwait(true);
            State = LocalModelState.NotInstalled;
            Progress = 0;
            _notify(_localizer.Format("Models.Toast.Deleted", Name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _notify(_localizer.Format("Models.Toast.DeleteFailed", Name, ex.Message));
        }
        finally
        {
            RaiseStorageChanged();
        }
    }

    public void RefreshState()
    {
        if (State == LocalModelState.Downloading)
        {
            return;
        }

        State = _installer.IsInstalled(_descriptor)
            ? LocalModelState.Installed
            : LocalModelState.NotInstalled;
    }

    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(DeviceLabel));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(LanguagesText));
        OnPropertyChanged(nameof(Description));
    }

    private void RaiseStorageChanged() => _onChanged();
}public enum ApiProviderState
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