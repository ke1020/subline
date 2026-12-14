using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Ai.Engine;
using Subline.Localization;
using Subline.Services;

using System.Collections.ObjectModel;

namespace Subline.ViewModels;

/// <summary>卡片里可手动选择的引擎构建（同一 RID 下的 cuda / vulkan / cpu 等）。</summary>
/// <param name="Supported">与当前硬件是否匹配；不匹配时只提示，不禁止安装。</param>
public sealed record EngineVariantOption(EngineAsset Asset, string Label, bool Supported, string? WarningKey);

/// <summary>
/// 「模型管理 → 本地模型」顶部的引擎卡片：缺失时提供下载 / 手动放置 / 离线包导入，
/// 已安装时提供离线包导出与重新导入。离线包与模型包同构，一次只处理一个引擎的一个构建。
/// </summary>
public sealed partial class EngineInstallCardViewModel : ObservableObject
{
    private static readonly IBrush OkBrush = new SolidColorBrush(Color.Parse("#3DDC97"));
    private static readonly IBrush WarnBrush = new SolidColorBrush(Color.Parse("#F5B942"));

    private readonly EngineSpec _spec;
    private readonly EngineCatalog _engines;
    private readonly Localizer _localizer;
    private readonly IShellService _shell;
    private readonly IDialogService _dialogs;
    private readonly IEnginePackageService _packages;
    private readonly IUiDispatcher _dispatcher;
    private readonly Action<string, ToastLevel> _notify;
    private readonly IEditionService _edition;

    /// <summary>依赖这个引擎的模型名，卡片上直接列出来。</summary>
    private readonly IReadOnlyList<string> _usedBy;


    /// <summary>发行配置的在线安装开关；关闭时只允许从离线包导入，不发起在线安装。</summary>
    private readonly bool _allowDownload;

    private EngineAsset? _candidate;
    private EngineRuntime? _runtime;
    private CancellationTokenSource? _cts;

    /// <summary>用户手动选过的构建；重新扫描 / 安装完成后优先保留。</summary>
    private string? _selectedVariantId;

    public EngineInstallCardViewModel(EngineSpec spec, EngineCatalog engines, Localizer localizer,
        IShellService shell, IDialogService dialogs, IEnginePackageService packages,
        IUiDispatcher dispatcher, Action<string, ToastLevel> notify,
        IReadOnlyList<string> usedBy, IEditionService edition)
    {
        _spec = spec;
        _engines = engines;
        _localizer = localizer;
        _shell = shell;
        _dialogs = dialogs;
        _packages = packages;
        _dispatcher = dispatcher;
        _notify = notify;
        _edition = edition;
        _usedBy = usedBy;
        _allowDownload = edition.AllowsDownloads;
    }

    /// <summary>默认按成功提示；失败由调用方显式给级别。</summary>
    private void Notify(string message, ToastLevel level = ToastLevel.Success)
        => _notify(message, level);

    public string EngineId => _spec.Id;

    public string DisplayName => _spec.DisplayName;

    /// <summary>这个引擎是干什么的，避免用户不知道 crispasr / audio.cpp 该装哪个。</summary>
    public string PurposeText => _localizer.Get($"Models.Engine.Purpose.{_spec.Id}");

    /// <summary>需要这个引擎的模型清单；空清单时整行隐藏。</summary>
    public string UsedByText => _usedBy.Count == 0
        ? string.Empty
        : _localizer.Format("Models.Engine.UsedBy", string.Join("、", _usedBy));

    public bool HasUsedBy => _usedBy.Count > 0;

    /// <summary>当前平台可选的构建清单；只有一个构建时不显示下拉，直接按它安装。</summary>
    public ObservableCollection<EngineVariantOption> Variants { get; } = new();

    [ObservableProperty]
    private EngineVariantOption? _selectedVariant;

    public bool ShowVariantPicker => IsMissing && !IsBusy && Variants.Count > 1;

    public bool ShowVariantWarning => SelectedVariant is { Supported: false };

    /// <summary>选中的构建与当前硬件不匹配时的提示（仍允许安装，交由用户判断）。</summary>
    public string VariantWarningText
        => SelectedVariant is { Supported: false, WarningKey: { } key } ? _localizer.Get(key) : string.Empty;

