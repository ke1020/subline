using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Ai.Engine;
using Subline.Localization;
using Subline.Services;

namespace Subline.ViewModels;

/// <summary>
/// 「模型管理 → 本地模型」顶部的引擎安装卡片：只在对应引擎没装时出现，装好即消失。
/// 下载源、变体选择、手动放置与重新检测的策略沿用原首选项实现，只是换了宿主页面。
/// </summary>
public sealed partial class EngineInstallCardViewModel : ObservableObject
{
    private readonly EngineSpec _spec;
    private readonly EngineCatalog _engines;
    private readonly Localizer _localizer;
    private readonly IShellService _shell;
    private readonly Action<string> _notify;

    private EngineAsset? _candidate;
    private CancellationTokenSource? _cts;

    public EngineInstallCardViewModel(EngineSpec spec, EngineCatalog engines, Localizer localizer,
        IShellService shell, Action<string> notify)
    {
        _spec = spec;
        _engines = engines;
        _localizer = localizer;
        _shell = shell;
        _notify = notify;
    }

    public string EngineId => _spec.Id;

    public string DisplayName => _spec.DisplayName;

    /// <summary>这个引擎是干什么的，避免用户不知道 crispasr / audio.cpp 该装哪个。</summary>
    public string PurposeText => _localizer.Get($"Models.Engine.Purpose.{_spec.Id}");

    /// <summary>没装才显示卡片。</summary>
    [ObservableProperty]
    private bool _isMissing;

    [ObservableProperty]
    private string _infoText = string.Empty;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    private double _progress;

    public bool ShowProgress => IsBusy;

    public bool CanDownload => !IsBusy && _candidate is not null && _engines.Manifest(_spec).CanDownload;

    /// <summary>没有下载源（清单缺失或本平台无构建）时改为「打开目录 + 重新检测」。</summary>
    public bool ShowManual => !IsBusy && !CanDownload;

    public string InstallDirectory => _engines
        .Locator(_spec)
        .GetInstallDirectory(_candidate?.Variant ?? _spec.VariantPreference.FirstOrDefault() ?? "cpu");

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

        IsMissing = runtime is null;
        if (!IsMissing)
        {
            _candidate = null;
            InfoText = string.Empty;
            Progress = 0;
            NotifyButtons();
            return;
        }

        var assets = manifest.ForCurrentPlatform();
        _candidate = assets.Count == 0
            ? null
            : _spec.Id == EngineSpecs.CrispAsrId
                ? await PickCrispAsrVariantAsync(assets, cancellationToken).ConfigureAwait(true)
                : assets.OrderBy(asset => _spec.VariantRank(asset.Variant)).FirstOrDefault();

        InfoText = _candidate is not null
            ? _localizer.Format("Models.Engine.Downloadable", _candidate.Variant, ModelsViewModel.FormatSize(_candidate.SizeBytes))
            : manifest.CanDownload
                ? _localizer.Get("Models.Engine.NoBuild")
                : _localizer.Format("Models.Engine.NoSource", InstallDirectory);

        NotifyButtons();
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
            _notify(_localizer.Format("Toast.TtsEngineInstalled", $"{runtime.DisplayName} · {runtime.Variant}"));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // 失败原因留在卡片上，不指望用户刚好看见那条 toast（下载完成但解压/校验失败时尤其容易漏）。
            InfoText = _localizer.Format("Models.Engine.InstallFailed", ex.Message);
            _notify(_localizer.Format("Toast.TtsEngineDownloadFailed", ex.Message));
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
            _notify(_localizer.Format("Toast.OpenFolderFailed", path));
        }
    }

    [RelayCommand]
    private async Task RescanAsync(CancellationToken cancellationToken)
    {
        await RefreshAsync(cancellationToken).ConfigureAwait(true);
        _notify(IsMissing
            ? _localizer.Format("Toast.TtsEngineStillMissing", InstallDirectory)
            : _localizer.Format("Toast.TtsEngineFound", DisplayName));
    }

    partial void OnIsBusyChanged(bool value) => NotifyButtons();

    private void NotifyButtons()
    {
        OnPropertyChanged(nameof(ShowProgress));
        OnPropertyChanged(nameof(CanDownload));
        OnPropertyChanged(nameof(ShowManual));
        OnPropertyChanged(nameof(InstallDirectory));
    }
}
