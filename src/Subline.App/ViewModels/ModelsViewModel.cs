using System.Collections.ObjectModel;
using System.Diagnostics;

using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Ai;
using Subline.Ai.Engine;
using Subline.Ai.Models;
using Subline.Core;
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
    private readonly ILlmProfileStore _profiles;
    private readonly ISecretStore _secrets;
    private readonly ILlmClient _llm;
    private readonly LlmOptions _llmOptions;
    private readonly EngineCatalog _engines;
    private readonly IShellService _shell;
    private readonly Action<string> _notify;

    private int _nextProviderIndex;

    /// <summary>当前本地模型类型筛选；null 表示「全部」。</summary>
    private ModelKind? _localKindFilter;

    public ModelsViewModel(IModelInstaller installer, Localizer localizer, IUiDispatcher dispatcher,
        ILlmProfileStore profiles, ISecretStore secrets,
        ILlmClient llm, LlmOptions llmOptions,
        EngineCatalog engines, IShellService shell, Action<string> notify)
    {
        _installer = installer;
        _localizer = localizer;
        _dispatcher = dispatcher;
        _profiles = profiles;
        _secrets = secrets;
        _llm = llm;
        _llmOptions = llmOptions;
        _engines = engines;
        _shell = shell;
        _notify = notify;

        LocalModels = new ObservableCollection<LocalModelViewModel>(
            ModelCatalog.All.Select(model =>
                new LocalModelViewModel(model, installer, localizer, dispatcher, notify,
                    RefreshStates)));
        SortLocalModels();
        BuildLocalFilters();
        ApplyLocalFilter();

        ApiProviders = new ObservableCollection<ApiProviderViewModel>();
        ReloadApiProviders();

        BuildEngineCards();
        _ = RefreshEngineCardsAsync();
    }

    /// <summary>
    /// 本地模型页顶部的引擎安装卡片：只在引擎缺失时显示，装好自动消失。
    /// 引擎是模型的运行前提，放在这页比藏在首选项里更符合「下模型 → 下引擎 → 直接用」的顺序。
    /// </summary>
    public ObservableCollection<EngineInstallCardViewModel> EngineCards { get; } = new();

    public bool HasMissingEngines => EngineCards.Any(card => card.IsMissing);

    private void BuildEngineCards()
    {
        foreach (var spec in EngineSpecs.All)
        {
            var card = new EngineInstallCardViewModel(spec, _engines, _localizer, _shell, _notify);
            card.PropertyChanged += (_, args) =>
            {
                if (args.PropertyName == nameof(EngineInstallCardViewModel.IsMissing))
                {
                    OnPropertyChanged(nameof(HasMissingEngines));
                    OnPropertyChanged(nameof(EngineGroupHeader));
                }
            };

            EngineCards.Add(card);
        }
    }

    /// <summary>重新扫描本机引擎（切回本地模型页、手动放置二进制后点「重新检测」都会走这里）。</summary>
    public async Task RefreshEngineCardsAsync(CancellationToken cancellationToken = default)
    {
        foreach (var card in EngineCards)
        {
            await card.RefreshAsync(cancellationToken).ConfigureAwait(true);
        }

        OnPropertyChanged(nameof(HasMissingEngines));
        OnPropertyChanged(nameof(EngineGroupHeader));
    }

    /// <summary>本地模型全量清单，顺序由 <see cref="SortLocalModels"/> 维护。</summary>
    public ObservableCollection<LocalModelViewModel> LocalModels { get; }

    /// <summary>类型筛选芯片：首项为「全部」，其余只列清单里实际存在的类型。</summary>
    public ObservableCollection<LocalModelFilterViewModel> LocalFilters { get; } = new();

    /// <summary>分类分组：引擎单列一组，模型按转写 / 配音 / 翻译 / 其它分四组（都受当前筛选影响）。</summary>
    public ObservableCollection<LocalModelViewModel> TranscriptionModels { get; } = new();

    public ObservableCollection<LocalModelViewModel> VoiceModels { get; } = new();

    public ObservableCollection<LocalModelViewModel> TranslationModels { get; } = new();

    public ObservableCollection<LocalModelViewModel> OtherModels { get; } = new();

    public ObservableCollection<ApiProviderViewModel> ApiProviders { get; }

    /// <summary>左列表的选中项，右侧表单只编辑这一项；增删 / 重载时由下方方法维护。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedApiProvider))]
    private ApiProviderViewModel? _selectedApiProvider;

    public bool HasSelectedApiProvider => SelectedApiProvider is not null;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLocalTabActive))]
    [NotifyPropertyChangedFor(nameof(IsApiTabActive))]
    [NotifyPropertyChangedFor(nameof(PageTitle))]
    private ModelsTab _activeTab = ModelsTab.Local;

    public bool IsLocalTabActive => ActiveTab == ModelsTab.Local;

    /// <summary>切回本地模型页时重扫引擎：用户可能在期间手动放了二进制。</summary>
    partial void OnActiveTabChanged(ModelsTab value)
    {
        if (value == ModelsTab.Local)
        {
            _ = RefreshEngineCardsAsync();
        }
    }

    public bool IsApiTabActive => ActiveTab == ModelsTab.Api;

    /// <summary>页内主标题跟随当前一级入口；窗口标题栏固定显示「模型管理」，不随标签页变化。</summary>
    public string PageTitle => ActiveTab switch
    {
        ModelsTab.Api => ApiTabText,
        _ => LocalTabText
    };

    public string Title => _localizer.Get("Models.Title");

    public string Subtitle => _localizer.Get("Models.Subtitle");

    public string LocalTabText => _localizer.Get("Models.Tab.Local");

    public string ApiTabText => _localizer.Get("Models.Tab.Api");

    public string LocalHint => _localizer.Format("Models.Local.Hint", _installer.ModelsRoot);

    public string ApiHint => _localizer.Get("Models.Api.Hint");

    public string AddText => _localizer.Get("Models.Api.Add");

    /// <summary>切换标签页：侧栏「模型管理」分组直接用这个方法跳转。</summary>
    public void SelectTab(string? key)
        => ActiveTab = key switch
        {
            "api" => ModelsTab.Api,
            _ => ModelsTab.Local
        };

    /// <summary>新增平台：左列表就地建条默认项并选中，平台预设 / 名称 / 端点 / 模型 / 密钥都在右侧表单里编辑与保存。</summary>
    [RelayCommand]
    private void AddProvider()
    {
        // 新平台默认落在 OpenAI 预设上，开箱即用；名字取平台名，重名时补序号便于在左列表区分。
        var preset = ApiPlatformPreset.All.First(option => option.Id == "openai");
        var profile = new LlmProviderProfile
        {
            Id = NextProviderId(),
            Name = UniqueProviderName(preset.Name),
            Endpoint = preset.Endpoint,
            Model = preset.Model
        };

        var card = new ApiProviderViewModel(profile, this, _localizer);
        ApiProviders.Insert(0, card);
        SelectedApiProvider = card;
        PersistProviders(_profiles.Active?.Id);
        _notify(_localizer.Format("Models.Api.Added", card.Name));
    }

    private string UniqueProviderName(string baseName)
    {
        if (ApiProviders.All(card => !string.Equals(card.Name, baseName, StringComparison.Ordinal)))
        {
            return baseName;
        }

        for (var index = 2; ; index++)
        {
            var candidate = $"{baseName} {index}";
            if (ApiProviders.All(card => !string.Equals(card.Name, candidate, StringComparison.Ordinal)))
            {
                return candidate;
            }
        }
    }

    internal bool HasKey(string providerId)
    {
        if (_secrets.HasSecret(LlmSecrets.For(providerId)))
        {
            return true;
        }

        return !string.IsNullOrWhiteSpace(_secrets.GetSecret(_llmOptions.ApiKeyEnvironmentVariable));
    }

    internal bool SaveProvider(ApiProviderViewModel card)
    {
        if (string.IsNullOrWhiteSpace(card.Name) || string.IsNullOrWhiteSpace(card.ModelName))
        {
            _notify(_localizer.Get("Models.Api.FieldRequired"));
            return false;
        }

        if (!Uri.TryCreate(card.Endpoint.Trim(), UriKind.Absolute, out var endpoint)
            || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
        {
            _notify(_localizer.Get("Models.Api.InvalidEndpoint"));
            return false;
        }

        if (!string.IsNullOrWhiteSpace(card.ApiKeyDraft))
        {
            try
            {
                _secrets.SetSecret(LlmSecrets.For(card.Id), card.ApiKeyDraft.Trim());
                card.ClearDraft();
            }
            catch (Exception ex)
            {
                _notify(_localizer.Format("Models.Api.KeySaveFailed", ex.Message));
                return false;
            }
        }

        PersistProviders(card.IsActive ? card.Id : _profiles.Active?.Id);
        card.RefreshKeyState(resetState: true);
        _notify(_localizer.Format("Models.Api.Saved", card.Name));
        return true;
    }

    /// <summary>只保存密钥：不校验名称 / 端点，方便先存好凭证再慢慢调配置。</summary>
    internal bool SaveKey(ApiProviderViewModel card)
    {
        if (string.IsNullOrWhiteSpace(card.ApiKeyDraft))
        {
            _notify(_localizer.Get("Models.Api.KeyRequired"));
            return false;
        }

        try
        {
            _secrets.SetSecret(LlmSecrets.For(card.Id), card.ApiKeyDraft.Trim());
        }
        catch (Exception ex)
        {
            _notify(_localizer.Format("Models.Api.KeySaveFailed", ex.Message));
            return false;
        }

        card.ClearDraft();
        card.RefreshKeyState(resetState: true);
        _notify(_localizer.Format("Models.Api.KeySaved", card.Name));
        return true;
    }

    internal bool ClearKey(ApiProviderViewModel card)
    {
        try
        {
            _secrets.DeleteSecret(LlmSecrets.For(card.Id));
        }
        catch (Exception ex)
        {
            _notify(_localizer.Format("Models.Api.KeyDeleteFailed", ex.Message));
            return false;
        }

        card.RefreshKeyState(resetState: true);
        _notify(_localizer.Format("Models.Api.KeyCleared", card.Name));
        return true;
    }

    internal async Task TestProviderAsync(ApiProviderViewModel card)
    {
        if (!SaveProvider(card) || card.IsTesting)
        {
            return;
        }

        card.IsTesting = true;
        try
        {
            await _llm.CompleteAsync(
                new LlmRequest("ping", "You are a connectivity check. Reply with OK only."),
                card.Id).ConfigureAwait(true);
            card.State = ApiProviderState.Ready;
            _notify(_localizer.Format("Models.Api.TestOk", card.Name));
        }
        catch (Exception ex)
        {
            card.State = ApiProviderState.Failed;
            _notify(_localizer.Format("Models.Api.TestFailed", card.Name, ex.Message));
        }
        finally
        {
            card.IsTesting = false;
        }
    }

    internal void ActivateProvider(ApiProviderViewModel card)
    {
        PersistProviders(card.Id);
        _notify(_localizer.Format("Models.Api.Activated", card.Name));
    }

    internal void DeleteProvider(ApiProviderViewModel card)
    {
        if (ApiProviders.Count <= 1)
        {
            _notify(_localizer.Get("Models.Api.LastProvider"));
            return;
        }

        try
        {
            _secrets.DeleteSecret(LlmSecrets.For(card.Id));
        }
        catch (Exception ex)
        {
            _notify(_localizer.Format("Models.Api.KeyDeleteFailed", ex.Message));
            return;
        }

        var wasActive = card.IsActive;
        ApiProviders.Remove(card);
        if (ReferenceEquals(SelectedApiProvider, card))
        {
            SelectedApiProvider = ApiProviders.FirstOrDefault();
        }

        var activeId = wasActive ? ApiProviders[0].Id : _profiles.Active?.Id;
        PersistProviders(activeId);
        _notify(_localizer.Format("Models.Api.Deleted", card.Name));
    }

    private void ReloadApiProviders()
    {
        ApiProviders.Clear();
        foreach (var profile in _profiles.Profiles)
        {
            ApiProviders.Add(new ApiProviderViewModel(profile, this, _localizer));
        }

        var activeId = _profiles.Active?.Id;
        foreach (var card in ApiProviders)
        {
            card.IsActive = string.Equals(card.Id, activeId, StringComparison.Ordinal);
        }

        SelectedApiProvider = ApiProviders.FirstOrDefault(card => card.IsActive) ?? ApiProviders.FirstOrDefault();
    }

    private void PersistProviders(string? activeId)
    {
        _profiles.Save(ApiProviders.Select(card => card.ToProfile()).ToList(), activeId);
        var current = _profiles.Active?.Id;
        foreach (var card in ApiProviders)
        {
            card.IsActive = string.Equals(card.Id, current, StringComparison.Ordinal);
        }
    }

    private string NextProviderId()
    {
        string id;
        do
        {
            id = $"custom-{++_nextProviderIndex}";
        }
        while (_profiles.Find(id) is not null || ApiProviders.Any(card => card.Id == id));

        return id;
    }

    public void RefreshStates()
    {
        foreach (var model in LocalModels)
        {
            model.RefreshState();
        }

        SortLocalModels();
        ApplyLocalFilter();
    }

    private void SortLocalModels()
    {
        var ordered = LocalModels
            .Select((model, index) => (model, index))
            .OrderByDescending(entry => entry.model.IsInstalled)
            .ThenBy(entry => entry.index)
            .Select(entry => entry.model)
            .ToList();

        for (var i = 0; i < ordered.Count; i++)
        {
            if (ReferenceEquals(LocalModels[i], ordered[i]))
            {
                continue;
            }

            var from = LocalModels.IndexOf(ordered[i]);
            if (from != i)
            {
                LocalModels.Move(from, i);
            }
        }
    }

    private void BuildLocalFilters()
    {
        LocalFilters.Clear();
        LocalFilters.Add(new LocalModelFilterViewModel(this, null, FilterLabel(null)));

        foreach (var kind in LocalModelFilterViewModel.KindOrder)
        {
            if (LocalModels.Any(model => model.Descriptor.Kind == kind))
            {
                LocalFilters.Add(new LocalModelFilterViewModel(this, kind, FilterLabel(kind)));
            }
        }

        LocalFilters[0].IsSelected = true;
    }

    private string FilterLabel(ModelKind? kind) =>
        _localizer.Get(kind is null ? "Models.Filter.All" : KindKey(kind.Value));

    internal void SelectLocalFilter(LocalModelFilterViewModel filter)
    {
        _localKindFilter = filter.Kind;
        foreach (var item in LocalFilters)
        {
            item.IsSelected = ReferenceEquals(item, filter);
        }

        ApplyLocalFilter();
    }

    internal static string KindKey(ModelKind kind) => kind switch
    {
        ModelKind.Punctuation => "Models.Kind.Punctuation",
        ModelKind.Tts => "Models.Kind.Tts",
        ModelKind.Translate => "Models.Kind.Translate",
        ModelKind.Aligner => "Models.Kind.Aligner",
        ModelKind.Enhance => "Models.Kind.Enhance",
        _ => "Models.Kind.Asr"
    };

    /// <summary>引擎分组只统计缺失的引擎（已安装的引擎不占一张卡片）。</summary>
    public string EngineGroupHeader =>
        _localizer.Format("Models.Local.Group.Engine", EngineCards.Count(card => card.IsMissing));

    public string TranscriptionGroupHeader =>
        _localizer.Format("Models.Local.Group.Transcription", TranscriptionModels.Count);

    public string VoiceGroupHeader =>
        _localizer.Format("Models.Local.Group.Voice", VoiceModels.Count);

    public string TranslationGroupHeader =>
        _localizer.Format("Models.Local.Group.Translate", TranslationModels.Count);

    public string OtherGroupHeader =>
        _localizer.Format("Models.Local.Group.Other", OtherModels.Count);

    public bool HasTranscriptionGroup => TranscriptionModels.Count > 0;

    public bool HasVoiceGroup => VoiceModels.Count > 0;

    public bool HasTranslationGroup => TranslationModels.Count > 0;

    public bool HasOtherGroup => OtherModels.Count > 0;

    /// <summary>按类型筛选后重建分类分组；组内沿用全量清单顺序（已安装优先）。</summary>
    private void ApplyLocalFilter()
    {
        var filtered = (_localKindFilter is null
            ? LocalModels
            : LocalModels.Where(model => model.Descriptor.Kind == _localKindFilter.Value)).ToList();

        SyncGroup(TranscriptionModels, filtered.Where(model => model.Descriptor.Kind == ModelKind.Asr).ToList());
        SyncGroup(VoiceModels, filtered.Where(model => model.Descriptor.Kind == ModelKind.Tts).ToList());
        SyncGroup(TranslationModels, filtered.Where(model => model.Descriptor.Kind == ModelKind.Translate).ToList());
        SyncGroup(OtherModels, filtered
            .Where(model => model.Descriptor.Kind is not (ModelKind.Asr or ModelKind.Tts or ModelKind.Translate))
            .ToList());

        NotifyLocalGroups();
    }

    private void NotifyLocalGroups()
    {
        OnPropertyChanged(nameof(TranscriptionGroupHeader));
        OnPropertyChanged(nameof(VoiceGroupHeader));
        OnPropertyChanged(nameof(TranslationGroupHeader));
        OnPropertyChanged(nameof(OtherGroupHeader));
        OnPropertyChanged(nameof(HasTranscriptionGroup));
        OnPropertyChanged(nameof(HasVoiceGroup));
        OnPropertyChanged(nameof(HasTranslationGroup));
        OnPropertyChanged(nameof(HasOtherGroup));
    }

    /// <summary>就地增删/移动，避免整表重建导致卡片闪烁、丢焦点与重建绑定。</summary>
    private static void SyncGroup(ObservableCollection<LocalModelViewModel> target,
        IReadOnlyList<LocalModelViewModel> source)
    {
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!source.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < source.Count; i++)
        {
            var index = target.IndexOf(source[i]);
            if (index < 0)
            {
                target.Insert(i, source[i]);
            }
            else if (index != i)
            {
                target.Move(index, i);
            }
        }
    }

    public void Reload()
    {
        RefreshStates();
        OnPropertyChanged(nameof(ModelsRoot));
        OnPropertyChanged(nameof(LocalHint));
    }

    public string ModelsRoot => _installer.ModelsRoot;

    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Subtitle));
        OnPropertyChanged(nameof(LocalTabText));
        OnPropertyChanged(nameof(ApiTabText));
        OnPropertyChanged(nameof(PageTitle));
        OnPropertyChanged(nameof(LocalHint));
        OnPropertyChanged(nameof(ApiHint));
        OnPropertyChanged(nameof(AddText));
        OnPropertyChanged(nameof(EngineGroupHeader));
        NotifyLocalGroups();

        foreach (var filter in LocalFilters)
        {
            filter.Label = FilterLabel(filter.Kind);
        }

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