    [ObservableProperty]
    private bool _isMissing;

    [ObservableProperty]
    private string _infoText = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private double _progress;

    /// <summary>首次探测完成前不开放导出：否则卡片会短暂显示「已安装」但还没有可导出的目录。</summary>
    [ObservableProperty]
    private bool _isReady;

    public bool IsInstalled => !IsMissing;

    public IBrush StatusBrush => IsMissing ? WarnBrush : OkBrush;

    /// <summary>卡片右上角的安装状态标签：已安装用绿色胶囊，缺失用琥珀色。</summary>
    public string StatusText => IsInstalled
        ? _localizer.Get("Models.State.Installed")
        : _localizer.Get("Models.State.NotInstalled");

    public bool ShowProgress => IsBusy;

    public bool CanExportPackage => IsReady && IsInstalled && !IsBusy;

    public bool CanDownload => _allowDownload && !IsBusy && IsMissing && _candidate is not null
        && _engines.Manifest(_spec).CanDownload;

    /// <summary>探测完成且已安装时才允许卸载，避免误删还没扫完的目录。</summary>
    public bool CanUninstall => IsReady && IsInstalled && !IsBusy;

    /// <summary>没有下载源（清单缺失或本平台无构建）时改为「打开目录 + 重新检测」。</summary>
    public bool ShowManual => !IsBusy && IsMissing && !CanDownload;

    /// <summary>已装版本落后于清单（常见于从旧版离线包装的引擎）时给出的升级提示。</summary>
    public bool HasUpdate => !IsBusy && IsInstalled && _runtime is { } runtime
        && EngineVersion.IsNewer(runtime.Version, _engines.Manifest(_spec).Version);

    /// <summary>国际版：卡片上直接「立即更新」自动下载替换。</summary>
    public bool CanAutoUpdate => HasUpdate && !_edition.IsDomestic && _allowDownload
        && ResolveUpdateAsset() is not null;

    /// <summary>中国版：不发在线更新，提示里的下载地址指向发行配置的网盘下载页。</summary>
    public bool IsNetdiskUpdate => HasUpdate && _edition.IsDomestic;

    public string UpdateText
    {
        get
        {
            if (!HasUpdate || _runtime is not { } runtime)
            {
                return string.Empty;
            }

            var key = _edition.IsDomestic
                ? "Models.Engine.UpdateAvailableNetdisk"
                : "Models.Engine.UpdateAvailable";
            return _localizer.Format(key, _engines.Manifest(_spec).Version, runtime.Version);
        }
    }

    /// <summary>
    /// 升级下载地址。国际版：清单里已装变体的新构建直链（原先用 cpu 就还下 cpu），
    /// 没有同变体时按该引擎的变体偏好挑一个；中国版：发行配置里的网盘下载页，未配置时退回清单直链。
    /// </summary>
    public string UpdateUrl
    {
        get
        {
            if (!HasUpdate)
            {
                return string.Empty;
            }

            var manifest = _engines.Manifest(_spec);
            var manifestUrl = ResolveUpdateAsset() is { } asset
                ? manifest.ResolveUrl(asset) ?? string.Empty
                : string.Empty;
            return SelectUpdateUrl(_edition.IsDomestic, _edition.Links.ModelPackages, manifestUrl);
        }
    }

    /// <summary>升级下载地址的选择：中国版用发行配置的网盘下载页，国际版用清单里新构建的直链。</summary>
    public static string SelectUpdateUrl(bool isDomestic, string? netdiskPage, string manifestUrl)
        => isDomestic && !string.IsNullOrWhiteSpace(netdiskPage) ? netdiskPage.Trim() : manifestUrl;

    public bool HasUpdateUrl => UpdateUrl.Length > 0;

    public string UpdateLinkText => HasUpdateUrl
        ? _localizer.Format("Models.Engine.UpdateLink", UpdateUrl)
        : string.Empty;

    public string UpdateActionText => _localizer.Get("Models.Engine.UpdateAction");

    public string OpenUpdateLinkText => _localizer.Get(_edition.IsDomestic
        ? "Models.Engine.UpdateNetdiskAction"
        : "Models.Engine.OpenUpdateLink");

