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
    private readonly IDialogService _dialogs;
    private readonly IModelPackageService _packages;
    private readonly IEnginePackageService _enginePackages;
    private readonly IPackageImportService _packageImports;
    private readonly IEditionService _edition;
    private readonly Action<string, ToastLevel> _notify;

    private int _nextProviderIndex;


    public ModelsViewModel(IModelInstaller installer, Localizer localizer, IUiDispatcher dispatcher,
        ILlmProfileStore profiles, ISecretStore secrets,
        ILlmClient llm, LlmOptions llmOptions,
        EngineCatalog engines, IShellService shell, IDialogService dialogs,
        IModelPackageService packages, IEnginePackageService enginePackages,
        IPackageImportService packageImports, IEditionService edition,
        Action<string, ToastLevel> notify)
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
        _dialogs = dialogs;
        _packages = packages;
        _enginePackages = enginePackages;
        _packageImports = packageImports;
        _edition = edition;
        _notify = notify;

        LocalModels = new ObservableCollection<LocalModelViewModel>(
            ModelCatalog.All.Select(model =>
                new LocalModelViewModel(model, installer, localizer, dispatcher, notify,
                    RefreshStates, ExportModelAsync, edition.AllowsDownloads)));
        SortLocalModels();
        BuildLocalCategories();
        RefreshLocalGroups();

        ApiProviders = new ObservableCollection<ApiProviderViewModel>();
        ReloadApiProviders();

        BuildEngineCards();
        _ = RefreshEngineCardsAsync();
    }

    /// <summary>默认按成功提示；警告 / 失败由调用方显式给级别。</summary>
    private void Notify(string message, ToastLevel level = ToastLevel.Success)
        => _notify(message, level);

    /// <summary>
    /// 本地模型页顶部的引擎安装卡片：只在引擎缺失时显示，装好自动消失。
    /// 引擎是模型的运行前提，放在这页比藏在首选项里更符合「下模型 → 下引擎 → 直接用」的顺序。
    /// </summary>
    public ObservableCollection<EngineInstallCardViewModel> EngineCards { get; } = new();

    /// <summary>引擎卡片常驻：装好的引擎也要能导出 / 重新导入离线包。</summary>
    public bool ShowEngineGroup => EngineCards.Count > 0;

    public bool HasMissingEngines => EngineCards.Any(card => card.IsMissing);

    private void BuildEngineCards()
    {
        foreach (var spec in EngineSpecs.All)
        {
            var card = new EngineInstallCardViewModel(spec, _engines, _localizer, _shell, _dialogs,
                _enginePackages, _dispatcher, _notify, _edition.AllowsDownloads);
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
        UpdateLocalCategories();
    }

    /// <summary>本地模型全量清单，顺序由 <see cref="SortLocalModels"/> 维护。</summary>
    public ObservableCollection<LocalModelViewModel> LocalModels { get; }

    /// <summary>左侧分类导航：转写 / 配音 / 翻译 / 其它 / 引擎，右侧只展示当前分类。</summary>
    public ObservableCollection<LocalCategoryViewModel> LocalCategories { get; } = new();

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTranscriptionCategorySelected))]
    [NotifyPropertyChangedFor(nameof(IsVoiceCategorySelected))]
    [NotifyPropertyChangedFor(nameof(IsTranslationCategorySelected))]
    [NotifyPropertyChangedFor(nameof(IsOtherCategorySelected))]
    [NotifyPropertyChangedFor(nameof(IsEngineCategorySelected))]
    [NotifyPropertyChangedFor(nameof(SelectedCategoryHeader))]
    [NotifyPropertyChangedFor(nameof(IsSelectedCategoryEmpty))]
    private LocalModelCategory _selectedCategory = LocalModelCategory.Transcription;

    public bool IsTranscriptionCategorySelected => SelectedCategory == LocalModelCategory.Transcription;

    public bool IsVoiceCategorySelected => SelectedCategory == LocalModelCategory.Voice;

    public bool IsTranslationCategorySelected => SelectedCategory == LocalModelCategory.Translation;

    public bool IsOtherCategorySelected => SelectedCategory == LocalModelCategory.Other;

    public bool IsEngineCategorySelected => SelectedCategory == LocalModelCategory.Engine;

    public string SelectedCategoryHeader =>
        _localizer.Format(CategoryHeaderKey(SelectedCategory), SelectedCategoryCount);

    public bool IsSelectedCategoryEmpty => SelectedCategoryCount == 0;

    public string SelectedCategoryEmptyText => _localizer.Get("Models.Category.Empty");

    private int SelectedCategoryCount => SelectedCategory switch
    {
        LocalModelCategory.Transcription => TranscriptionModels.Count,
        LocalModelCategory.Voice => VoiceModels.Count,
        LocalModelCategory.Translation => TranslationModels.Count,
        LocalModelCategory.Other => OtherModels.Count,
        LocalModelCategory.Engine => EngineCards.Count,
        _ => 0
    };

    private static string CategoryHeaderKey(LocalModelCategory category) => category switch
    {
        LocalModelCategory.Transcription => "Models.Local.Group.Transcription",
        LocalModelCategory.Voice => "Models.Local.Group.Voice",
        LocalModelCategory.Translation => "Models.Local.Group.Translate",
        LocalModelCategory.Engine => "Models.Local.Group.Engine",
        _ => "Models.Local.Group.Other"
    };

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
    [NotifyPropertyChangedFor(nameof(CanOpenModelDownloads))]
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

    public string LocalHint => IsDomesticEdition && !_edition.AllowsDownloads
        ? _localizer.Format("Models.Local.HintDomestic", _installer.ModelsRoot)
        : _localizer.Format("Models.Local.Hint", _installer.ModelsRoot);

    public string ApiHint => _localizer.Get("Models.Api.Hint");

    public string AddText => _localizer.Get("Models.Api.Add");

    public string ImportText => _localizer.Get("Models.Import.Package");

    public string ImportHint => _localizer.Get("Models.Import.PackageHint");

    /// <summary>国内版：页头安装提示与下载入口都按此开关收敛。</summary>
    public bool IsDomesticEdition => _edition.IsDomestic;

    /// <summary>导入 / 导出跑大文件时禁用相关按钮，避免并发写同一批权重。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ImportPackageCommand))]
    private bool _isPackageBusy;

    partial void OnIsPackageBusyChanged(bool value)
    {
        foreach (var model in LocalModels)
        {
            model.SetPackageBusy(value);
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPackageStatus))]
    private string? _packageStatus;

    public bool HasPackageStatus => !string.IsNullOrEmpty(PackageStatus);

    /// <summary>拖入离线包时显示整页提示；由主窗口在拖拽阶段设置。</summary>
    [ObservableProperty]
    private bool _isPackageDragOver;

    public string PackageDropText => _localizer.Get("Models.Import.DropHint");

    /// <summary>只有本地模型页且 links.models 配好时才显示「下载模型」入口。</summary>
    public bool CanOpenModelDownloads => IsLocalTabActive && !string.IsNullOrWhiteSpace(_edition.Links.Models);

    public string ModelDownloadsText => _localizer.Get("Models.Download.Models");

    public string ModelDownloadsHint => _localizer.Get("Models.Download.ModelsHint");

    /// <summary>在系统浏览器里打开发行配置的模型下载页。</summary>
    [RelayCommand]
    private void OpenModelDownloads()
    {
        var url = _edition.Links.Models;
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        if (!_shell.OpenUrl(url))
        {
            Notify(_localizer.Format("Toast.OpenLinkFailed", url), ToastLevel.Error);
        }
    }

    private bool CanRunPackage => !IsPackageBusy;

    /// <summary>统一导入：一个入口自动识别模型包 / 引擎包，导入后刷新模型与引擎状态。</summary>
    [RelayCommand(CanExecute = nameof(CanRunPackage))]
    private async Task ImportPackageAsync()
    {
        var path = await _dialogs.PickPackageAsync(_localizer.Get("Models.Package.ImportTitle"))
            .ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        await ImportPackageCoreAsync(path).ConfigureAwait(true);
    }

    /// <summary>拖入窗口的离线包：逐个识别并导入，返回成功数量。</summary>
    public async Task<int> ImportPackagesAsync(IReadOnlyList<string> paths,
        CancellationToken cancellationToken = default)
    {
        if (IsPackageBusy)
        {
            Notify(_localizer.Get("Models.Package.Busy"), ToastLevel.Warn);
            return 0;
        }

        var imported = 0;
        foreach (var path in paths)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if (await ImportPackageCoreAsync(path, cancellationToken).ConfigureAwait(true))
            {
                imported++;
            }
        }

        return imported;
    }

    private async Task<bool> ImportPackageCoreAsync(string path, CancellationToken cancellationToken = default)
    {
        IsPackageBusy = true;
        try
        {
            var result = await _packageImports.ImportAsync(path, ImportProgress(), cancellationToken)
                .ConfigureAwait(true);
            HandleImportResult(result);

            if (result.Success)
            {
                RefreshStates();
                await RefreshEngineCardsAsync(cancellationToken).ConfigureAwait(true);
            }

            return result.Success;
        }
        finally
        {
            IsPackageBusy = false;
            PackageStatus = null;
        }
    }

    private IProgress<PackageImportProgress> ImportProgress()
        => new Progress<PackageImportProgress>(value =>
        {
            var status = value.Stage switch
            {
                PackageImportStage.Scanning => _localizer.Get("Models.Package.Scanning"),
                PackageImportStage.Verifying => _localizer.Format("Models.Package.Verifying",
                    value.Done, value.Total, value.Percent),
                PackageImportStage.Importing => _localizer.Format("Models.Package.Importing",
                    value.Done, value.Total, value.Percent),
                _ => _localizer.Get("Models.Package.Done")
            };

            _dispatcher.Post(() => PackageStatus = status);
        });

    private void HandleImportResult(PackageImportResult result)
    {
        if (!result.Success)
        {
            var key = result.Error switch
            {
                PackageImportError.PackageNotFound => "Models.Package.ErrorNotFound",
                PackageImportError.InvalidManifest => "Models.Package.ErrorManifest",
                PackageImportError.UnsupportedVersion => "Models.Package.ErrorVersion",
                PackageImportError.BatchNotSupported => "Models.Package.ErrorBatch",
                PackageImportError.ModelNotInstalled => "Models.Package.ErrorNotInstalled",
                PackageImportError.EngineNotInstalled => "Models.Engine.Package.ErrorNotInstalled",
                PackageImportError.UnknownModel => "Models.Package.ErrorUnknownModel",
                PackageImportError.UnknownEngine => "Models.Engine.Package.ErrorUnknownEngine",
                PackageImportError.PlatformMismatch => "Models.Engine.Package.ErrorPlatform",
                PackageImportError.ExecutableMissing => "Models.Engine.Package.ErrorExecutable",
                PackageImportError.IntegrityMismatch => "Models.Package.ErrorIntegrity",
                PackageImportError.UnsafePath => "Models.Package.ErrorPath",
                PackageImportError.IoFailure => "Models.Package.ErrorIo",
                _ => "Models.Package.ErrorUnknownPackage"
            };

            var reason = _localizer.Get(key);
            if (!string.IsNullOrWhiteSpace(result.Detail))
            {
                reason = $"{reason} ({result.Detail})";
            }

            Notify(_localizer.Format("Models.Package.Failed", reason), ToastLevel.Error);
            return;
        }

        Notify(result.Kind == PackageKind.Engine
            ? _localizer.Format("Models.Engine.Package.Imported", result.Name, result.Variant)
            : _localizer.Format("Models.Package.Imported", result.Name));
    }

    /// <summary>把卡片上这一个已安装模型打包成 zip，供离线转移到另一台机器。</summary>
    internal async Task ExportModelAsync(LocalModelViewModel card)
    {
        // 同步检查 + 置位：UI 线程上第一个 await 之前完成，不会有两个任务并发写权重。
        if (IsPackageBusy)
        {
            Notify(_localizer.Get("Models.Package.Busy"), ToastLevel.Warn);
            return;
        }

        IsPackageBusy = true;
        try
        {
            var path = await _dialogs.SaveModelPackageAsync(
                    _localizer.Format("Models.Package.ExportTitle", card.Name),
                    ModelPackageService.SuggestedFileName(card.Descriptor))
                .ConfigureAwait(true);
            if (string.IsNullOrWhiteSpace(path))
            {
                return;
            }

            var result = await _packages.ExportAsync(card.Descriptor, path, PackageProgress())
                .ConfigureAwait(true);
            HandlePackageResult(result, isImport: false);
        }
        finally
        {
            IsPackageBusy = false;
            PackageStatus = null;
        }
    }

    /// <summary>进度只在 UI 线程更新文案：服务层不认识 Dispatcher，也不该碰界面。</summary>
    private IProgress<ModelPackageProgress> PackageProgress()
        => new Progress<ModelPackageProgress>(value =>
        {
            var status = value.Stage switch
            {
                ModelPackageStage.Scanning => _localizer.Get("Models.Package.Scanning"),
                ModelPackageStage.Exporting => _localizer.Format("Models.Package.Exporting",
                    value.Done, value.Total, value.Percent),
                ModelPackageStage.Verifying => _localizer.Format("Models.Package.Verifying",
                    value.Done, value.Total, value.Percent),
                ModelPackageStage.Importing => _localizer.Format("Models.Package.Importing",
                    value.Done, value.Total, value.Percent),
                _ => _localizer.Get("Models.Package.Done")
            };

            _dispatcher.Post(() => PackageStatus = status);
        });

    private void HandlePackageResult(ModelPackageResult result, bool isImport)
    {
        if (!result.Success)
        {
            var key = result.Error switch
            {
                ModelPackageErrorCode.ModelNotInstalled => "Models.Package.ErrorNotInstalled",
                ModelPackageErrorCode.PackageNotFound => "Models.Package.ErrorNotFound",
                ModelPackageErrorCode.InvalidManifest => "Models.Package.ErrorManifest",
                ModelPackageErrorCode.UnsupportedVersion => "Models.Package.ErrorVersion",
                ModelPackageErrorCode.BatchNotSupported => "Models.Package.ErrorBatch",
                ModelPackageErrorCode.UnknownModel => "Models.Package.ErrorUnknownModel",
                ModelPackageErrorCode.IntegrityMismatch => "Models.Package.ErrorIntegrity",
                ModelPackageErrorCode.UnsafePath => "Models.Package.ErrorPath",
                _ => "Models.Package.ErrorIo"
            };

            var reason = _localizer.Get(key);
            if (!string.IsNullOrWhiteSpace(result.Detail))
            {
                reason = $"{reason} ({result.Detail})";
            }

            Notify(_localizer.Format("Models.Package.Failed", reason), ToastLevel.Error);
            return;
        }

        Notify(isImport
            ? _localizer.Format("Models.Package.Imported", result.ModelName)
            : _localizer.Format("Models.Package.Exported", result.ModelName, FormatSize(result.Bytes)));
    }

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
        Notify(_localizer.Format("Models.Api.Added", card.Name));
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
            Notify(_localizer.Get("Models.Api.FieldRequired"), ToastLevel.Warn);
            return false;
        }

        if (!Uri.TryCreate(card.Endpoint.Trim(), UriKind.Absolute, out var endpoint)
            || (endpoint.Scheme != Uri.UriSchemeHttp && endpoint.Scheme != Uri.UriSchemeHttps))
        {
            Notify(_localizer.Get("Models.Api.InvalidEndpoint"), ToastLevel.Warn);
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
                Notify(_localizer.Format("Models.Api.KeySaveFailed", ex.Message), ToastLevel.Error);
                return false;
            }
        }

        PersistProviders(card.IsActive ? card.Id : _profiles.Active?.Id);
        card.RefreshKeyState(resetState: true);
        Notify(_localizer.Format("Models.Api.Saved", card.Name));
        return true;
    }

    /// <summary>只保存密钥：不校验名称 / 端点，方便先存好凭证再慢慢调配置。</summary>
    internal bool SaveKey(ApiProviderViewModel card)
    {
        if (string.IsNullOrWhiteSpace(card.ApiKeyDraft))
        {
            Notify(_localizer.Get("Models.Api.KeyRequired"), ToastLevel.Warn);
            return false;
        }

        try
        {
            _secrets.SetSecret(LlmSecrets.For(card.Id), card.ApiKeyDraft.Trim());
        }
        catch (Exception ex)
        {
            Notify(_localizer.Format("Models.Api.KeySaveFailed", ex.Message), ToastLevel.Error);
            return false;
        }

        card.ClearDraft();
        card.RefreshKeyState(resetState: true);
        Notify(_localizer.Format("Models.Api.KeySaved", card.Name));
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
            Notify(_localizer.Format("Models.Api.KeyDeleteFailed", ex.Message), ToastLevel.Error);
            return false;
        }

        card.RefreshKeyState(resetState: true);
        Notify(_localizer.Format("Models.Api.KeyCleared", card.Name));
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
            Notify(_localizer.Format("Models.Api.TestOk", card.Name));
        }
        catch (Exception ex)
        {
            card.State = ApiProviderState.Failed;
            Notify(_localizer.Format("Models.Api.TestFailed", card.Name, ex.Message), ToastLevel.Error);
        }
        finally
        {
            card.IsTesting = false;
        }
    }

    internal void ActivateProvider(ApiProviderViewModel card)
    {
        PersistProviders(card.Id);
        Notify(_localizer.Format("Models.Api.Activated", card.Name));
    }

    internal void DeleteProvider(ApiProviderViewModel card)
    {
        if (ApiProviders.Count <= 1)
        {
            Notify(_localizer.Get("Models.Api.LastProvider"), ToastLevel.Warn);
            return;
        }

        try
        {
            _secrets.DeleteSecret(LlmSecrets.For(card.Id));
        }
        catch (Exception ex)
        {
            Notify(_localizer.Format("Models.Api.KeyDeleteFailed", ex.Message), ToastLevel.Error);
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
        Notify(_localizer.Format("Models.Api.Deleted", card.Name));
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
        RefreshLocalGroups();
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

    private void BuildLocalCategories()
    {
        LocalCategories.Clear();
        LocalCategories.Add(new LocalCategoryViewModel(this, LocalModelCategory.Transcription,
            () => _localizer.Get("Models.Category.Transcription")));
        LocalCategories.Add(new LocalCategoryViewModel(this, LocalModelCategory.Voice,
            () => _localizer.Get("Models.Category.Voice")));
        LocalCategories.Add(new LocalCategoryViewModel(this, LocalModelCategory.Translation,
            () => _localizer.Get("Models.Category.Translation")));
        LocalCategories.Add(new LocalCategoryViewModel(this, LocalModelCategory.Other,
            () => _localizer.Get("Models.Category.Other")));
        LocalCategories.Add(new LocalCategoryViewModel(this, LocalModelCategory.Engine,
            () => _localizer.Get("Models.Category.Engine")));

        LocalCategories[0].IsSelected = true;
        SelectedCategory = LocalModelCategory.Transcription;
    }

    internal void SelectLocalCategory(LocalCategoryViewModel category)
    {
        SelectedCategory = category.Category;
        foreach (var item in LocalCategories)
        {
            item.IsSelected = ReferenceEquals(item, category);
        }
    }

    /// <summary>引擎分组统计全部引擎；缺失与否由卡片上的状态点区分。</summary>
    public string EngineGroupHeader =>
        _localizer.Format("Models.Local.Group.Engine", EngineCards.Count);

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

    /// <summary>按分类重建分组集合；组内沿用全量清单顺序（已安装优先）。</summary>
    private void RefreshLocalGroups()
    {
        SyncGroup(TranscriptionModels, LocalModels
            .Where(model => model.Descriptor.Kind == ModelKind.Asr).ToList());
        SyncGroup(VoiceModels, LocalModels
            .Where(model => model.Descriptor.Kind == ModelKind.Tts).ToList());
        SyncGroup(TranslationModels, LocalModels
            .Where(model => model.Descriptor.Kind == ModelKind.Translate).ToList());
        SyncGroup(OtherModels, LocalModels
            .Where(model => model.Descriptor.Kind is not (ModelKind.Asr or ModelKind.Tts or ModelKind.Translate))
            .ToList());

        NotifyLocalGroups();
        UpdateLocalCategories();
    }

    /// <summary>刷新左侧分类的「已安装 / 总数」；切换分类本身不重建卡片。</summary>
    private void UpdateLocalCategories()
    {
        foreach (var category in LocalCategories)
        {
            var (installed, total) = category.Category switch
            {
                LocalModelCategory.Transcription => CountModels(TranscriptionModels),
                LocalModelCategory.Voice => CountModels(VoiceModels),
                LocalModelCategory.Translation => CountModels(TranslationModels),
                LocalModelCategory.Other => CountModels(OtherModels),
                LocalModelCategory.Engine => (EngineCards.Count(card => card.IsInstalled), EngineCards.Count),
                _ => (0, 0)
            };

            category.Installed = installed;
            category.Total = total;
        }

        OnPropertyChanged(nameof(SelectedCategoryHeader));
        OnPropertyChanged(nameof(IsSelectedCategoryEmpty));
    }

    private static (int Installed, int Total) CountModels(IEnumerable<LocalModelViewModel> models)
    {
        var installed = 0;
        var total = 0;
        foreach (var model in models)
        {
            total++;
            if (model.IsInstalled)
            {
                installed++;
            }
        }

        return (installed, total);
    }

    internal string FormatCategoryCount(int installed, int total)
        => _localizer.Format("Models.Category.Count", installed, total);

    internal static string KindKey(ModelKind kind) => kind switch
    {
        ModelKind.Punctuation => "Models.Kind.Punctuation",
        ModelKind.Tts => "Models.Kind.Tts",
        ModelKind.Translate => "Models.Kind.Translate",
        ModelKind.Aligner => "Models.Kind.Aligner",
        ModelKind.Enhance => "Models.Kind.Enhance",
        _ => "Models.Kind.Asr"
    };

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
        OnPropertyChanged(nameof(SelectedCategoryHeader));
        OnPropertyChanged(nameof(SelectedCategoryEmptyText));
        OnPropertyChanged(nameof(ApiHint));
        OnPropertyChanged(nameof(AddText));
        OnPropertyChanged(nameof(ImportText));
        OnPropertyChanged(nameof(ImportHint));

        OnPropertyChanged(nameof(PackageDropText));
        OnPropertyChanged(nameof(EngineGroupHeader));
        NotifyLocalGroups();

        foreach (var category in LocalCategories)
        {
            category.NotifyLanguageChanged();
        }

        foreach (var model in LocalModels)
        {
            model.NotifyLanguageChanged();
        }

        foreach (var engine in EngineCards)
        {
            engine.NotifyLanguageChanged();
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
public enum LocalModelCategory
{
    Transcription,
    Voice,
    Translation,
    Other,
    Engine
}

public sealed partial class LocalCategoryViewModel : ObservableObject
{
    private readonly ModelsViewModel _owner;
    private readonly Func<string> _label;

    public LocalCategoryViewModel(ModelsViewModel owner, LocalModelCategory category, Func<string> label)
    {
        _owner = owner;
        Category = category;
        _label = label;
    }

    public LocalModelCategory Category { get; }

    public string Label => _label();

    [ObservableProperty]
    private int _installed;

    [ObservableProperty]
    private int _total;

    [ObservableProperty]
    private bool _isSelected;

    public string CountText => _owner.FormatCategoryCount(Installed, Total);

    partial void OnInstalledChanged(int value) => OnPropertyChanged(nameof(CountText));

    partial void OnTotalChanged(int value) => OnPropertyChanged(nameof(CountText));

    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(Label));
        OnPropertyChanged(nameof(CountText));
    }

    [RelayCommand]
    private void Select() => _owner.SelectLocalCategory(this);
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
    private readonly Action<string, ToastLevel> _notify;
    private readonly Action _onChanged;
    private readonly Func<LocalModelViewModel, Task> _exportModel;

    /// <summary>国内版为 false：未安装模型不显示下载入口，只允许从离线包导入。</summary>
    private readonly bool _allowDownload;

    private bool _packageBusy;

    private CancellationTokenSource? _downloadCts;

    /// <summary>速度采样：用 400 ms 窗口内的字节差算瞬时速度，比底层回调自带的速率稳。</summary>
    private readonly Stopwatch _speedWatch = new();
    private TimeSpan _speedLastAt;
    private long _speedLastBytes;

    public LocalModelViewModel(ModelDescriptor descriptor, IModelInstaller installer, Localizer localizer,
        IUiDispatcher dispatcher, Action<string, ToastLevel> notify, Action onChanged,
        Func<LocalModelViewModel, Task> exportModel, bool allowDownload)
    {
        _descriptor = descriptor;
        _installer = installer;
        _localizer = localizer;
        _dispatcher = dispatcher;
        _notify = notify;
        _onChanged = onChanged;
        _exportModel = exportModel;
        _allowDownload = allowDownload;
        _state = installer.IsInstalled(descriptor)
            ? LocalModelState.Installed
            : LocalModelState.NotInstalled;
    }

    /// <summary>默认按成功提示；下载 / 删除失败时显式给 Error。</summary>
    private void Notify(string message, ToastLevel level = ToastLevel.Success)
        => _notify(message, level);

    public ModelDescriptor Descriptor => _descriptor;

    public string ExportText => _localizer.Get("Models.Local.Export");

    public string ExportHint => _localizer.Get("Models.Local.ExportHint");

    /// <summary>只有已安装、且没有其它模型包任务在跑时才能导出。</summary>
    public bool CanExport => IsInstalled && !_packageBusy;

    internal void SetPackageBusy(bool busy)
    {
        _packageBusy = busy;
        OnPropertyChanged(nameof(CanExport));
    }

    [RelayCommand]
    private Task ExportAsync() => _exportModel(this);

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

    /// <summary>主操作按钮可见性：已安装永远能删除；未安装 / 失败只有国际版才显示下载 / 重试。</summary>
    public bool ShowActionButton => IsInstalled || IsDownloading || (_allowDownload && (IsNotInstalled || IsFailed));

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
    [NotifyPropertyChangedFor(nameof(ShowActionButton))]
    [NotifyPropertyChangedFor(nameof(CanExport))]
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

        // 国内版不发网络请求：未安装模型只允许走「导入模型与引擎」。
        if (!_allowDownload)
        {
            Notify(_localizer.Get("Models.Download.Disabled"), ToastLevel.Warn);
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
        Notify(_localizer.Format("Models.Toast.DownloadStarted", Name));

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
            Notify(_localizer.Format("Models.Toast.Downloaded", Name));
        }
        catch (OperationCanceledException)
        {
            State = LocalModelState.NotInstalled;
            Progress = 0;
            Notify(_localizer.Get("Models.Toast.Canceled"), ToastLevel.Warn);
        }
        catch (Exception ex)
        {
            State = LocalModelState.Failed;
            Progress = 0;
            Notify(_localizer.Format("Models.Toast.DownloadFailed", Name, ex.Message), ToastLevel.Error);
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
            Notify(_localizer.Format("Models.Toast.Deleted", Name));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Notify(_localizer.Format("Models.Toast.DeleteFailed", Name, ex.Message), ToastLevel.Error);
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
        OnPropertyChanged(nameof(ExportText));
        OnPropertyChanged(nameof(ExportHint));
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