/// <summary>本地模型类型筛选芯片（「全部」的 <see cref="Kind"/> 为 null）。</summary>
public sealed partial class LocalModelFilterViewModel : ObservableObject
{
    /// <summary>芯片固定顺序：不随清单顺序变化，避免按钮位置乱跳。</summary>
    internal static readonly ModelKind[] KindOrder =
    {
        ModelKind.Asr,
        ModelKind.Punctuation,
        ModelKind.Tts,
        ModelKind.Translate,
        ModelKind.Aligner,
        ModelKind.Enhance
    };

    private readonly ModelsViewModel _owner;

    public LocalModelFilterViewModel(ModelsViewModel owner, ModelKind? kind, string label)
    {
        _owner = owner;
        Kind = kind;
        _label = label;
    }

    public ModelKind? Kind { get; }

    [ObservableProperty]
    private string _label;

    [ObservableProperty]
    private bool _isSelected;

    [RelayCommand]
    private void Select() => _owner.SelectLocalFilter(this);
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

    /// <summary>速度采样：用 400 ms 窗口内的字节差算瞬时速度，比底层回调自带的速率稳。</summary>
    private readonly Stopwatch _speedWatch = new();
    private TimeSpan _speedLastAt;
    private long _speedLastBytes;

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
    }

    public ModelDescriptor Descriptor => _descriptor;

    public string Name => _descriptor.Name;

    public string Priority => _descriptor.Priority;

    public string LanguagesText => string.Join(" · ",
        _descriptor.Languages.Select(code => _localizer.Get($"Lang.{code}")));

    public string Description => _descriptor.GetDescription(_localizer.Current.ToCultureName());

    public string QuantizationText => _descriptor.Quantization;

    public string SizeText => ModelsViewModel.FormatSize(_descriptor.SizeBytes);

    public bool IsStreaming => _descriptor.IsStreaming;

    public string KindText => _localizer.Get(ModelsViewModel.KindKey(_descriptor.Kind));

    public string ModeText => _localizer.Get(_descriptor.IsStreaming
        ? "Models.Kind.Streaming"
        : "Models.Kind.Offline");

    /// <summary>非 crispasr 的模型在卡片上标出所需引擎，避免用户下完模型才发现引擎没装。</summary>
    public bool ShowEngineChip => !string.Equals(_descriptor.EngineId, EngineSpecs.CrispAsrId,
        StringComparison.OrdinalIgnoreCase);

    public string EngineText => EngineSpecs.Resolve(_descriptor.Engine).DisplayName;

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

    /// <summary>四个互斥状态供按钮挑对应图标，避免用字符串判断动作。</summary>
    public bool IsNotInstalled => State == LocalModelState.NotInstalled;

    public bool IsFailed => State == LocalModelState.Failed;

    public string ProgressText => IsExtracting
        ? _localizer.Get("Models.Progress.Extracting")
        : BytesPerSecond > 0
            ? _localizer.Format("Models.Progress.FormatSpeed",
                ModelsViewModel.FormatSize(ReceivedBytes),
                ModelsViewModel.FormatSize(TotalBytes),
                ModelsViewModel.FormatSize((long)BytesPerSecond) + "/s")
            : _localizer.Format("Models.Progress.Format", ModelsViewModel.FormatSize(ReceivedBytes),
                ModelsViewModel.FormatSize(TotalBytes));

    public string PercentText => $"{(int)Math.Round(Progress)}%";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(ActionText))]
    [NotifyPropertyChangedFor(nameof(StateBrush))]
    [NotifyPropertyChangedFor(nameof(IsInstalled))]
    [NotifyPropertyChangedFor(nameof(IsDownloading))]
    [NotifyPropertyChangedFor(nameof(IsNotInstalled))]
    [NotifyPropertyChangedFor(nameof(IsFailed))]
    private LocalModelState _state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PercentText))]
    private double _progress;

    // 两个字节数都要显式通知 ProgressText：原先只标了 [ObservableProperty]，
    // 「1.2 GB / 1.6 GB」这行文案停在开始时的「0 B / 0 B」，只有百分比在动。
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private long _receivedBytes;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private long _totalBytes;

    /// <summary>最近一次采样得到的下载速度（字节/秒）；0 表示还没采到样本。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private double _bytesPerSecond;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressText))]
    private bool _isExtracting;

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
        BytesPerSecond = 0;
        _speedLastBytes = 0;
        _speedLastAt = TimeSpan.Zero;
        _speedWatch.Restart();
        State = LocalModelState.Downloading;
        _notify(_localizer.Format("Models.Toast.DownloadStarted", Name));

        var progress = new Progress<ModelInstallProgress>(value => _dispatcher.Post(() =>
        {
            ReceivedBytes = value.ReceivedBytes;
            TotalBytes = value.TotalBytes > 0 ? value.TotalBytes : _descriptor.SizeBytes;
            IsExtracting = value.Stage == ModelInstallStage.Extracting;
            Progress = IsExtracting ? 100 : value.Percent;
            UpdateSpeed(value);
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
            BytesPerSecond = 0;
            _speedWatch.Reset();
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
        OnPropertyChanged(nameof(ModeText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(ProgressText));
        OnPropertyChanged(nameof(LanguagesText));
        OnPropertyChanged(nameof(Description));
    }

    /// <summary>按 400 ms 采样窗口更新速度；解压阶段不采（字节数不再前进）。</summary>
    private void UpdateSpeed(ModelInstallProgress value)
    {
        if (value.Stage != ModelInstallStage.Downloading)
        {
            return;
        }

        var at = _speedWatch.Elapsed;
        if (_speedLastAt == TimeSpan.Zero)
        {
            _speedLastAt = at;
            _speedLastBytes = value.ReceivedBytes;
            return;
        }

        var elapsed = at - _speedLastAt;
        if (elapsed < TimeSpan.FromMilliseconds(400))
        {
            return;
        }

        var delta = value.ReceivedBytes - _speedLastBytes;
        BytesPerSecond = delta > 0 ? delta / elapsed.TotalSeconds : 0;
        _speedLastBytes = value.ReceivedBytes;
        _speedLastAt = at;
    }

    private void RaiseStorageChanged() => _onChanged();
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

    private readonly ModelsViewModel _owner;
    private readonly Localizer _localizer;

    /// <summary>上一档预设自动填的显示名：切预设时只有名字还等于它才跟着改，避免抹掉用户自定义。</summary>
    private string _lastPresetLabel = string.Empty;

    public ApiProviderViewModel(LlmProviderProfile profile, ModelsViewModel owner, Localizer localizer)
    {
        Id = profile.Id;
        _name = profile.Name;
        _endpoint = profile.Endpoint;
        _modelName = profile.Model;
        _owner = owner;
        _localizer = localizer;

        Presets = new ObservableCollection<ApiPlatformOption>(
            ApiPlatformPreset.All.Select(preset => new ApiPlatformOption(preset, PresetLabelFor(preset))));
        _selectedPlatform = Presets.First(option =>
            ReferenceEquals(option.Preset, ApiPlatformPreset.Match(profile.Endpoint)));
        _lastPresetLabel = _selectedPlatform.Label;

        RefreshKeyState(resetState: true);
    }

    public string Id { get; }

    /// <summary>「平台预设」下拉：选中即填服务端点与默认模型；自定义项不覆盖任何字段。</summary>
    public ObservableCollection<ApiPlatformOption> Presets { get; }

    [ObservableProperty]
    private ApiPlatformOption? _selectedPlatform;

    partial void OnSelectedPlatformChanged(ApiPlatformOption? value)
    {
        var preset = value?.Preset;
        if (preset is null || preset.Endpoint.Length == 0)
        {
            _lastPresetLabel = value?.Label ?? string.Empty;
            return;
        }

        if (string.IsNullOrWhiteSpace(Name) || string.Equals(Name, _lastPresetLabel, StringComparison.Ordinal))
        {
            Name = value!.Label;
        }

        Endpoint = preset.Endpoint;
        ModelName = preset.Model;
        _lastPresetLabel = value!.Label;
    }

    private string PresetLabelFor(ApiPlatformPreset preset)
        => preset.Name.Length > 0 ? preset.Name : _localizer.Get("Models.Api.Custom");

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    private string _endpoint;

    [ObservableProperty]
    private string _modelName;

    [ObservableProperty]
    private string _apiKeyDraft = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(StateBrush))]
    [NotifyPropertyChangedFor(nameof(IsReady))]
    [NotifyPropertyChangedFor(nameof(KeyStateText))]
    private ApiProviderState _state;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KeyStateText))]
    [NotifyPropertyChangedFor(nameof(KeyPlaceholder))]
    private bool _hasKey;

    [ObservableProperty]
    private bool _isActive;

    [ObservableProperty]
    private bool _isTesting;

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

    public string KeyStateText => HasKey
        ? _localizer.Get("Models.Api.KeySet")
        : _localizer.Get("Models.Api.KeyMissing");

    public string KeyPlaceholder => HasKey
        ? _localizer.Get("Models.Api.KeySavedHint")
        : "sk-...";

    public string SectionTitle => _localizer.Get("Models.Api.SectionTitle");

    public string PresetLabel => _localizer.Get("Models.Api.Preset");

    public string NameLabel => _localizer.Get("Models.Api.Name");

    public string EndpointLabel => _localizer.Get("Models.Api.Endpoint");

    public string ModelLabel => _localizer.Get("Models.Api.Model");

    public string ApiKeyLabel => _localizer.Get("Models.Api.Key");

    public string SaveText => _localizer.Get("Models.Api.Save");

    public string SaveKeyText => _localizer.Get("Models.Api.SaveKey");

    public string ClearKeyText => _localizer.Get("Models.Api.ClearKey");

    public string TestText => _localizer.Get("Models.Api.Test");

    public string ActivateText => _localizer.Get("Models.Api.Activate");

    public string DeleteText => _localizer.Get("Models.Api.Delete");

    public string ActiveText => _localizer.Get("Models.Api.Active");

    public LlmProviderProfile ToProfile() => new()
    {
        Id = Id,
        Name = Name.Trim(),
        Endpoint = Endpoint.Trim(),
        Model = ModelName.Trim()
    };

    public void ClearDraft() => ApiKeyDraft = string.Empty;

    public void RefreshKeyState(bool resetState = false)
    {
        HasKey = _owner.HasKey(Id);
        if (resetState || State != ApiProviderState.Failed)
        {
            State = HasKey ? ApiProviderState.Ready : ApiProviderState.NotConfigured;
        }
    }

    [RelayCommand]
    private void Save()
    {
        if (_owner.SaveProvider(this))
        {
            RefreshKeyState(resetState: true);
        }
    }

    [RelayCommand]
    private void SaveKey()
    {
        if (_owner.SaveKey(this))
        {
            RefreshKeyState(resetState: true);
        }
    }

    [RelayCommand]
    private void ClearKey() => _owner.ClearKey(this);

    [RelayCommand]
    private Task TestAsync() => _owner.TestProviderAsync(this);

    [RelayCommand]
    private void Activate() => _owner.ActivateProvider(this);

    [RelayCommand]
    private void Delete() => _owner.DeleteProvider(this);

    public void NotifyLanguageChanged()
    {
        // 「自定义」这一档的名字来自本地化，切语言时要重算；品牌名直接沿用。
        foreach (var option in Presets)
        {
            option.Label = PresetLabelFor(option.Preset);
        }

        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(KeyStateText));
        OnPropertyChanged(nameof(KeyPlaceholder));
        OnPropertyChanged(nameof(SectionTitle));
        OnPropertyChanged(nameof(PresetLabel));
        OnPropertyChanged(nameof(NameLabel));
        OnPropertyChanged(nameof(EndpointLabel));
        OnPropertyChanged(nameof(ModelLabel));
        OnPropertyChanged(nameof(ApiKeyLabel));
        OnPropertyChanged(nameof(SaveText));
        OnPropertyChanged(nameof(SaveKeyText));
        OnPropertyChanged(nameof(ClearKeyText));
        OnPropertyChanged(nameof(TestText));
        OnPropertyChanged(nameof(ActivateText));
        OnPropertyChanged(nameof(DeleteText));
        OnPropertyChanged(nameof(ActiveText));
    }
}

/// <summary>「平台预设」下拉项：品牌名直接显示，自定义项取本地化文案。</summary>
public sealed partial class ApiPlatformOption : ObservableObject
{
    public ApiPlatformOption(ApiPlatformPreset preset, string label)
    {
        Preset = preset;
        _label = label;
    }

    public ApiPlatformPreset Preset { get; }

    [ObservableProperty]
    private string _label;

    public override string ToString() => Label;
}