    private EngineAsset? ResolveUpdateAsset()
    {
        if (_runtime is not { } runtime)
        {
            return null;
        }

        var assets = _engines.Manifest(_spec).ForCurrentPlatform();
        if (assets.Count == 0)
        {
            return null;
        }

        return assets.FirstOrDefault(candidate =>
                   string.Equals(candidate.Variant, runtime.Variant, StringComparison.OrdinalIgnoreCase))
               ?? assets.OrderBy(candidate => _spec.VariantRank(candidate.Variant)).First();
    }

    [RelayCommand]
    private void OpenUpdateLink()
    {
        var url = UpdateUrl;
        if (url.Length == 0)
        {
            return;
        }

        if (!_shell.OpenUrl(url))
        {
            Notify(_localizer.Format("Toast.OpenLinkFailed", url), ToastLevel.Error);
        }
    }

    public string InstallDirectory => _engines
        .Locator(_spec)
        .GetInstallDirectory(_runtime?.Variant ?? _candidate?.Variant
            ?? _spec.VariantPreference.FirstOrDefault() ?? "cpu");

    /// <summary>扫描本机是否有这个引擎；没有则挑一个可下载构建并更新文案。</summary>
    public async Task RefreshAsync(CancellationToken cancellationToken)
    {
        var locator = _engines.Locator(_spec);
        var manifest = _engines.Manifest(_spec);

        EngineRuntime? runtime = null;
        try
        {
            runtime = await locator
                .ResolveAsync(null, cancellationToken, EngineVariantPreference.Auto, managedOnly: true)
                .ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            // 版本探测失败不影响「是否已安装」的判定，按未安装处理没意义，这里保留原状态。
        }

        // 引擎的 --version 认不出可识别的版本号时，用清单声明的原始版本兜底：
        // llama.cpp 这类只有 build 号的引擎，导出包与卡片也必须带上版本。
        if (runtime is not null && string.IsNullOrWhiteSpace(runtime.Version)
            && !string.IsNullOrWhiteSpace(manifest.Version)
            && !string.Equals(manifest.Version, "unknown", StringComparison.OrdinalIgnoreCase))
        {
            runtime = runtime with { Version = manifest.Version };
        }

        _runtime = runtime;
        IsMissing = runtime is null;
        if (runtime is not null)
        {
            _candidate = null;
            Variants.Clear();
            SelectedVariant = null;
            Progress = 0;
        }
        else
        {
            await RebuildVariantsAsync(manifest, cancellationToken).ConfigureAwait(true);
        }

        IsReady = true;
        UpdateInfoText();
        NotifyButtons();
    }

    /// <summary>
    /// 重建构建下拉：只有存在 GPU / 指令集构建时才探测硬件（纯 cpu 清单没必要跑外部工具），
    /// 默认选中项沿用原来的排序规则（crispasr 按硬件分数、其它按清单偏好）。
    /// </summary>
    private async Task RebuildVariantsAsync(EngineManifest manifest, CancellationToken cancellationToken)
    {
        var assets = manifest.ForCurrentPlatform();
        var previous = _selectedVariantId;

        Variants.Clear();
        SelectedVariant = null;
        _candidate = null;

        if (assets.Count == 0)
        {
            return;
        }

        CrispAsrHardware? hardware = null;
        if (assets.Count > 1 && assets.Any(asset => IsHardwareVariant(asset.Variant)))
        {
            try
            {
                hardware = await CrispAsrHardwareProbe.DetectAsync(cancellationToken).ConfigureAwait(true);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception)
            {
                // 探测失败按「无可用 GPU」处理：构建照样列出，只是标上不匹配提示。
            }
        }

        foreach (var asset in assets)
        {
            var (supported, warningKey) = EvaluateVariant(asset.Variant, hardware);
            Variants.Add(new EngineVariantOption(asset, asset.Variant.ToUpperInvariant(), supported, warningKey));
        }

        var selected = previous is null
            ? null
            : Variants.FirstOrDefault(option => string.Equals(
                option.Asset.Variant, previous, StringComparison.OrdinalIgnoreCase));

        if (selected is null)
        {
            // 先排除与本机不匹配的构建，再按原有偏好排序，避免默认选中跑不起来的包。
            var pool = Variants.Where(option => option.Supported).ToList();
            if (pool.Count == 0)
            {
                pool = Variants.ToList();
            }

            var best = hardware is not null
                ? CrispAsrHardwareProbe.Rank(pool.Select(option => option.Asset), hardware).First()
                : pool.OrderBy(option => _spec.VariantRank(option.Asset.Variant)).First().Asset;
            selected = Variants.First(option => ReferenceEquals(option.Asset, best));
        }

        SelectedVariant = selected;
    }

