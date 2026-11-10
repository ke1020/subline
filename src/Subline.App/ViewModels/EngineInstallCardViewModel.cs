using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Ai.Engine;
using Subline.Localization;
using Subline.Services;

namespace Subline.ViewModels;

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
    private readonly Action _refreshAll;

    private EngineAsset? _candidate;
    private EngineRuntime? _runtime;
    private CancellationTokenSource? _cts;

    public EngineInstallCardViewModel(EngineSpec spec, EngineCatalog engines, Localizer localizer,
        IShellService shell, IDialogService dialogs, IEnginePackageService packages,
        IUiDispatcher dispatcher, Action<string, ToastLevel> notify, Action refreshAll)
    {
        _spec = spec;
        _engines = engines;
        _localizer = localizer;
        _shell = shell;
        _dialogs = dialogs;
        _packages = packages;
        _dispatcher = dispatcher;
        _notify = notify;
        _refreshAll = refreshAll;
    }

    /// <summary>默认按成功提示；失败由调用方显式给级别。</summary>
    private void Notify(string message, ToastLevel level = ToastLevel.Success)
        => _notify(message, level);

    public string EngineId => _spec.Id;

    public string DisplayName => _spec.DisplayName;

    /// <summary>这个引擎是干什么的，避免用户不知道 crispasr / audio.cpp 该装哪个。</summary>
    public string PurposeText => _localizer.Get($"Models.Engine.Purpose.{_spec.Id}");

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

    public bool ShowProgress => IsBusy;

    public bool CanImportPackage => !IsBusy;

    public bool CanExportPackage => IsReady && IsInstalled && !IsBusy;

    public bool CanDownload => !IsBusy && IsMissing && _candidate is not null
        && _engines.Manifest(_spec).CanDownload;

    /// <summary>没有下载源（清单缺失或本平台无构建）时改为「打开目录 + 重新检测」。</summary>
    public bool ShowManual => !IsBusy && IsMissing && !CanDownload;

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

        _runtime = runtime;
        IsMissing = runtime is null;
        if (runtime is not null)
        {
            _candidate = null;
            Progress = 0;
        }
        else
        {
            var assets = manifest.ForCurrentPlatform();
            _candidate = assets.Count == 0
                ? null
                : _spec.Id == EngineSpecs.CrispAsrId
                    ? await PickCrispAsrVariantAsync(assets, cancellationToken).ConfigureAwait(true)
                    : assets.OrderBy(asset => _spec.VariantRank(asset.Variant)).FirstOrDefault();
        }

        IsReady = true;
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
        UpdateInfoText();
    }

    /// <summary>crispasr 的变体是编译后端（cuda / vulkan / cpu），必须按本机硬件挑，否则会下到跑不起来的包。</summary>
    private static async Task<EngineAsset?> PickCrispAsrVariantAsync(IReadOnlyList<EngineAsset> assets,
        CancellationToken cancellationToken)
    {
        var hardware = await CrispAsrHardwareProbe.DetectAsync(cancellationToken).ConfigureAwait(true);
        return CrispAsrHardwareProbe.Rank(assets, hardware).FirstOrDefault();
    }

    [RelayCommand]
    private async Task InstallAsync(CancellationToken cancellationToken)
    {
        if (IsBusy || _candidate is null)
        {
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
                .InstallAsync(_candidate, progress, linked.Token)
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

    /// <summary>从本机引擎包还原一个引擎：包里带引擎 id / 平台 / 变体，导入后全量重扫卡片。</summary>
    [RelayCommand]
    private async Task ImportPackageAsync(CancellationToken cancellationToken)
    {
        if (IsBusy)
        {
            return;
        }

        var path = await _dialogs
            .PickEnginePackageAsync(_localizer.Get("Models.Engine.Package.ImportTitle"), cancellationToken)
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
            var result = await _packages.ImportAsync(path, PackageProgress(), linked.Token)
                .ConfigureAwait(true);
            HandlePackageResult(result, isImport: true);
            if (result.Success)
            {
                // 包里可能是别的引擎，导入成功后不能只刷新当前这张卡片。
                _refreshAll();
            }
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

        Notify(isImport
            ? _localizer.Format("Models.Engine.Package.Imported", result.EngineName, result.Variant)
            : _localizer.Format("Models.Engine.Package.Exported", result.EngineName, result.Variant,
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
        OnPropertyChanged(nameof(CanImportPackage));
        OnPropertyChanged(nameof(CanExportPackage));
        OnPropertyChanged(nameof(InstallDirectory));
        OnPropertyChanged(nameof(IsInstalled));
        OnPropertyChanged(nameof(StatusBrush));
    }
}