    private static bool IsHardwareVariant(string variant)
    {
        var name = variant.ToLowerInvariant();
        return name.StartsWith("cuda", StringComparison.Ordinal)
               || name is "hip" or "rocm" or "vulkan" or "avx512" or "metal" or "arm64";
    }

    /// <summary>判断构建与本机硬件是否匹配；不匹配时返回提示文案 key。</summary>
    private static (bool Supported, string? WarningKey) EvaluateVariant(string variant, CrispAsrHardware? hardware)
    {
        if (hardware is null)
        {
            return (true, null);
        }

        var name = variant.ToLowerInvariant();
        if (name.StartsWith("cuda", StringComparison.Ordinal))
        {
            return hardware.HasNvidia ? (true, null) : (false, "Models.Engine.Variant.CudaMissing");
        }

        return name switch
        {
            "hip" or "rocm" => hardware.HasRocm
                ? (true, null)
                : (false, "Models.Engine.Variant.RocmMissing"),
            "vulkan" => hardware.HasVulkan
                ? (true, null)
                : (false, "Models.Engine.Variant.VulkanMissing"),
            "avx512" => hardware.HasAvx512
                ? (true, null)
                : (false, "Models.Engine.Variant.Avx512Missing"),
            "metal" => OperatingSystem.IsMacOS()
                ? (true, null)
                : (false, "Models.Engine.Variant.MetalMissing"),
            _ => (true, null)
        };
    }

    partial void OnSelectedVariantChanged(EngineVariantOption? value)
    {
        _candidate = value?.Asset;
        _selectedVariantId = value?.Asset.Variant;

        OnPropertyChanged(nameof(ShowVariantWarning));
        OnPropertyChanged(nameof(VariantWarningText));
        OnPropertyChanged(nameof(InstallDirectory));
        UpdateInfoText();
        NotifyButtons();
    }

    private void UpdateInfoText()
    {
        if (_runtime is not null)
        {
            InfoText = _localizer.Format("Models.Engine.Installed", _runtime.Variant, _runtime.DisplayName);
            return;
        }

        // 国内版不提供在线安装：缺失时只能走顶部「导入模型与引擎」。
        if (!_allowDownload)
        {
            InfoText = _localizer.Get("Models.Engine.NoOnlineDownload");
            return;
        }

        InfoText = _candidate is not null
            ? _localizer.Format("Models.Engine.Downloadable", _candidate.Variant,
                ModelsViewModel.FormatSize(_candidate.SizeBytes))
            : _engines.Manifest(_spec).CanDownload
                ? _localizer.Get("Models.Engine.NoBuild")
                : _localizer.Format("Models.Engine.NoSource", InstallDirectory);
    }

    public void NotifyLanguageChanged()
    {
        OnPropertyChanged(nameof(PurposeText));
        OnPropertyChanged(nameof(UsedByText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(VariantWarningText));
        OnPropertyChanged(nameof(UpdateText));
        OnPropertyChanged(nameof(UpdateLinkText));
        OnPropertyChanged(nameof(OpenUpdateLinkText));
        OnPropertyChanged(nameof(UpdateActionText));
        UpdateInfoText();
    }

    [RelayCommand]
    private async Task InstallAsync(CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return;
        }

        // 未安装：装下拉选中的构建；已装旧版（仅国际版）：下同变体的新构建直接覆盖升级。
        var asset = _candidate ?? (_edition.IsDomestic ? null : ResolveUpdateAsset());
        if (asset is null)
        {
            return;
        }

        // 发行配置关闭了在线安装；缺失时引导到顶部「导入模型与引擎」。
        if (!_allowDownload)
        {
            Notify(_localizer.Get("Models.Download.Disabled"), ToastLevel.Warn);
            return;
        }

        IsBusy = true;
        Progress = 0;
        NotifyButtons();

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cts = linked;

        var progress = new Progress<EngineInstallProgress>(value =>
        {
            switch (value.Stage)
            {
                case EngineInstallStage.Downloading:
                    Progress = value.Total > 0 ? value.Received * 100d / value.Total : 0d;
                    InfoText = _localizer.Format("Models.Engine.DownloadingProgress", Progress,
                        ModelsViewModel.FormatSize(value.Received), ModelsViewModel.FormatSize(value.Total));
                    break;
                case EngineInstallStage.Extracting:
                    InfoText = _localizer.Get("Pref.Tts.EngineExtracting");
                    break;
            }
        });

        try
        {
            var runtime = await _engines.Installer(_spec)
                .InstallAsync(asset, progress, linked.Token)
                .ConfigureAwait(true);
            Notify(_localizer.Format("Toast.TtsEngineInstalled", $"{runtime.DisplayName} · {runtime.Variant}"));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // 失败原因留在卡片上，不指望用户刚好看见那条 toast（下载完成但解压/校验失败时尤其容易漏）。
            InfoText = _localizer.Format("Models.Engine.InstallFailed", ex.Message);
            Notify(_localizer.Format("Toast.TtsEngineDownloadFailed", ex.Message), ToastLevel.Error);
        }
        finally
        {
            _cts = null;
            IsBusy = false;
            await RefreshAsync(CancellationToken.None).ConfigureAwait(true);
        }
    }

    [RelayCommand]
    private void Cancel() => _cts?.Cancel();

    /// <summary>卸载整个引擎目录，成功后重新探测，卡片自动回到「未安装」。</summary>
    [RelayCommand]
    private async Task UninstallAsync()
    {
        if (!CanUninstall)
        {
            return;
        }

        var error = _engines.Installer(_spec).Uninstall();
        if (error is not null)
        {
            Notify(_localizer.Format("Models.Engine.UninstallFailed", error), ToastLevel.Error);
            return;
        }

        Notify(_localizer.Format("Toast.TtsEngineUninstalled", DisplayName));
        await RefreshAsync(CancellationToken.None).ConfigureAwait(true);
    }

    /// <summary>打开目标目录（不存在先建），用户手动拖入二进制后点「重新检测」。</summary>
    [RelayCommand]
    private void OpenFolder()
    {
        var path = InstallDirectory;
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 建目录失败也让打开动作给出统一提示。
        }

        if (!_shell.OpenFolder(path))
        {
            Notify(_localizer.Format("Toast.OpenFolderFailed", path), ToastLevel.Error);
        }
    }

    [RelayCommand]
    private async Task RescanAsync(CancellationToken cancellationToken)
    {
        await RefreshAsync(cancellationToken).ConfigureAwait(true);
        Notify(IsMissing
                ? _localizer.Format("Toast.TtsEngineStillMissing", InstallDirectory)
                : _localizer.Format("Toast.TtsEngineFound", DisplayName),
            IsMissing ? ToastLevel.Warn : ToastLevel.Success);
    }


    /// <summary>把当前定位到的引擎目录打包成 zip，供离线转移到另一台机器。</summary>
    [RelayCommand]
    private async Task ExportPackageAsync(CancellationToken cancellationToken)
    {
        var runtime = _runtime;
        if (IsBusy || runtime is null)
        {
            return;
        }
        var path = await _dialogs.SaveEnginePackageAsync(
                _localizer.Format("Models.Engine.Package.ExportTitle", DisplayName),
                EnginePackageService.SuggestedFileName(runtime), cancellationToken)
            .ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        IsBusy = true;
        Progress = 0;
        NotifyButtons();

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cts = linked;
        try
        {
            var result = await _packages.ExportAsync(runtime, path, PackageProgress(), linked.Token)
                .ConfigureAwait(true);
            HandlePackageResult(result, isImport: false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            InfoText = _localizer.Format("Models.Engine.InstallFailed", ex.Message);
            Notify(_localizer.Format("Models.Engine.Package.Failed", ex.Message), ToastLevel.Error);
        }
        finally
        {
            _cts = null;
            IsBusy = false;
            await RefreshAsync(CancellationToken.None).ConfigureAwait(true);
        }
    }

    /// <summary>进度只在 UI 线程更新文案：服务层不认识 Dispatcher，也不该碰界面。</summary>
    private IProgress<EnginePackageProgress> PackageProgress()
        => new Progress<EnginePackageProgress>(value => _dispatcher.Post(() =>
        {
            Progress = value.Percent;
            InfoText = value.Stage switch
            {
                EnginePackageStage.Scanning => _localizer.Get("Models.Engine.Package.Scanning"),
                EnginePackageStage.Exporting => _localizer.Format("Models.Package.Exporting",
                    value.Done, value.Total, value.Percent),
                EnginePackageStage.Verifying => _localizer.Format("Models.Package.Verifying",
                    value.Done, value.Total, value.Percent),
                EnginePackageStage.Importing => _localizer.Format("Models.Package.Importing",
                    value.Done, value.Total, value.Percent),
                _ => _localizer.Get("Models.Engine.Package.Done")
            };
        }));

    private void HandlePackageResult(EnginePackageResult result, bool isImport)
    {
        if (!result.Success)
        {
            var key = result.Error switch
            {
                EnginePackageErrorCode.EngineNotInstalled => "Models.Engine.Package.ErrorNotInstalled",
                EnginePackageErrorCode.PackageNotFound => "Models.Engine.Package.ErrorNotFound",
                EnginePackageErrorCode.UnsupportedVersion => "Models.Engine.Package.ErrorVersion",
                EnginePackageErrorCode.UnknownEngine => "Models.Engine.Package.ErrorUnknownEngine",
                EnginePackageErrorCode.PlatformMismatch => "Models.Engine.Package.ErrorPlatform",
                EnginePackageErrorCode.ExecutableMissing => "Models.Engine.Package.ErrorExecutable",
                EnginePackageErrorCode.IntegrityMismatch => "Models.Engine.Package.ErrorIntegrity",
                EnginePackageErrorCode.UnsafePath => "Models.Engine.Package.ErrorPath",
                EnginePackageErrorCode.UnsupportedArchive => "Models.Engine.Package.ErrorUnsupportedArchive",
                EnginePackageErrorCode.UnrecognizedArchive => "Models.Engine.Package.ErrorUnrecognizedArchive",
                EnginePackageErrorCode.IoFailure => "Models.Engine.Package.ErrorIo",
                _ => "Models.Engine.Package.ErrorManifest"
            };

            var reason = _localizer.Get(key);
            if (!string.IsNullOrWhiteSpace(result.Detail))
            {
                reason = $"{reason} ({result.Detail})";
            }

            Notify(_localizer.Format("Models.Engine.Package.Failed", reason), ToastLevel.Error);
            return;
        }

        // 包里带着版本号时一并提示：导入到另一台机器后，用户能确认装的是哪个版本。
        var label = string.IsNullOrWhiteSpace(result.Version)
            ? result.EngineName
            : $"{result.EngineName} {result.Version}";

        Notify(isImport
            ? _localizer.Format("Models.Engine.Package.Imported", label, result.Variant)
            : _localizer.Format("Models.Engine.Package.Exported", label, result.Variant,
                ModelsViewModel.FormatSize(result.Bytes)));
    }

    partial void OnIsBusyChanged(bool value) => NotifyButtons();

    partial void OnIsMissingChanged(bool value)
    {
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(StatusBrush));
    }

    private void NotifyButtons()
    {
        OnPropertyChanged(nameof(ShowProgress));
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(ShowManual));

        OnPropertyChanged(nameof(CanExportPackage));
        OnPropertyChanged(nameof(CanUninstall));
        OnPropertyChanged(nameof(InstallDirectory));
        OnPropertyChanged(nameof(ShowVariantPicker));
        OnPropertyChanged(nameof(ShowVariantWarning));
        OnPropertyChanged(nameof(VariantWarningText));
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(StatusBrush));

        OnPropertyChanged(nameof(HasUpdate));
        OnPropertyChanged(nameof(CanAutoUpdate));
        OnPropertyChanged(nameof(IsNetdiskUpdate));
        OnPropertyChanged(nameof(UpdateText));
        OnPropertyChanged(nameof(UpdateUrl));
        OnPropertyChanged(nameof(HasUpdateUrl));
        OnPropertyChanged(nameof(UpdateLinkText));
        OnPropertyChanged(nameof(OpenUpdateLinkText));
        OnPropertyChanged(nameof(UpdateActionText));
    }
}
