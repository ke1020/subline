using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Ai;
using Subline.Ai.Engine;
using Subline.Ai.Llm;
using Subline.Ai.Models;
using Subline.Ai.Speech;
using Subline.Ai.Subtitles;
using Subline.Ai.Tts;
using Subline.Core;
using Subline.Core.Diagnostics;
using Subline.Localization;
using Subline.Media;
using Subline.Services;

namespace Subline.ViewModels;

public sealed partial class MainViewModel : ViewModelBase, IDisposable
{
    private static readonly IBrush AccentDotBrush = new SolidColorBrush(Color.Parse("#5B8CFF"));
    private static readonly IBrush AmberDotBrush = new SolidColorBrush(Color.Parse("#F5B942"));
    private static readonly IBrush GreenDotBrush = new SolidColorBrush(Color.Parse("#3DDC97"));
    private static readonly IBrush StoppedDotBrush = new SolidColorBrush(Color.Parse("#5C6370"));
    private static readonly IBrush CrashedDotBrush = new SolidColorBrush(Color.Parse("#FF6B6B"));

    private readonly IUiDispatcher _dispatcher;
    private readonly IDialogService _dialogs;
    private readonly IShellService _shell;

    private readonly IMergePlanner _mergePlanner;
    private readonly IMediaProbe _probe;
    private readonly IMediaJobPlanner _jobPlanner;
    private readonly IMediaProcessor _mediaProcessor;
    private readonly Localizer _localizer;
    private readonly IEditionService _edition;
    private readonly FfmpegOptions _ffmpegOptions;
    private readonly IFFmpegLocator _ffmpegLocator;
    private readonly IFfmpegImportService _ffmpegImporter;
    private readonly IGpuProbe _gpuProbe;
    private readonly IVideoEncoderProbe _encoderProbe;
    private readonly ISettingsStore _settings;
    private readonly NetworkOptions _network;
    private readonly IUpdateChecker _updateChecker;
    private readonly IModelInstaller _modelInstaller;
    private readonly ITranscriptionService _transcription;
    private readonly ISubtitleTranslationService _subtitleTranslation;
    private readonly ITtsService _tts;
    private readonly ICrispAsrTtsHost _ttsHost;
    private readonly EngineCatalog _engines;
    /// <summary>crispasr 的定位器：识别链路与「用 crispasr 的配音模型」共用。</summary>
    private readonly EngineLocator _crispAsr;
    private readonly PunctuationOptions _punctuationOptions;
    private readonly PunctuationRestorer _punctuationRestorer;
    private readonly Dictionary<BatchFileType, ParameterSet> _groupParams;
    private readonly Dictionary<BatchFileType, List<string>> _sectionOrder = new();
    private readonly Dictionary<string, bool> _sectionExpanded = new(StringComparer.Ordinal);
    private readonly List<BatchFileItemViewModel> _files = new();
    private readonly List<QueueTaskViewModel> _queue = new();
    private readonly Timer _timer;
    private int _nextFileId;

    /// <summary>同时显示的提示条上限；超出时先挤掉最旧的临时提示（U7）。</summary>
    private const int MaxToasts = 3;

    /// <summary>临时提示的显示时长。</summary>
    private static readonly TimeSpan ToastLifetime = TimeSpan.FromMilliseconds(2600);

    /// <summary>
    /// 带「撤销」的提示用更长的显示时长：普通提示 2.6s 内用户来不及读到「撤销」并点中它，
    /// 那等于撤销入口不存在。
    /// </summary>
    private static readonly TimeSpan UndoToastLifetime = TimeSpan.FromSeconds(10);

    /// <summary>每条临时提示各自的过期计时器，合并计数时重置（U7）。</summary>
    private readonly Dictionary<ToastViewModel, CancellationTokenSource> _toastTimers = new();

    private CancellationTokenSource? _runCts;
    private Task? _runLoop;

    /// <summary>被用户「取消当前任务」点名的任务，用于和「暂停队列」区分开。</summary>
    private QueueTaskViewModel? _cancelledTask;
    private BatchFileType _currentType = BatchFileType.Video;
    private bool _syncingSelection;
    private bool _syncingCheckAll;
    private bool _syncingTtsModel;
    private bool _syncingLanguageSelection;
    private bool _syncingThemeSelection;
    private bool _syncingTtsDevice;
    private bool _syncingTtsSpeaker;
    private bool _syncingTtsLanguage;
    private bool _syncingAsrDevice;
    private IReadOnlyList<CrispAsrDeviceInfo>? _asrDevices;
    private bool _ttsServiceBusy;
    private EngineRuntime? _ttsActiveRuntime;
    /// <summary>当前配音模型所属的引擎；切模型时重算，决定下载哪个引擎、用哪套参数。</summary>
    private EngineSpec _ttsEngineSpec = EngineSpecs.CrispAsr;
    private bool _disposed;

    [ObservableProperty]
    private string _filter = "all";

    [ObservableProperty]
    private bool _isInspectorCollapsed;

    [ObservableProperty]
    private bool _isSidebarCollapsed;

    [ObservableProperty]
    private bool _isFileMode;

    /// <summary>是否停留在「音视频合并」页面；false 表示显示文件列表页。</summary>
    [ObservableProperty]
    private bool _isMergePage;

    /// <summary>合并页面的编辑态：每次进入页面重建，避免残留上一次的输入。</summary>
    [ObservableProperty]
    private MergeViewModel? _mergePage;

    [ObservableProperty]
    private BatchFileItemViewModel? _activeFile;

    [ObservableProperty]
    private bool _isQueueOpen;

    [ObservableProperty]
    private bool _queueRunning;

    [ObservableProperty]
    private bool _isDragOver;

    partial void OnIsDragOverChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(ShowFilterEmptyState));
        OnPropertyChanged(nameof(ShowDropOverlay));
    }

    /// <summary>拖入的是离线包（.zip）：与媒体文件共用同一个遮罩，只切换文案。</summary>
    [ObservableProperty]
    private bool _isPackageDragOver;

    partial void OnIsPackageDragOverChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowDropOverlay));
        OnPropertyChanged(nameof(DropOverlayTitle));
        OnPropertyChanged(nameof(DropOverlayHint));
        OnPropertyChanged(nameof(ShowSupportedFormats));
    }

    /// <summary>文件与离线包共用一层拖拽遮罩。</summary>
    public bool ShowDropOverlay => IsDragOver || IsPackageDragOver;

    public string DropOverlayTitle => Localize(IsPackageDragOver ? "Models.Import.DropHint" : "Drop.Title");

    public string DropOverlayHint => Localize(IsPackageDragOver ? "Drop.PackageHint" : "Drop.Hint");

    /// <summary>离线包拖拽时不列媒体格式，避免误导成「只能拖媒体文件进来」。</summary>
    public bool ShowSupportedFormats => !IsPackageDragOver;

    /// <summary>首次关闭窗口时的「收进托盘」说明（U2）。</summary>
    [ObservableProperty]
    private bool _isTrayHintVisible;

    /// <summary>应用内提示队列，最多同时 3 条（U7）。</summary>
    public ObservableCollection<ToastViewModel> Toasts { get; } = new();

    [ObservableProperty]
    private int _selectedCount;

    [ObservableProperty]
    private string _queueHintText = string.Empty;

    [ObservableProperty]
    private bool _isQueueHintWarn;

    [ObservableProperty]
    private bool _hasQueueHint;

    [ObservableProperty]
    private string _inspectorSubject = string.Empty;

    [ObservableProperty]
    private string _inspectorDescription = string.Empty;

    [ObservableProperty]
    private BatchFileType _inspectorType = BatchFileType.Video;

    [ObservableProperty]
    private IBrush _inspectorAccentBrush = AccentDotBrush;

    [ObservableProperty]
    private bool _canUseFileMode;

    [ObservableProperty]
    private bool _isResetVisible;

    [ObservableProperty]
    private QueueTaskViewModel? _nowTask;

    [ObservableProperty]
    private string _nowEmptyText = string.Empty;

    [ObservableProperty]
    private bool _isPreferencesOpen;

    [ObservableProperty]
    private bool _isTaskLogOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TaskLogTitle))]
    [NotifyPropertyChangedFor(nameof(TaskLogSubtitle))]
    private QueueTaskViewModel? _logTask;

    /// <summary>是否停留在「模型管理」页面；false 表示显示文件列表页。</summary>
    [ObservableProperty]
    private bool _isModelsPage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGeneralTabActive))]
    [NotifyPropertyChangedFor(nameof(IsWatermarkTabActive))]
    [NotifyPropertyChangedFor(nameof(IsSubtitleTabActive))]
    [NotifyPropertyChangedFor(nameof(IsEnginesTabActive))]
    [NotifyPropertyChangedFor(nameof(IsShortcutsTabActive))]
    [NotifyPropertyChangedFor(nameof(IsAboutTabActive))]
    [NotifyPropertyChangedFor(nameof(IsDonationTabActive))]
    [NotifyPropertyChangedFor(nameof(ShowsSettingsSavedText))]
    private PreferencesTab _activePreferencesTab = PreferencesTab.General;

    [ObservableProperty]
    private string _ffmpegPathText = string.Empty;

    [ObservableProperty]
    private string _ffprobePathText = string.Empty;

    [ObservableProperty]
    private string _ttsVoicePathText = string.Empty;

    /// <summary>参考音频的逐字转写；qwen3-tts 这类音色克隆后端起服务时必需。</summary>
    [ObservableProperty]
    private string _ttsReferenceText = string.Empty;

    [ObservableProperty]
    private string _ttsEngineInfoText = string.Empty;

    [ObservableProperty]
    private ParamOptionViewModel? _selectedTtsModelOption;

    /// <summary>配音引擎推理设备：手动选择 CPU 或 GPU（crispasr 后端生效）。</summary>
    [ObservableProperty]
    private ParamOptionViewModel? _selectedTtsDeviceOption;

    /// <summary>CustomVoice 后端的固定音色；其它后端不使用（改为参考音频 + 参考文本）。</summary>
    [ObservableProperty]
    private ParamOptionViewModel? _selectedTtsSpeakerOption;

    /// <summary>识别推理设备：自动 / 仅 CPU / GPU 0、GPU 1 …（crispasr 后端生效）。</summary>
    [ObservableProperty]
    private ParamOptionViewModel? _selectedAsrDeviceOption;

    /// <summary>字幕样式默认值：ASS 输出时写入样式行（子项变更即持久化）。</summary>
    [ObservableProperty]
    private ParamOptionViewModel? _selectedSubtitleFont;

    [ObservableProperty]
    private double _subtitleFontSize = SubtitleStyle.DefaultFontSize;

    [ObservableProperty]
    private bool _subtitleBold;

    [ObservableProperty]
    private double _subtitleOutlineWidth = SubtitleStyle.DefaultOutlineWidth;

    [ObservableProperty]
    private double _subtitleMarginVertical = SubtitleStyle.DefaultMarginVertical;

    [ObservableProperty]
    private SubtitleSchemeOptionViewModel? _selectedSubtitleScheme;

    [ObservableProperty]
    private ParamOptionViewModel? _selectedSubtitleAlignment;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProxyStatusText))]
    [NotifyPropertyChangedFor(nameof(IsProxyInvalid))]
    private bool _proxyEnabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProxyStatusText))]
    [NotifyPropertyChangedFor(nameof(IsProxyInvalid))]
    private string _proxyUrlText = string.Empty;

    [ObservableProperty]
    private bool _debugMode;


    private FfmpegStatus _ffmpegStatus = FfmpegStatus.NotChecked;
    private string? _ffmpegVersion;

    /// <summary>显卡探测：启动时后台进行一次，结果只用于状态栏。</summary>
    private GpuInfo? _gpuInfo;
    private bool _gpuProbing = true;

    /// <summary>
    /// 本机可用的硬件编码器（启动时后台探测）。为 null 表示还没探测完，
    /// 此时参数区先按全量显示，探测回来后再重建一次，把用不了的硬件选项摘掉。
    /// </summary>
    private IReadOnlySet<VideoEncoderKind>? _supportedVideoEncoders;

    public MainViewModel(IUiDispatcher dispatcher, IDialogService dialogs, IShellService shell, IMediaProbe probe,
        IMediaJobPlanner jobPlanner, IMediaProcessor mediaProcessor,
        Localizer localizer, FfmpegOptions ffmpegOptions, IFFmpegLocator ffmpegLocator, IGpuProbe gpuProbe,
        ISettingsStore settings,
        NetworkOptions network, IModelInstaller modelInstaller, ITranscriptionService transcription,
        ISubtitleTranslationService subtitleTranslation, ITtsService ttsService, ICrispAsrTtsHost ttsHost,
        EngineCatalog engines,
        PunctuationOptions punctuationOptions, PunctuationRestorer punctuationRestorer,
        IMergePlanner mergePlanner,
        IUpdateChecker updateChecker, IVideoEncoderProbe encoderProbe,
        IModelPackageService modelPackages, IEnginePackageService enginePackages,
        IPackageImportService packageImports, IEditionService edition,
        IFfmpegImportService ffmpegImporter)
    {
        _dispatcher = dispatcher;
        _dialogs = dialogs;
        _shell = shell;

        _mergePlanner = mergePlanner;
        _probe = probe;
        _jobPlanner = jobPlanner;
        _mediaProcessor = mediaProcessor;
        _localizer = localizer;
        _edition = edition;
        _ffmpegOptions = ffmpegOptions;
        _ffmpegLocator = ffmpegLocator;
        _ffmpegImporter = ffmpegImporter;
        _gpuProbe = gpuProbe;
        _encoderProbe = encoderProbe;
        _settings = settings;
        _network = network;
        _updateChecker = updateChecker;
        _modelInstaller = modelInstaller;
        _transcription = transcription;
        _subtitleTranslation = subtitleTranslation;
        _tts = ttsService;
        _ttsHost = ttsHost;
        _engines = engines;
        _crispAsr = engines.Locator(EngineSpecs.CrispAsr);
        _punctuationOptions = punctuationOptions;
        _punctuationRestorer = punctuationRestorer;
        _groupParams = BatchData.CreateGroupParams();
        settings.Current.SectionOrder ??= new Dictionary<string, List<string>>();

        foreach (var type in new[] { BatchFileType.Video, BatchFileType.Audio, BatchFileType.Subtitle })
        {
            _sectionOrder[type] = NormalizeSectionOrder(type,
                settings.Current.SectionOrder.GetValueOrDefault(SectionOrderKey(type)));
        }

        _ffmpegPathText = settings.Current.FfmpegPath ?? string.Empty;
        _ffprobePathText = settings.Current.FfprobePath ?? string.Empty;
        _ttsVoicePathText = settings.Current.TtsVoicePath ?? string.Empty;
        _ttsReferenceText = settings.Current.TtsReferenceText ?? string.Empty;
        _proxyEnabled = settings.Current.ProxyEnabled;
        _proxyUrlText = settings.Current.ProxyUrl ?? string.Empty;
        _debugMode = settings.Current.DebugMode;
        _sidebarWidth = settings.Current.SidebarWidthPx > 0 ? settings.Current.SidebarWidthPx : DefaultSidebarWidth;
        _inspectorWidth = settings.Current.InspectorWidthPx > 0
            ? settings.Current.InspectorWidthPx
            : DefaultInspectorWidth;

        // 旧版本的 general / video / advanced 统一归入「通用」（video、advanced 曾各自成页）。
        _activePreferencesTab = settings.Current.PreferencesTab?.ToLowerInvariant() switch
        {
            "watermark" => PreferencesTab.Watermark,
            "subtitle" => PreferencesTab.Subtitle,
            "engines" => PreferencesTab.Engines,
            "shortcuts" => PreferencesTab.Shortcuts,
            "about" => PreferencesTab.About,
            "donation" => PreferencesTab.Donation,
            _ => PreferencesTab.General
        };

        foreach (var language in _localizer.SupportedLanguages)
        {
            LanguageOptions.Add(new LanguageOptionViewModel(language, SelectLanguageOption));
        }

        PreferencesTabs.Add(new PreferencesTabViewModel(PreferencesTab.General, "Pref.Tab.General",
            Localize, SelectPreferencesTab));
        PreferencesTabs.Add(new PreferencesTabViewModel(PreferencesTab.Engines, "Pref.Tab.Engines",
            Localize, SelectPreferencesTab));
        PreferencesTabs.Add(new PreferencesTabViewModel(PreferencesTab.Watermark, "Pref.Tab.Watermark",
            Localize, SelectPreferencesTab));
        PreferencesTabs.Add(new PreferencesTabViewModel(PreferencesTab.Subtitle, "Pref.Tab.Subtitle",
            Localize, SelectPreferencesTab));
        PreferencesTabs.Add(new PreferencesTabViewModel(PreferencesTab.Shortcuts, "Pref.Tab.Shortcuts",
            Localize, SelectPreferencesTab));
        PreferencesTabs.Add(new PreferencesTabViewModel(PreferencesTab.Donation, "Pref.Tab.Donation",
            Localize, SelectPreferencesTab));
        PreferencesTabs.Add(new PreferencesTabViewModel(PreferencesTab.About, "Pref.Tab.About",
            Localize, SelectPreferencesTab));

        // 模型页包含全部模型的磁盘状态检查与引擎探测，启动时不必付这份成本；
        // 第一次打开模型页（或调用 Models 相关命令）时再创建。
        _models = new Lazy<ModelsViewModel>(() => new ModelsViewModel(_modelInstaller, _localizer, _dispatcher,
            _engines, _shell, _dialogs, modelPackages, enginePackages, packageImports, edition,
            (message, level) => ShowToast(message, level)));

        SyncLanguageOptions();
        SyncThemeOptions();
        SyncPreferencesTabs();

        Filter = "all";

        SyncPunctuationModel();
        SyncTtsModelOptions();
        SyncTtsDeviceOptions();
        SyncTtsSpeakerOptions();
        SyncTtsLanguageOptions();
        SyncAsrDeviceOptions();
        BuildSubtitleStyleOptions();
        ApplySubtitleStyle(_settings.Current.SubtitleStyle ?? new SubtitleStyle());
        NotifySettingsSaved();
        RebuildGroups();
        BuildInspector();
        NotifyCounts();
        RefreshQueue();

        _localizer.LanguageChanged += OnLanguageChanged;
        _ttsHost.StatusChanged += OnTtsServiceStatusChanged;

        _timer = new Timer(_ => _dispatcher.Post(Tick), null, 220, 220);

        // 状态栏环境信息（真实 ffmpeg 版本 / 显卡型号）后台探测，不阻塞首屏。
        _ = RefreshEnvironmentBadgesAsync();
    }

    public ObservableCollection<LanguageOptionViewModel> LanguageOptions { get; } = new();

    /// <summary>首选项「界面语言」下拉的当前项（ComboBox 双向绑定）。</summary>
    [ObservableProperty]
    private LanguageOptionViewModel? _selectedLanguageOption;

    /// <summary>首选项「外观主题」下拉：深色 / 浅色，切换即时生效（规范 §8.2）。</summary>
    public ObservableCollection<ParamOptionViewModel> ThemeOptions { get; } = new();

    [ObservableProperty]
    private ParamOptionViewModel? _selectedThemeOption;

    public ObservableCollection<PreferencesTabViewModel> PreferencesTabs { get; } = new();

    /// <summary>首选项中可选的配音模型（模型清单里已安装的 kind=tts 条目）。</summary>
    public ObservableCollection<ParamOptionViewModel> TtsModelOptions { get; } = new();

    /// <summary>配音引擎推理设备（仅 CPU / GPU 两项，手动选择）。</summary>
    public ObservableCollection<ParamOptionViewModel> TtsDeviceOptions { get; } = new();

    /// <summary>CustomVoice 后端的固定音色（其它后端改为参考音频 + 参考文本，此项不生效）。</summary>
    public ObservableCollection<ParamOptionViewModel> TtsSpeakerOptions { get; } = new();

    /// <summary>首选项中可选的识别推理设备。</summary>
    public ObservableCollection<ParamOptionViewModel> AsrDeviceOptions { get; } = new();

    /// <summary>字幕样式可选字体：取自系统已安装字体（值为字体族名）。</summary>
    public ObservableCollection<ParamOptionViewModel> SubtitleFontOptions { get; } = new();

    /// <summary>字幕样式可选的配色方案（主字色 / 描边色 / 阴影成套预设）。</summary>
    public ObservableCollection<SubtitleSchemeOptionViewModel> SubtitleSchemeOptions { get; } = new();

    /// <summary>字幕样式可选的对齐位置（值为 <see cref="SubtitleAlignment"/> 枚举名）。</summary>
    public ObservableCollection<ParamOptionViewModel> SubtitleAlignmentOptions { get; } = new();

    private readonly Lazy<ModelsViewModel> _models;

    public ModelsViewModel Models => _models.Value;

    public bool IsGeneralTabActive => ActivePreferencesTab == PreferencesTab.General;

    public bool IsWatermarkTabActive => ActivePreferencesTab == PreferencesTab.Watermark;

    public bool IsSubtitleTabActive => ActivePreferencesTab == PreferencesTab.Subtitle;

    public bool IsEnginesTabActive => ActivePreferencesTab == PreferencesTab.Engines;

    public bool IsShortcutsTabActive => ActivePreferencesTab == PreferencesTab.Shortcuts;

    public bool IsAboutTabActive => ActivePreferencesTab == PreferencesTab.About;

    public bool IsDonationTabActive => ActivePreferencesTab == PreferencesTab.Donation;

    /// <summary>
    /// 首选项底栏的「设置自动保存」提示：引擎页让位给配音服务状态，
    /// 关于页与捐助页没有任何可保存的设置项，都不显示。
    /// </summary>
    public bool ShowsSettingsSavedText
        => ActivePreferencesTab is not (PreferencesTab.Engines or PreferencesTab.About or PreferencesTab.Donation);

    /// <summary>固定的输出根目录（数据目录下的 output）。</summary>
    public string OutputDirectoryRoot => OutputDirectoryResolver.DefaultRoot;

    /// <summary>固定的模型目录（数据目录下的 models）。</summary>
    public string ModelsDirectory => _modelInstaller.ModelsRoot;

    public string TaskLogTitle => LogTask?.Name ?? string.Empty;

    public string TaskLogSubtitle
    {
        get
        {
            if (LogTask is null)
            {
                return string.Empty;
            }

            return string.IsNullOrEmpty(LogTask.DurationText)
                ? LogTask.StatusLabel
                : Localize("TaskLog.Subtitle", LogTask.StatusLabel, LogTask.DurationText);
        }
    }

    public void OpenTaskLog(QueueTaskViewModel task)
    {
        LogTask = task;
        IsTaskLogOpen = true;
        OnPropertyChanged(nameof(TaskLogTitle));
        OnPropertyChanged(nameof(TaskLogSubtitle));
    }

    [RelayCommand]
    private void CloseTaskLog() => IsTaskLogOpen = false;

    public string FfmpegStatusText => _ffmpegStatus switch
    {
        FfmpegStatus.Detecting => Localize("Pref.Video.Detecting"),
        FfmpegStatus.Found => Localize("Pref.Video.Found", ShortFfmpegVersion(_ffmpegVersion)),
        FfmpegStatus.NotFound => Localize("Pref.Video.NotFound"),
        _ => Localize("Pref.Video.NotChecked")
    };

    /// <summary>检测到的原始版本行（长），供状态文本的 ToolTip 展示。</summary>
    public string? FfmpegVersionTip => string.IsNullOrWhiteSpace(_ffmpegVersion) ? null : _ffmpegVersion;

    /// <summary>
    /// <c>ffmpeg -version</c> 首行形如
    /// <c>ffmpeg version 7.1.1-full_build-www.gyan.dev Copyright (c) 2000-2024 …</c>，
    /// 这里只取 <c>7.1.1</c> 这类紧凑版本号，避免状态条被撑破。
    /// </summary>
    private static string ShortFfmpegVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return string.Empty;
        }

        var text = raw.Trim();
        var marker = text.IndexOf("version ", StringComparison.OrdinalIgnoreCase);
        var token = marker >= 0 ? text[(marker + "version ".Length)..].TrimStart() : text;
        var space = token.IndexOf(' ');
        if (space > 0)
        {
            token = token[..space];
        }

        var dash = token.IndexOf('-');
        if (dash > 0)
        {
            token = token[..dash];
        }

        return token.Length is 0 or > 40 ? text[..Math.Min(text.Length, 40)] : token;
    }

    /// <summary>状态栏右侧的 ffmpeg 徽标：真实版本号，找不到时退化为提示文案。</summary>
    public string FfmpegBadgeText => _ffmpegStatus switch
    {
        FfmpegStatus.Found when !string.IsNullOrWhiteSpace(_ffmpegVersion)
            => $"ffmpeg {ShortFfmpegVersion(_ffmpegVersion)}",
        FfmpegStatus.Found => "ffmpeg",
        FfmpegStatus.NotFound => Localize("Status.FfmpegMissing"),
        _ => Localize("Status.FfmpegDetecting")
    };

    public IBrush FfmpegBadgeDotBrush => _ffmpegStatus switch
    {
        FfmpegStatus.Found => GreenDotBrush,
        FfmpegStatus.NotFound => AmberDotBrush,
        _ => AccentDotBrush
    };

    public string? FfmpegBadgeTip => FfmpegVersionTip;

    /// <summary>状态栏右侧的显卡徽标：型号（+ 驱动版本），探测不到时显示提示。</summary>
    public string GpuBadgeText
    {
        get
        {
            if (_gpuProbing)
            {
                return Localize("Status.GpuDetecting");
            }

            if (_gpuInfo is null)
            {
                return Localize("Status.GpuMissing");
            }

            var name = ShortenGpuName(_gpuInfo.Name);
            return string.IsNullOrWhiteSpace(_gpuInfo.DriverVersion)
                ? name
                : $"{name} · {_gpuInfo.DriverVersion}";
        }
    }

    public IBrush GpuBadgeDotBrush => _gpuProbing
        ? AccentDotBrush
        : _gpuInfo is null ? StoppedDotBrush : GreenDotBrush;

    public string? GpuBadgeTip => _gpuInfo is null
        ? null
        : string.IsNullOrWhiteSpace(_gpuInfo.DriverVersion)
            ? $"{_gpuInfo.Name} · {_gpuInfo.Backend}"
            : $"{_gpuInfo.Name} · 驱动 {_gpuInfo.DriverVersion} · {_gpuInfo.Backend}";

    /// <summary>
    /// 去掉厂商前缀，避免状态栏被「NVIDIA GeForce RTX 4070 Ti」这类长名称撑开。
    /// </summary>
    private static string ShortenGpuName(string raw)
    {
        var text = raw.Trim();
        foreach (var prefix in new[] { "NVIDIA ", "AMD ", "Intel(R) ", "GeForce ", "Radeon " })
        {
            if (text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            {
                text = text[prefix.Length..].Trim();
            }
        }

        // 只剥一层厂商前缀时保留辨识度，例如 "Radeon RX 7900 XTX" → "RX 7900 XTX"。
        if (text.StartsWith("GeForce ", StringComparison.OrdinalIgnoreCase))
        {
            text = text["GeForce ".Length..].Trim();
        }

        return text.Length <= 34 ? text : text[..33] + "…";
    }

    /// <summary>
    /// 启动时在后台补齐状态栏的 ffmpeg / 显卡信息：两件事互不依赖，一起等；
    /// 失败只让徽标退化为提示文案，不影响主流程。
    /// </summary>
    private async Task RefreshEnvironmentBadgesAsync()
    {
        FFmpegToolchain? toolchain = null;
        GpuInfo? gpu = null;
        IReadOnlySet<VideoEncoderKind>? encoders = null;

        try
        {
            toolchain = await _ffmpegLocator.ResolveAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 探测失败按「未找到」处理。
        }

        try
        {
            gpu = await _gpuProbe.DetectAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            gpu = null;
        }

        try
        {
            encoders = await _encoderProbe.GetSupportedAsync().ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 探测不出来就按「只有软件编码」处理：宁可少给选项，也不给一个跑不起来的。
            encoders = new HashSet<VideoEncoderKind>();
        }

        _dispatcher.Post(() =>
        {
            if (_disposed)
            {
                return;
            }

            if (_ffmpegStatus == FfmpegStatus.NotChecked)
            {
                _ffmpegVersion = toolchain?.Version;
                _ffmpegStatus = toolchain is null ? FfmpegStatus.NotFound : FfmpegStatus.Found;
            }

            _gpuInfo = gpu;
            _gpuProbing = false;

            var encodersResolved = _supportedVideoEncoders is null && encoders is not null;
            _supportedVideoEncoders ??= encoders;

            NotifyFfmpegStatus();
            OnPropertyChanged(nameof(GpuBadgeText));
            OnPropertyChanged(nameof(GpuBadgeDotBrush));
            OnPropertyChanged(nameof(GpuBadgeTip));

            if (encodersResolved)
            {
                // 参数区先按全量建过一次，拿到探测结果后重建，把本机用不了的硬件编码选项摘掉。
                // 只有面板里确实有视频编码字段时才重建：字幕 / 音频参数没有这一项，
                // 重建会连用户刚展开的分组和正在输入的目标语言一起清掉（看起来像「点了没反应」）。
                if (Sections.Any(section => section.Fields.Any(field => field.Key == "vcodec")))
                {
                    BuildInspector();
                }

                // 合并页可能是探测结束前打开的（那时按全量显示），这里补一次收敛。
                MergePage?.ApplySupportedEncoders(encoders);
            }
        });
    }

    public bool IsFfmpegStatusOk => _ffmpegStatus == FfmpegStatus.Found;

    public bool IsFfmpegStatusWarn => _ffmpegStatus == FfmpegStatus.NotFound;

    public bool IsFfmpegStatusIdle => _ffmpegStatus is FfmpegStatus.NotChecked or FfmpegStatus.Detecting;

    public bool IsFfmpegDetecting => _ffmpegStatus == FfmpegStatus.Detecting;

    public bool IsProxyInvalid => ProxyEnabled && !string.IsNullOrWhiteSpace(ProxyUrlText)
        && !TryParseProxyUrl(ProxyUrlText, out _);

    public string ProxyStatusText
    {
        get
        {
            if (!ProxyEnabled)
            {
                return Localize("Pref.Network.Off");
            }

            if (string.IsNullOrWhiteSpace(ProxyUrlText))
            {
                return Localize("Pref.Network.Empty");
            }

            return TryParseProxyUrl(ProxyUrlText, out _)
                ? Localize("Pref.Network.On", ProxyUrlText.Trim())
                : Localize("Pref.Network.Invalid");
        }
    }

    public bool IsPunctuationAvailable => _punctuationRestorer.ModelFileExists;

    private static bool TryParseProxyUrl(string? text, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return Uri.TryCreate(text.Trim(), UriKind.Absolute, out uri)
               && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    public string Localize(string key) => _localizer.Get(key);

    public string Localize(string key, params object?[] args) => _localizer.Format(key, args);

    /// <summary>缺模型 / 引擎的提示：国内版没有在线下载，文案要指向离线包导入。</summary>
    private string LocalizeByEdition(string downloadKey, string importKey, params object?[] args)
        => Localize(_edition.AllowsDownloads ? downloadKey : importKey, args);

    /// <summary>标题栏主标题：跟随左侧筛选，始终与列表内容一致。</summary>
    public string ProjectTitle => IsPreferencesOpen
        ? Localize("Pref.Title")
        : IsMergePage
            ? Localize("Merge.Title")
            : IsModelsPage
                ? Localize("Models.Title")
                : Filter switch
                {
                    "video" => Localize("Side.Video"),
                    "audio" => Localize("Side.Audio"),
                    "subtitle" => Localize("Side.Subtitle"),
                    _ => Localize("Side.All")
                };

    public string ProjectSummary => IsPreferencesOpen
        ? Localize("Pref.Page.Hint")
        : IsMergePage
            ? Localize("Merge.Summary")
            : IsModelsPage
                ? Localize("Models.Subtitle")
                : Localize("Project.Summary", _files.Count,
                CountOf(BatchFileType.Video), CountOf(BatchFileType.Audio), CountOf(BatchFileType.Subtitle));

    public string AllCountText => _files.Count.ToString(CultureInfo.InvariantCulture);
    public string VideoCountText => CountOf(BatchFileType.Video).ToString(CultureInfo.InvariantCulture);
    public string AudioCountText => CountOf(BatchFileType.Audio).ToString(CultureInfo.InvariantCulture);
    public string SubtitleCountText => CountOf(BatchFileType.Subtitle).ToString(CultureInfo.InvariantCulture);
    public bool IsFilesEmpty => _files.Count == 0;

    /// <summary>
    /// 空状态是否显示（U34）：拖拽时要给遮罩让位。空状态和遮罩正文都居中在同一块区域，
    /// 两层叠着会互相透出来，底部的格式清单正好压在遮罩的格式清单上，谁也看不清。
    /// </summary>
    public bool ShowEmptyState => IsFilesEmpty && !IsDragOver;

    /// <summary>
    /// 列表里有文件、但当前筛选一条都匹配不到时的空状态。
    /// 没有这个分支时整页只剩滚动区空白，用户会误以为文件被清空了。
    /// </summary>
    public bool ShowFilterEmptyState => _files.Count > 0 && Groups.Count == 0 && !IsDragOver;

    public ObservableCollection<FileGroupViewModel> Groups { get; } = new();
    public ObservableCollection<ParamSectionViewModel> Sections { get; } = new();
    public ObservableCollection<QueueTaskViewModel> QueueTasks { get; } = new();

    public bool IsFilePage => !IsMergePage && !IsModelsPage && !IsPreferencesOpen;

    // 侧栏同一时刻只允许一个菜单处于激活态：进合并 / 模型 / 首选项页时文件筛选全部让位。
    public bool IsAllFilter => IsFilePage && Filter == "all";
    public bool IsVideoFilter => IsFilePage && Filter == "video";
    public bool IsAudioFilter => IsFilePage && Filter == "audio";
    public bool IsSubtitleFilter => IsFilePage && Filter == "subtitle";

    // 模型管理在侧栏只有一个入口：显示模型页时即为激活态。
    public bool IsModelsLocalActive => IsModelsPage;

    public bool IsGroupTabActive => !IsFileMode;
    public bool IsFileTabActive => IsFileMode;

    // ==================== 布局宽度与紧凑模式（U9 / U10） ====================

    private const double CollapsedSidebarWidth = 56;
    private const double CollapsedInspectorWidth = 44;
    private const double DefaultSidebarWidth = 200;
    private const double DefaultInspectorWidth = 342;

    /// <summary>窄于此宽度进入紧凑布局：自动收起检查器，状态栏转两行。</summary>
    private const double CompactWidthThreshold = 1200;

    private double _sidebarWidth;
    private double _inspectorWidth;

    /// <summary>检查器是否由「窗口变窄」自动收起；用户手动展开后不再自动干预。</summary>
    private bool _inspectorCollapsedByLayout;

    [ObservableProperty]
    private bool _isCompactLayout;

    /// <summary>
    /// 侧栏列宽（U9）。View 通过 <c>PixelsToGridLength</c> 双向绑定到 <c>ColumnDefinition.Width</c>；
    /// 收起时固定为 rail 宽度，但不覆盖用户拖出来的宽度。
    /// </summary>
    public double SidebarWidth
    {
        get => IsSidebarCollapsed ? CollapsedSidebarWidth : Math.Clamp(_sidebarWidth, 120, 360);
        set
        {
            if (IsSidebarCollapsed || double.IsNaN(value))
            {
                return;
            }

            // 拖过头时夹到可用区间，再通知一次让分隔条立刻弹回边界。
            _sidebarWidth = Math.Clamp(value, 120, 360);
            OnPropertyChanged();
        }
    }

    /// <summary>检查器列在文件页且未收起时才显示分隔条（U9）。</summary>
    public bool ShowInspectorSplitter => IsFilePage && !IsInspectorCollapsed;

    /// <summary>侧栏列的最小宽度：折叠时允许收到 rail 宽度，展开时不低于 120。</summary>
    public double SidebarMinWidth => IsSidebarCollapsed ? 0 : 120;

    /// <summary>侧栏列的最大宽度。</summary>
    public double SidebarMaxWidth => IsSidebarCollapsed ? CollapsedSidebarWidth : 360;

    /// <summary>检查器列的最小宽度：收起 / 非文件页时为 0，展开时不低于 240。</summary>
    public double InspectorMinWidth => IsFilePage && !IsInspectorCollapsed ? 240 : 0;

    /// <summary>检查器列的最大宽度。</summary>
    public double InspectorMaxWidth => IsFilePage ? 520 : 0;

    /// <summary>
    /// 检查器列宽（U9）。非文件页时为 0（整列不占位），收起时固定为 rail 宽度；
    /// 最小 240 px，避免参数标签被压到只剩图标。
    /// </summary>
    public double InspectorWidth
    {
        get => !IsFilePage
            ? 0
            : IsInspectorCollapsed
                ? CollapsedInspectorWidth
                : Math.Clamp(_inspectorWidth, 240, 520);
        set
        {
            if (!IsFilePage || IsInspectorCollapsed || double.IsNaN(value))
            {
                return;
            }

            _inspectorWidth = Math.Clamp(value, 240, 520);
            OnPropertyChanged();
        }
    }

    /// <summary>拖拽分隔条结束后由 View 调用，把当前宽度写进设置（U9）。</summary>
    public void PersistLayout()
    {
        // 拖拽过程中 GridSplitter 会直接写列宽，可能压到约束边界之外；
        // 结束时按可用区间收回并通知一次，避免「拖到 0 后列宽与设置不一致」。
        var sidebar = Math.Clamp(_sidebarWidth, 120, 360);
        var inspector = Math.Clamp(_inspectorWidth, 240, 520);
        if (Math.Abs(sidebar - _sidebarWidth) > 0.5)
        {
            _sidebarWidth = sidebar;
            OnPropertyChanged(nameof(SidebarWidth));
        }

        if (Math.Abs(inspector - _inspectorWidth) > 0.5)
        {
            _inspectorWidth = inspector;
            OnPropertyChanged(nameof(InspectorWidth));
        }

        var current = _settings.Current;
        if (Math.Abs(current.SidebarWidthPx - _sidebarWidth) < 0.5
            && Math.Abs(current.InspectorWidthPx - _inspectorWidth) < 0.5)
        {
            return;
        }

        current.SidebarWidthPx = _sidebarWidth;
        current.InspectorWidthPx = _inspectorWidth;
        _settings.Save();
    }

    /// <summary>
    /// 窗口尺寸变化（View 在 SizeChanged 里调用）。窄窗口自动收起检查器，
    /// 变宽时只在「是布局收起的」情况下自动展开，不覆盖用户手动折叠（U10）。
    /// </summary>
    public void UpdateWindowWidth(double width)
    {
        if (double.IsNaN(width) || width <= 0)
        {
            return;
        }

        var compact = width < CompactWidthThreshold;
        if (compact == IsCompactLayout)
        {
            return;
        }

        IsCompactLayout = compact;

        if (compact)
        {
            if (!IsInspectorCollapsed)
            {
                _inspectorCollapsedByLayout = true;
                IsInspectorCollapsed = true;
            }

            return;
        }

        if (_inspectorCollapsedByLayout)
        {
            _inspectorCollapsedByLayout = false;
            IsInspectorCollapsed = false;
        }
    }

    public string MiniName
    {
        get
        {
            if (_queue.Count == 0)
            {
                return Localize("Status.QueueEmpty");
            }

            var current = CurrentTask;
            if (current is not null)
            {
                return current.Name;
            }

            return QueueAllDone
                ? Localize("Status.AllDone")
                : QueueRunning ? Localize("Status.Scheduling") : Localize("Status.Ready");
        }
    }

    public string MiniStep
    {
        get
        {
            if (_queue.Count == 0)
            {
                return Localize("Status.AddToQueueHint");
            }

            var current = CurrentTask;
            if (current is not null)
            {
                var step = current.Steps.FirstOrDefault(s => s.Status == QueueStepStatus.Running);
                var index = step is not null ? current.Steps.IndexOf(step) + 1 : current.Steps.Count;
                return Localize("Status.Step", index, current.Steps.Count, step?.Label ?? Localize("Status.Wrapping"));
            }

            if (QueueAllDone)
            {
                return Localize("Status.TaskCount", _queue.Count);
            }

            return QueueRunning ? Localize("Status.PrepareNext") : Localize("Status.ClickPlay");
        }
    }

    public double MiniProgress => CurrentTask?.Progress ?? (QueueAllDone && _queue.Count > 0 ? 100 : 0);
    public string MiniPct => $"{Math.Round(MiniProgress)}%";
    public string MiniQueueText => $"{_queue.Count(q => q.Status == BatchStatus.Done)} / {_queue.Count}";

    public IBrush MiniDotBrush => IsMiniIdle ? GreenDotBrush : IsMiniPaused ? AmberDotBrush : AccentDotBrush;

    public bool IsMiniEmpty => _queue.Count == 0;
    public bool IsMiniRunning => CurrentTask is not null && QueueRunning;
    public bool IsMiniPaused => (CurrentTask is not null && !QueueRunning) || (CurrentTask is null && _queue.Count > 0 && !QueueAllDone);
    public bool IsMiniIdle => _queue.Count == 0 || QueueAllDone;

    public bool HasNowTask => NowTask is not null;
    public bool NowEmptyVisible => NowTask is null;
    public string QueueStatsText => Localize("Status.Stats",
        _queue.Count(q => q.Status == BatchStatus.Done), _queue.Count);

    /// <summary>标题栏右侧的真实队列状态：空队列 / 就绪 / 运行中 / 已暂停 / 全部完成。</summary>
    public string QueueStatusText
    {
        get
        {
            if (_queue.Count == 0)
            {
                return Localize("Status.QueueEmpty");
            }

            var done = _queue.Count(q => q.Status == BatchStatus.Done);
            if (done == _queue.Count)
            {
                return Localize("Status.AllDone");
            }

            var tag = QueueRunning
                ? Localize("Status.RunningTag")
                : done > 0
                    ? Localize("Status.PausedTag")
                    : Localize("Status.Ready");

            return Localize("Status.QueueCompact", tag, done, _queue.Count);
        }
    }
    public string NowTagText => QueueRunning ? Localize("Status.RunningTag") : Localize("Status.PausedTag");
    public string QueuePauseText => QueueRunning ? Localize("Status.Pause") : Localize("Status.Start");

    /// <summary>有正在跑的任务时可以暂停；否则只有在存在待执行任务时才能开始。</summary>
    public bool CanToggleQueue => _queue.Count > 0
        && (QueueRunning || _queue.Any(q => q.Status == BatchStatus.Pending));

    /// <summary>存在失败或被取消的任务时，队列头部显示「重试失败项」。</summary>
    public bool HasRetryableTasks => _queue.Any(q => q.CanRetry);

    public bool CanCancelCurrentTask => QueueRunning && CurrentTask is not null;

    private QueueTaskViewModel? CurrentTask => _queue.FirstOrDefault(q => q.Status == BatchStatus.Running);
    private bool QueueAllDone => _queue.Count > 0 && _queue.All(q => q.Status == BatchStatus.Done);

    public bool IsAllChecked
    {
        get
        {
            var visible = VisibleFiles();
            return visible.Count > 0 && visible.All(f => f.IsChecked);
        }
        set
        {
            if (_syncingCheckAll)
            {
                return;
            }

            _syncingCheckAll = true;
            foreach (var file in VisibleFiles())
            {
                file.IsChecked = value;
            }

            _syncingCheckAll = false;
            RefreshSelectionCounts();
            OnPropertyChanged();
        }
    }

    public void SelectFileFromRow(BatchFileItemViewModel file)
    {
        if (_syncingSelection)
        {
            return;
        }

        ActiveFile = file;
        _currentType = file.Type;
        IsFileMode = true;
        IsInspectorCollapsed = false;
        SyncSelection(file);
        UpdateActiveRows();
        BuildInspector();
    }

    public void OnFileCheckChanged()
    {
        if (_syncingCheckAll)
        {
            return;
        }

        RefreshSelectionCounts();
    }

    public void EnqueueSingle(BatchFileItemViewModel file)
    {
        if (!HasEnabledStep(file))
        {
            ShowToast(Localize("Toast.NoOperationSingle", file.Name), ToastLevel.Warn);
            return;
        }

        var added = EnqueueFiles(new[] { file });
        ShowToast(added > 0
            ? Localize("Toast.SingleEnqueued", file.Name)
            : Localize("Toast.AlreadyQueued"));
    }


    /// <summary>切到「音视频合并」页面新建任务。</summary>
    [RelayCommand]
    private void OpenMergePage() => ShowMergePage(null);

    /// <summary>从队列恢复编辑：带上该任务保存的合并参数回到合并页面。</summary>
    public void EditMergeTask(QueueTaskViewModel task)
    {
        if (task.Merge is { } job)
        {
            // 合并现在是页面而不是窗口，收起队列弹窗才看得见编辑内容。
            IsQueueOpen = false;
            ShowMergePage(job);
        }
    }

    /// <summary>进入合并页面：新建时复用已有编辑态，从队列编辑时按任务参数重建。</summary>
    private void ShowMergePage(MergeJob? job)
    {
        IsModelsPage = false;
        IsPreferencesOpen = false;

        if (job is null && MergePage is not null)
        {
            // 复用的页面带着上次的首选项快照，这里补一次刷新，避免又回到「改了不生效」。
            MergePage.ReloadWatermark();
            IsMergePage = true;
            return;
        }

        var page = new MergeViewModel(_dialogs, _localizer, _settings, _probe, EnqueueMerge, job, _supportedVideoEncoders);
        page.CloseRequested += OnMergePageCloseRequested;

        MergePage = page;
        IsMergePage = true;
    }

    /// <summary>合并页面「取消」或「加入任务队列」后回到文件列表页。</summary>
    private void OnMergePageCloseRequested(object? sender, EventArgs e)
    {
        if (sender is MergeViewModel page)
        {
            page.CloseRequested -= OnMergePageCloseRequested;
        }

        IsMergePage = false;
    }

    /// <summary>把合并编辑结果加入任务队列，由队列以 <see cref="MediaStepKind.Merge"/> 执行。</summary>
    public void EnqueueMerge(MergeJob job)
    {
        if (string.IsNullOrWhiteSpace(job.VideoPath) || !File.Exists(job.VideoPath))
        {
            ShowToast(Localize("Toast.MergeNeedsVideo"), ToastLevel.Warn);
            return;
        }

        var normalized = job.Normalized();
        var task = new QueueTaskViewModel(
            Guid.NewGuid().ToString("N"),
            Localize("Merge.QueueName", normalized.SourceStem),
            BatchFileType.Video,
            new[] { new QueueStepViewModel(this, "Step.Merge") },
            this,
            normalized);

        _queue.Add(task);
        task.AddLog(Localize("TaskLog.Source", normalized.VideoPath));
        RefreshQueue();
        IsQueueOpen = true;
        ShowToast(Localize("Toast.MergeEnqueued", normalized.SourceStem));
    }


    public IReadOnlyList<string> GetSectionOrder(BatchFileType type)
        => _sectionOrder.TryGetValue(type, out var order)
            ? order
            : ParamSchema.For(type).Select(section => section.OpKey).ToList();

    public IReadOnlyList<string> GetExecutionOrder(BatchFileType type)
        => ParamSchema.ExecutionOrder(type);

    public bool IsSectionExpanded(string opKey) => _sectionExpanded.GetValueOrDefault(opKey);

    public void SetSectionExpanded(string opKey, bool expanded)
        => _sectionExpanded[opKey] = expanded;

    private static string SectionOrderKey(BatchFileType type) => type switch
    {
        BatchFileType.Video => "video",
        BatchFileType.Audio => "audio",
        _ => "subtitle"
    };

    private static List<string> NormalizeSectionOrder(BatchFileType type, List<string>? stored)
    {
        var definitions = ParamSchema.For(type);
        var result = new List<string>();

        if (stored is not null)
        {
            foreach (var opKey in stored)
            {
                if (!result.Contains(opKey) && definitions.Any(section => section.OpKey == opKey))
                {
                    result.Add(opKey);
                }
            }
        }

        foreach (var section in definitions)
        {
            if (!result.Contains(section.OpKey))
            {
                result.Add(section.OpKey);
            }
        }

        return result;
    }

    public ParamSectionViewModel? DraggingSection { get; private set; }

    public bool BeginSectionDrag(ParamSectionViewModel? section)
    {
        if (section is null || !section.IsReorderable || !Sections.Contains(section))
        {
            return false;
        }

        CancelSectionDrag();
        DraggingSection = section;
        section.IsDragging = true;
        return true;
    }

    public void UpdateSectionDropTarget(int index, bool insertAfter = false)
    {
        if (DraggingSection is null || Sections.Count == 0)
        {
            return;
        }

        var target = Math.Clamp(index, 0, Sections.Count - 1);
        for (var i = 0; i < Sections.Count; i++)
        {
            var isTarget = i == target && !ReferenceEquals(Sections[i], DraggingSection);
            Sections[i].IsDropTarget = isTarget;
            Sections[i].IsDropBefore = isTarget && !insertAfter;
            Sections[i].IsDropAfter = isTarget && insertAfter;
        }
    }

    public void CompleteSectionDrag()
    {
        if (DraggingSection is null)
        {
            return;
        }

        var section = DraggingSection;
        var target = Sections.ToList().FindIndex(item => item.IsDropTarget);
        var insertAfter = target >= 0 && Sections[target].IsDropAfter;
        CancelSectionDrag();

        if (target >= 0)
        {
            MoveSectionTo(section, target + (insertAfter ? 1 : 0));
        }
    }

    public void CancelSectionDrag()
    {
        if (DraggingSection is not null)
        {
            DraggingSection.IsDragging = false;
        }

        DraggingSection = null;

        foreach (var section in Sections)
        {
            section.IsDropTarget = false;
            section.IsDropBefore = false;
            section.IsDropAfter = false;
        }
    }

    public void MoveSectionTo(ParamSectionViewModel? section, int targetIndex)
    {
        if (section is null)
        {
            return;
        }

        if (!_sectionOrder.TryGetValue(_currentType, out var order))
        {
            return;
        }

        var from = Sections.IndexOf(section);
        if (from < 0)
        {
            return;
        }

        var slot = Math.Clamp(targetIndex, 0, order.Count);
        if (slot > from)
        {
            slot--;
        }

        if (slot == from)
        {
            return;
        }

        order.Remove(section.OpKey);
        order.Insert(slot, section.OpKey);

        _settings.Current.SectionOrder[SectionOrderKey(_currentType)] = order.ToList();
        _settings.Save();

        BuildInspector();
        OnParamsEdited();
    }

    public void SelectGroupParams(BatchFileType type)
    {
        _currentType = type;
        IsFileMode = false;
        ActiveFile = null;
        IsInspectorCollapsed = false;
        SyncSelection(null);
        UpdateActiveRows();
        BuildInspector();
    }

    public QueueTaskViewModel? DraggingTask { get; private set; }

    public bool BeginQueueDrag(QueueTaskViewModel? task)
    {
        if (task is null || !task.CanDrag || !_queue.Contains(task))
        {
            return false;
        }

        CancelQueueDrag();
        DraggingTask = task;
        task.IsDragging = true;
        return true;
    }

    public void UpdateQueueDropTarget(int index, bool insertAfter = false)
    {
        if (DraggingTask is null || _queue.Count == 0)
        {
            return;
        }

        var target = Math.Clamp(index, 0, _queue.Count - 1);
        for (var i = 0; i < _queue.Count; i++)
        {
            var isTarget = i == target && !ReferenceEquals(_queue[i], DraggingTask);
            _queue[i].IsDropTarget = isTarget;
            _queue[i].IsDropBefore = isTarget && !insertAfter;
            _queue[i].IsDropAfter = isTarget && insertAfter;
        }
    }

    public void CompleteQueueDrag()
    {
        if (DraggingTask is null)
        {
            return;
        }

        var task = DraggingTask;
        var target = _queue.FindIndex(q => q.IsDropTarget);
        var insertAfter = target >= 0 && _queue[target].IsDropAfter;
        CancelQueueDrag();

        if (target >= 0)
        {
            MoveTaskTo(task, target + (insertAfter ? 1 : 0));
        }
    }

    public void CancelQueueDrag()
    {
        if (DraggingTask is not null)
        {
            DraggingTask.IsDragging = false;
        }

        DraggingTask = null;

        foreach (var task in _queue)
        {
            task.IsDropTarget = false;
            task.IsDropBefore = false;
            task.IsDropAfter = false;
        }
    }

    public void MoveTaskTo(QueueTaskViewModel? task, int targetIndex)
    {
        if (task is null || !task.CanDrag)
        {
            return;
        }

        var from = _queue.IndexOf(task);
        if (from < 0 || _queue.Count < 2)
        {
            return;
        }

        var slot = Math.Clamp(targetIndex, 0, _queue.Count);
        if (slot > from)
        {
            slot--;
        }

        if (slot == from)
        {
            return;
        }

        _queue.RemoveAt(from);
        _queue.Insert(slot, task);
        RefreshQueue();
    }

    public void RemoveTask(QueueTaskViewModel? task)
    {
        if (task is null || !task.CanRemove)
        {
            return;
        }

        _queue.Remove(task);
        task.IsDragging = false;
        task.IsDropTarget = false;

        if (ReferenceEquals(DraggingTask, task))
        {
            DraggingTask = null;
        }

        var file = FindFile(task.FileId);
        if (file is not null)
        {
            file.Status = BatchStatus.Pending;
            file.Progress = 0;
        }

        RefreshQueue();
    }

    public void ApplyParam(string key, string value)
    {
        SetParamValue(key, value);

        // 配音模型与内置音色从首选项移到配音面板后仍是全局引擎配置：写入同一份设置，
        // 引擎服务与「语言 / 参考音频」的可用性判断都读这里。
        if (key == "ttsModel")
        {
            if (!string.Equals(_settings.Current.TtsModelId, value, StringComparison.Ordinal))
            {
                _settings.Current.TtsModelId = value;
                _settings.Save();
                NotifySettingsSaved();
                NotifyTtsService();
            }
        }
        else if (key == "ttsSpeaker")
        {
            var speaker = NormalizeReferenceText(value) ?? TtsModelLocator.DefaultSpeaker;
            if (!string.Equals(_settings.Current.TtsSpeaker, speaker, StringComparison.OrdinalIgnoreCase))
            {
                _settings.Current.TtsSpeaker = speaker;
                _settings.Save();
                NotifySettingsSaved();
                NotifyTtsService();
            }
        }

        OnParamsEdited();

        if (key is "asrModel" or "ttsModel")
        {
            _dispatcher.Post(BuildInspector);
        }
    }

    private void SetParamValue(string key, string value)
    {
        if (IsFileMode && ActiveFile is not null)
        {
            ActiveFile.Overrides.Values[key] = value;
        }
        else
        {
            _groupParams[_currentType].Values[key] = value;
        }
    }

    /// <summary>清除某个参数的显式取值（文件覆盖 / 分组取值），回落到默认值并返回回落后的值。</summary>
    public string ClearParam(string key)
    {
        var removed = IsFileMode && ActiveFile is not null
            ? ActiveFile.Overrides.Values.Remove(key)
            : _groupParams[_currentType].Values.Remove(key);

        if (removed)
        {
            OnParamsEdited();
        }

        var value = EffectiveValue(key);

        // 目标语言清空后按默认语言显示，输入框不会空着但引擎仍在用默认值。
        return key == "translateTarget" && string.IsNullOrWhiteSpace(value)
            ? TargetLanguages.DefaultCode
            : value;
    }

    public void ApplySegments(string key, IReadOnlyList<SegmentRange> segments)
    {
        var clones = segments.Select(s => new SegmentRange(s.Start, s.End)).ToList();

        if (IsFileMode && ActiveFile is not null)
        {
            ActiveFile.Overrides.Segments = clones;
        }
        else
        {
            var target = _groupParams[_currentType].Segments;
            target.Clear();
            target.AddRange(clones);
        }

        OnParamsEdited();
    }

    public void ApplyOp(string opKey, bool enabled, ParamSectionViewModel? source = null)
    {
        if (IsFileMode && ActiveFile is not null)
        {
            ActiveFile.Overrides.Ops[opKey] = enabled;
        }
        else
        {
            _groupParams[_currentType].Ops[opKey] = enabled;
        }

        foreach (var section in Sections)
        {
            if (!ReferenceEquals(section, source) && section.OpKey == opKey)
            {
                section.SetEnabledSilently(enabled);
            }
        }

        OnParamsEdited();
    }

    [RelayCommand]
    private void SelectFilter(string? filter)
    {
        Filter = filter ?? "all";
        IsMergePage = false;
        IsModelsPage = false;
        IsPreferencesOpen = false;
        RebuildGroups();
        RefreshSelectionCounts();
    }

    [RelayCommand]
    private void SetInspectorMode(string? mode)
    {
        if (mode == "file" && ActiveFile is null)
        {
            return;
        }

        IsFileMode = mode == "file";
        BuildInspector();
    }

    [RelayCommand]
    private void ToggleInspector()
    {
        // 用户手动展开后，紧凑布局不再自动把它收回去（U10）。
        _inspectorCollapsedByLayout = false;
        IsInspectorCollapsed = !IsInspectorCollapsed;
    }

    [RelayCommand]
    private void ToggleSidebar() => IsSidebarCollapsed = !IsSidebarCollapsed;

    [RelayCommand]
    private void EnqueueSelected()
    {
        var targets = _files.Where(f => f.IsChecked).ToList();
        if (targets.Count == 0)
        {
            ShowToast(Localize("Toast.SelectFirst"), ToastLevel.Warn);
            return;
        }

        // 未勾选任何操作的文件入队只会得到一条空任务，直接在入口拦掉并说明原因。
        var runnable = targets.Where(HasEnabledStep).ToList();
        if (runnable.Count == 0)
        {
            ShowToast(Localize("Toast.NoOperation"), ToastLevel.Warn);
            return;
        }

        var added = EnqueueFiles(runnable);
        var skipped = targets.Count - runnable.Count;
        ShowToast(skipped > 0
            ? Localize("Toast.EnqueuedWithSkipped", added, skipped)
            : added > 0
                ? Localize("Toast.Enqueued", added)
                : Localize("Toast.SelectionQueued"));
        IsQueueOpen = true;
    }

    [RelayCommand]
    private void RemoveSelected()
    {
        var targets = _files.Where(f => f.IsChecked).ToList();
        if (targets.Count == 0)
        {
            ShowToast(Localize("Toast.SelectFirst"), ToastLevel.Warn);
            return;
        }

        RemoveFiles(targets);
        ShowToast(Localize("Toast.Removed", targets.Count));
    }

    /// <summary>文件项末尾的删除按钮：只移除这一个文件（连同它已入队的任务）。</summary>
    public void RemoveFile(BatchFileItemViewModel file)
    {
        if (!_files.Contains(file))
        {
            return;
        }

        RemoveFiles([file]);
        ShowToast(Localize("Toast.Removed", 1));
    }

    private void RemoveFiles(IReadOnlyList<BatchFileItemViewModel> targets)
    {
        foreach (var file in targets)
        {
            _files.Remove(file);
            _queue.RemoveAll(q => q.FileId == file.Id);
        }

        if (ActiveFile is not null && targets.Contains(ActiveFile))
        {
            ActiveFile = null;
            IsFileMode = false;
        }

        if (_queue.Count == 0)
        {
            QueueRunning = false;
        }

        RebuildGroups();
        BuildInspector();
        RefreshQueue();
        NotifyCounts();
        RefreshSelectionCounts();
    }

    [RelayCommand]
    private void ClearFiles()
    {
        if (_files.Count == 0)
        {
            ShowToast(Localize("Toast.ListEmpty"), ToastLevel.Warn);
            return;
        }

        var count = _files.Count;
        _runCts?.Cancel();
        CancelQueueDrag();
        _files.Clear();
        _queue.Clear();
        ActiveFile = null;
        IsFileMode = false;
        QueueRunning = false;

        RebuildGroups();
        BuildInspector();
        RefreshQueue();
        NotifyCounts();
        RefreshSelectionCounts();
        ShowToast(Localize("Toast.Cleared", count));
    }

    [RelayCommand]
    private void ToggleQueue()
    {
        if (_queue.Count == 0)
        {
            ShowToast(Localize("Toast.QueueEmpty"), ToastLevel.Warn);
            return;
        }

        if (QueueRunning)
        {
            QueueRunning = false;
            _runCts?.Cancel();
            ShowToast(Localize("Toast.QueuePaused"), ToastLevel.Info);
            NowTask = CurrentTask;
            RefreshQueueRows();
            UpdateQueueHint();
            return;
        }

        var pending = _queue.Where(q => q.Status == BatchStatus.Pending).ToList();
        if (pending.Count == 0)
        {
            var toast = ShowToast(QueueAllDone ? Localize("Toast.QueueDone") : Localize("Toast.QueueNoPending"),
                QueueAllDone ? ToastLevel.Success : ToastLevel.Warn);

            // 队列跑完后最可能的下一步是去看结果，顺手给个入口。
            if (QueueAllDone)
            {
                toast.PrimaryActionText = Localize("Toast.Action.OpenOutput");
                toast.PrimaryActionCommand = OpenOutputFolderCommand;
            }

            return;
        }

        // 待执行任务全都没有步骤时，直接拦下，而不是跑一串空任务。
        if (!pending.Any(HasRunnableSteps))
        {
            ShowToast(Localize("Toast.NoOperation"), ToastLevel.Warn);
            return;
        }

        // 先确认运行时与模型齐全，缺什么直接列出下载入口，不让任务跑到一半才报错。
        if (!EnsurePrerequisites(pending))
        {
            return;
        }

        QueueRunning = true;
        ShowToast(Localize("Toast.QueueStarted"));
        NowTask = CurrentTask;
        RefreshQueueRows();
        UpdateQueueHint();
    }

    /// <summary>重试单个失败 / 取消的任务：重置步骤后插到队首，队列空闲时立即恢复执行。</summary>
    public void RetryTask(QueueTaskViewModel? task)
    {
        if (task is null || !task.CanRetry)
        {
            return;
        }

        ResetForRetry(task);
        MoveToQueueFront(new[] { task });
        RefreshQueue();
        StartQueueIfIdle();
        ShowToast(Localize("Toast.TaskRetried", task.Name));
    }

    /// <summary>把队列里所有失败 / 被取消的任务一起重置并重排到待执行位置。</summary>
    [RelayCommand]
    private void RetryFailedTasks()
    {
        var targets = _queue.Where(q => q.CanRetry).ToList();
        if (targets.Count == 0)
        {
            ShowToast(Localize("Toast.NoFailedTasks"), ToastLevel.Warn);
            return;
        }

        foreach (var task in targets)
        {
            ResetForRetry(task);
        }

        MoveToQueueFront(targets);
        RefreshQueue();
        StartQueueIfIdle();
        ShowToast(Localize("Toast.TasksRetried", targets.Count));
    }

    /// <summary>只取消当前正在执行的任务，队列保持运行并继续后面的任务。</summary>
    [RelayCommand]
    private void CancelCurrentTask()
    {
        var task = CurrentTask;
        if (task is null || !QueueRunning)
        {
            ShowToast(Localize("Toast.NoRunningTask"), ToastLevel.Warn);
            return;
        }

        _cancelledTask = task;
        _runCts?.Cancel();
        ShowToast(Localize("Toast.TaskCancelling", task.Name), ToastLevel.Info);
    }

    [RelayCommand]
    private void OpenQueue() => IsQueueOpen = true;

    [RelayCommand]
    private void CloseQueue() => IsQueueOpen = false;

    [RelayCommand]
    private void ResetOverrides()
    {
        if (ActiveFile is null)
        {
            return;
        }

        ActiveFile.Overrides.Clear();
        OnParamsEdited();
        BuildInspector();
        ShowToast(Localize("Toast.OverridesCleared"));
    }

    [RelayCommand]
    private async Task AddFilesAsync(CancellationToken cancellationToken)
    {
        IReadOnlyList<string> paths;
        try
        {
            paths = await _dialogs.PickOpenFilesAsync(Localize("Top.AddFiles"), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            ShowToast(Localize("Toast.DialogFailed", ex.Message), ToastLevel.Error);
            return;
        }

        if (paths.Count == 0)
        {
            return;
        }

        await ImportFilesAsync(paths, cancellationToken);
    }

    public async Task<int> ImportFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        var added = 0;
        var duplicated = 0;
        var unsupported = 0;
        BatchFileItemViewModel? lastAdded = null;

        foreach (var path in paths)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            var type = BatchFileTypes.FromPath(path);
            if (type is null)
            {
                unsupported++;
                continue;
            }

            if (_files.Any(f => string.Equals(f.SourcePath, path, StringComparison.OrdinalIgnoreCase)))
            {
                duplicated++;
                continue;
            }

            var name = Path.GetFileName(path);
            var fileSize = TryGetFileSize(path);
            var data = type == BatchFileType.Subtitle
                ? new BatchFileData($"n{++_nextFileId}", name, type.Value, FormatSize(fileSize), "—", BuildSubtitleInfo(path))
                : await BuildMediaFileDataAsync(path, name, type.Value, fileSize, cancellationToken);

            var file = new BatchFileItemViewModel(data, new FileOverrides(), this) { SourcePath = path };
            file.RefreshChips(_groupParams[type.Value]);
            _files.Add(file);
            lastAdded = file;
            added++;
        }

        if (added == 0)
        {
            ShowToast(duplicated > 0
                ? Localize("Toast.AllDuplicated")
                : unsupported > 0 ? Localize("Toast.NoSupportedFiles") : Localize("Toast.NothingAdded"));
            return 0;
        }

        if (lastAdded is not null && Filter != "all" && Filter != FilterKeyOf(lastAdded.Type))
        {
            Filter = "all";
        }

        RebuildGroups();
        NotifyCounts();
        RefreshSelectionCounts();

        if (lastAdded is not null)
        {
            SelectFileFromRow(lastAdded);
        }

        var summary = Localize("Toast.Added", added);
        if (duplicated > 0)
        {
            summary += Localize("Toast.AddedSkippedDuplicate", duplicated);
        }

        if (unsupported > 0)
        {
            summary += Localize("Toast.AddedSkippedUnsupported", unsupported);
        }

        ShowToast(summary);
        return added;
    }

    public Task<int> ImportDroppedFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
    {
        var expanded = new List<string>(paths.Count);
        var foldersScanned = 0;

        foreach (var path in paths)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                break;
            }

            if (!Directory.Exists(path))
            {
                expanded.Add(path);
                continue;
            }

            foldersScanned++;
            try
            {
                expanded.AddRange(Directory.EnumerateFiles(path, "*", new EnumerationOptions
                {
                    RecurseSubdirectories = false,
                    IgnoreInaccessible = true,
                }).Where(file => BatchFileTypes.FromPath(file) is not null));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ShowToast(Localize("Toast.FolderUnreadable", Path.GetFileName(path)), ToastLevel.Error);
            }
        }

        if (expanded.Count == 0)
        {
            if (foldersScanned > 0)
            {
                ShowToast(Localize("Toast.FolderNoSupported"), ToastLevel.Warn);
            }
            else
            {
                ShowToast(Localize("Toast.NoSupportedFiles"), ToastLevel.Warn);
            }

            return Task.FromResult(0);
        }

        return ImportFilesAsync(expanded, cancellationToken);
    }

    private async Task<BatchFileData> BuildMediaFileDataAsync(string path, string name, BatchFileType type,
        long fileSize, CancellationToken cancellationToken)
    {
        MediaProbeInfo? info;
        try
        {
            info = await _probe.ProbeAsync(path, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            info = null;
        }

        var size = info?.SizeBytes > 0 ? info.SizeBytes : fileSize;
        return new BatchFileData($"n{++_nextFileId}", name, type, FormatSize(size),
            FormatDuration(info?.Duration), BuildMediaInfo(type, info));
    }

    private static long TryGetFileSize(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch
        {
            return 0;
        }
    }

    private static string FormatSize(long bytes)
    {
        const double kilobyte = 1024;
        const double megabyte = kilobyte * 1024;
        const double gigabyte = megabyte * 1024;

        if (bytes >= gigabyte)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / gigabyte:0.##} GB");
        }

        if (bytes >= megabyte)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / megabyte:0.#} MB");
        }

        if (bytes >= kilobyte)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{bytes / kilobyte:0.#} KB");
        }

        return $"{bytes} B";
    }

    private static string FormatDuration(TimeSpan? duration)
    {
        if (duration is null)
        {
            return "—";
        }

        var value = duration.Value;
        return $"{(int)value.TotalHours:00}:{value.Minutes:00}:{value.Seconds:00}";
    }

    private string BuildMediaInfo(BatchFileType type, MediaProbeInfo? info)
    {
        if (info is null)
        {
            return Localize("Meta.Unknown");
        }

        if (type == BatchFileType.Video && info.Width is int width && info.Height is int height)
        {
            return info.VideoCodec is null ? $"{width}×{height}" : $"{width}×{height} · {info.VideoCodec}";
        }

        if (type == BatchFileType.Audio && info.SampleRate is int sampleRate)
        {
            var kilohertz = string.Create(CultureInfo.InvariantCulture, $"{sampleRate / 1000.0:0.#} kHz");
            return info.Channels switch
            {
                1 => Localize("Meta.Mono", kilohertz),
                2 => Localize("Meta.Stereo", kilohertz),
                > 2 => Localize("Meta.Channels", kilohertz, info.Channels),
                _ => kilohertz
            };
        }

        return info.VideoCodec ?? info.AudioCodec ?? Localize("Meta.Unknown");
    }

    private string BuildSubtitleInfo(string path)
    {
        try
        {
            var extension = Path.GetExtension(path);
            var isTimedText = extension.Equals(".srt", StringComparison.OrdinalIgnoreCase)
                || extension.Equals(".vtt", StringComparison.OrdinalIgnoreCase);

            var count = 0;
            foreach (var line in File.ReadLines(path))
            {
                var matched = isTimedText
                    ? line.Contains("-->", StringComparison.Ordinal)
                    : line.TrimStart().StartsWith("Dialogue:", StringComparison.OrdinalIgnoreCase);

                if (matched)
                {
                    count++;
                }
            }

            return count > 0 ? Localize("Meta.SubtitleCount", count) : Localize("Meta.SubtitleEmpty");
        }
        catch
        {
            return "—";
        }
    }

    private static string FilterKeyOf(BatchFileType type) => type switch
    {
        BatchFileType.Video => "video",
        BatchFileType.Audio => "audio",
        _ => "subtitle"
    };

    /// <summary>切到「模型管理」页面（与合并页、文件列表页互斥）。</summary>
    [RelayCommand]
    private void OpenModelsPage()
    {
        Models.RefreshStates();
        IsMergePage = false;
        IsPreferencesOpen = false;
        IsModelsPage = true;
    }

    [RelayCommand]
    private async Task OpenPreferencesAsync(CancellationToken cancellationToken)
    {
        PersistFfmpegPaths();
        ApplyProxySettings();
        SyncLanguageOptions();
        SyncThemeOptions();
        SyncPreferencesTabs();
        SyncTtsModelOptions();
        SyncTtsDeviceOptions();
        SyncAsrDeviceOptions();

        // 首选项是页面：进入时退出其它页面，避免文件页的标题栏/检查器与它同时可见。
        IsMergePage = false;
        IsModelsPage = false;
        IsPreferencesOpen = true;

        await RefreshTtsEngineInfoAsync(cancellationToken).ConfigureAwait(true);
        await RefreshAsrDevicesAsync(cancellationToken).ConfigureAwait(true);
    }

    /// <summary>离开首选项页：路径与代理的落盘统一由 <see cref="OnIsPreferencesOpenChanged"/> 处理，
    /// 侧栏切换、Esc、打开其它页面都会走同一条收尾逻辑。</summary>
    private void ClosePreferences() => IsPreferencesOpen = false;

    private void SelectPreferencesTab(PreferencesTab tab)
    {
        ActivePreferencesTab = tab;
        SyncPreferencesTabs();

        var key = tab switch
        {
            PreferencesTab.Watermark => "watermark",
            PreferencesTab.Subtitle => "subtitle",
            PreferencesTab.Engines => "engines",
            PreferencesTab.Shortcuts => "shortcuts",
            PreferencesTab.About => "about",
            PreferencesTab.Donation => "donation",
            _ => "general"
        };

        if (_settings.Current.PreferencesTab != key)
        {
            _settings.Current.PreferencesTab = key;
            _settings.Save();
        }

        // FFmpeg 组现在挂在「通用」页，首次进入时补一次自动探测。
        if (tab == PreferencesTab.General && _ffmpegStatus == FfmpegStatus.NotChecked)
        {
            DetectFfmpegCommand.Execute(null);
        }
    }

    private void SyncPreferencesTabs()
    {
        foreach (var item in PreferencesTabs)
        {
            item.IsSelected = item.Tab == ActivePreferencesTab;
        }
    }

    // ===== 关于页 =====
    private static readonly string ApplicationVersion = FormatApplicationVersion();
    private string? _latestVersion;
    private string? _latestVersionPageUrl;

    /// <summary>更新检查的当前状态；文案在 <see cref="UpdateStatusText"/> 里按语言生成。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UpdateStatusText))]
    [NotifyPropertyChangedFor(nameof(HasUpdate))]
    private UpdateCheckState _updateState = UpdateCheckState.Idle;

    /// <summary>请求进行中，用来置灰「检查更新」按钮。</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckUpdateCommand))]
    private bool _isCheckingUpdate;

    public string AboutVersionText => _localizer.Format("Pref.About.Version", ApplicationVersion);

    public string UpdateStatusText => UpdateState switch
    {
        UpdateCheckState.Checking => Localize("Pref.About.Update.Checking"),
        UpdateCheckState.UpToDate => Localize("Pref.About.Update.UpToDate"),
        UpdateCheckState.Available => Localize("Pref.About.Update.Available", _latestVersion ?? string.Empty),
        UpdateCheckState.Failed => Localize("Pref.About.Update.Failed"),
        _ => Localize("Pref.About.Update.Idle")
    };

    public bool HasUpdate => UpdateState == UpdateCheckState.Available;

    /// <summary>按钮可用性：只在请求飞行中禁用，失败后允许重试。</summary>
    private bool CanCheckUpdate => !IsCheckingUpdate;

    [RelayCommand(CanExecute = nameof(CanCheckUpdate))]
    private async Task CheckUpdateAsync(CancellationToken cancellationToken)
    {
        UpdateState = UpdateCheckState.Checking;
        IsCheckingUpdate = true;

        try
        {
            var info = await _updateChecker.CheckLatestAsync(cancellationToken).ConfigureAwait(true);
            if (info is null)
            {
                UpdateState = UpdateCheckState.Failed;
                return;
            }

            _latestVersion = info.Version;
            // 有本平台附件就直接给下载地址，否则回到发行版页面（用户自己挑）。
            _latestVersionPageUrl = info.DownloadUrl ?? info.PageUrl;
            UpdateState = ReleaseVersion.IsNewer(info.Version, ApplicationVersion)
                ? UpdateCheckState.Available
                : UpdateCheckState.UpToDate;
        }
        catch (OperationCanceledException)
        {
            // 用户主动取消（关闭首选项 / 退出），退回未检查状态，不报错。
            UpdateState = UpdateCheckState.Idle;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"检查更新失败: {ex}");
            UpdateState = UpdateCheckState.Failed;
        }
        finally
        {
            IsCheckingUpdate = false;
        }
    }

    [RelayCommand]
    private void OpenOfficialSite() => OpenExternalLink(_edition.Links.OfficialWebsite ?? string.Empty);

    [RelayCommand]
    private void OpenDocumentation() => OpenExternalLink(_edition.Links.UsageDocs ?? string.Empty);

    [RelayCommand]
    private void OpenVideoTutorial() => OpenExternalLink(_edition.Links.VideoTutorial ?? string.Empty);

    /// <summary>links.videoTutorial / devTutorial 配好后才显示对应入口。</summary>
    public bool CanOpenVideoTutorial => !string.IsNullOrWhiteSpace(_edition.Links.VideoTutorial);

    [RelayCommand]
    private void OpenDevTutorial() => OpenExternalLink(_edition.Links.DevTutorial ?? string.Empty);

    public bool CanOpenDevTutorial => !string.IsNullOrWhiteSpace(_edition.Links.DevTutorial);

    /// <summary>links.github 配好后才显示 GitHub 入口，避免出现打不开的空链接。</summary>
    public bool CanOpenGitHub => !string.IsNullOrWhiteSpace(_edition.Links.Github);

    [RelayCommand]
    private void OpenGitHub() => OpenExternalLink(_edition.Links.Github ?? string.Empty);

    /// <summary>links.gitee 配好后才显示 Gitee 入口。</summary>
    public bool CanOpenGitee => !string.IsNullOrWhiteSpace(_edition.Links.Gitee);

    [RelayCommand]
    private void OpenGitee() => OpenExternalLink(_edition.Links.Gitee ?? string.Empty);

    /// <summary>国内版：关于页展示支付宝 / 微信赞赏二维码。</summary>
    public bool IsDomesticEdition => _edition.IsDomestic;

    /// <summary>国际版（与 <see cref="IsDomesticEdition"/> 互斥）：关于页展示 Ko-fi。</summary>
    public bool IsInternationalEdition => !_edition.IsDomestic;

    /// <summary>links.donation 配好后才显示「赞赏」入口。</summary>
    public bool CanOpenDonation => !string.IsNullOrWhiteSpace(_edition.Links.Donation);

    [RelayCommand]
    private void OpenDonation() => OpenExternalLink(_edition.Links.Donation ?? string.Empty);

    [RelayCommand]
    private void OpenLatestRelease()
        => OpenExternalLink(_latestVersionPageUrl
                            ?? _edition.Links.UpdateManifest
                            ?? _edition.Links.OfficialWebsite
                            ?? string.Empty);

    private void OpenExternalLink(string url)
    {
        if (string.IsNullOrWhiteSpace(url))
        {
            return;
        }

        if (!_shell.OpenUrl(url))
        {
            ShowToast(Localize("Toast.OpenLinkFailed", url), ToastLevel.Error);
        }
    }

    /// <summary>版本号取 csproj 的 &lt;Version&gt;（<c>0.1.0.0</c> 这种四段值去掉修订号再展示）。</summary>
    private static string FormatApplicationVersion()
    {
        var version = typeof(App).Assembly.GetName().Version;
        return version is null ? "0.1.0" : $"{version.Major}.{version.Minor}.{version.Build}";
    }

    /// <summary>T6：参数面板里「字幕文件」字段的浏览按钮。</summary>
    private Task<string?> PickSubtitleFileAsync(CancellationToken cancellationToken)
        => _dialogs.PickSubtitleAsync(Localize("Param.SubtitleFile"), cancellationToken);

    /// <summary>
    /// 「字幕文件」只在「内嵌 / 烧录」两种字幕模式下有意义，其余模式隐藏，避免出现看得见但不起作用的选项。
    /// </summary>
    private static void ApplySubtitleFieldVisibility(ParamSectionViewModel section)
    {
        var mode = section.Fields.OfType<SelectFieldViewModel>()
            .FirstOrDefault(field => field.Key == "subtitleMode");
        var file = section.Fields.OfType<PathFieldViewModel>()
            .FirstOrDefault(field => field.Key == "subtitleFile");

        if (mode is null || file is null)
        {
            return;
        }

        file.IsVisible = IsSubtitleFileMode(mode.SelectedOption?.Value);
        mode.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(SelectFieldViewModel.SelectedOption))
            {
                file.IsVisible = IsSubtitleFileMode(mode.SelectedOption?.Value);
            }
        };
    }

    private static bool IsSubtitleFileMode(string? mode) => mode is "embed" or "burn";

    /// <summary>用系统文件管理器打开模型目录。</summary>
    [RelayCommand]
    private void OpenModelsFolder()
    {
        var path = ModelsDirectory;
        if (!_shell.OpenFolder(path))
        {
            ShowToast(Localize("Toast.OpenFolderFailed", path), ToastLevel.Error);
        }
    }

    /// <summary>把字幕样式恢复为内置默认值。</summary>
    [RelayCommand]
    private void ResetSubtitleStyle() => ApplySubtitleStyle(new SubtitleStyle());

    /// <summary>用系统文件管理器打开固定的输出根目录。</summary>
    [RelayCommand]
    private void OpenOutputFolder()
    {
        var path = OutputDirectoryRoot;
        if (!_shell.OpenFolder(path))
        {
            ShowToast(Localize("Toast.OpenFolderFailed", path), ToastLevel.Error);
        }
    }

    /// <summary>当前配音引擎设备设置。</summary>
    private TtsInferenceDevice TtsDevice => TtsInferenceDevice.FromSetting(_settings.Current.TtsDevice);

    /// <summary>按设备设置挑选构建：CPU 优先 cpu 构建，GPU 优先 cuda/rocm/vulkan/metal 构建。</summary>
    private EngineVariantPreference TtsVariantPreference => TtsDevice.UseGpu
        ? EngineVariantPreference.Gpu
        : EngineVariantPreference.Cpu;

    /// <summary>
    /// 刷新首选项里的引擎信息（版本 · 变体 · 目录）。安装入口统一在「模型管理 → 本地模型」顶部，
    /// 这里只做只读展示；未安装时指向那一页，不再提供按钮。
    /// </summary>
    private async Task RefreshTtsEngineInfoAsync(CancellationToken cancellationToken)
    {
        try
        {
            var spec = ResolveTtsEngineSpec();
            var runtime = await _engines.Locator(spec)
                .ResolveAsync(null, cancellationToken, TtsVariantPreference, managedOnly: true)
                .ConfigureAwait(true);

            if (runtime is not null)
            {
                var version = runtime.Version is null
                    ? $"{spec.DisplayName} · {Localize("Pref.Tts.EngineUnknownVersion")}"
                    : $"{spec.DisplayName} {runtime.Version}";
                TtsEngineInfoText = TtsDevice.UseGpu && spec.IsCpuVariant(runtime.Variant)
                    ? Localize("Pref.Tts.EngineCpuFallback", version, runtime.Variant, runtime.Directory)
                    : Localize("Pref.Tts.EngineInfo", version, runtime.Variant, runtime.Directory);
                return;
            }

            var manifest = _engines.Manifest(spec);
            TtsEngineInfoText = manifest.CanDownload && manifest.ForCurrentPlatform().Count > 0
                ? LocalizeByEdition("Pref.Tts.EngineMissingGoModels", "Pref.Tts.EngineMissingGoModelsImport",
                    spec.DisplayName)
                : Localize("Pref.Tts.EngineNoSource", _engines.Locator(spec)
                    .GetInstallDirectory(spec.VariantPreference.FirstOrDefault() ?? "cpu"));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception)
        {
            // 引擎探测失败不影响首选项其余部分；界面保留上一次的信息。
        }
    }

    [RelayCommand]

    private async Task BrowseFfmpegAsync(CancellationToken cancellationToken)
    {
        var path = await _dialogs.PickExecutableAsync(Localize("Pref.Video.Ffmpeg"), cancellationToken);
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        FfmpegPathText = path;
        await DetectFfmpegAsync(cancellationToken);
    }

    /// <summary>导入 ffmpeg：复制进应用托管目录 → 写回设置 → 立即重新检测。</summary>
    [RelayCommand]
    private async Task ImportFfmpegAsync(CancellationToken cancellationToken)
    {
        var path = await _dialogs.PickExecutableAsync(Localize("Pref.Video.ImportTitle"), cancellationToken)
            .ConfigureAwait(true);
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        FfmpegImportResult result;
        try
        {
            result = await _ffmpegImporter.ImportAsync(path, cancellationToken).ConfigureAwait(true);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!result.Success)
        {
            var key = result.Error switch
            {
                FfmpegImportErrorCode.NotFound => "Pref.Video.ImportErrorNotFound",
                FfmpegImportErrorCode.InvalidFile => "Pref.Video.ImportErrorInvalid",
                _ => "Pref.Video.ImportErrorIo"
            };
            ShowToast(Localize("Toast.FfmpegImportFailed", Localize(key)), ToastLevel.Error,
                result.Detail);
            return;
        }

        FfmpegPathText = result.FfmpegPath ?? string.Empty;
        FfprobePathText = result.FfprobePath ?? string.Empty;
        await DetectFfmpegAsync(cancellationToken).ConfigureAwait(true);

        if (_ffmpegStatus == FfmpegStatus.Found)
        {
            ShowToast(Localize("Toast.FfmpegImported", _ffmpegImporter.TargetDirectory));
        }
        else
        {
            ShowToast(Localize("Toast.FfmpegImportNotDetected"), ToastLevel.Warn);
        }
    }

    [RelayCommand]
    private async Task BrowseFfprobeAsync(CancellationToken cancellationToken)
    {
        var path = await _dialogs.PickExecutableAsync(Localize("Pref.Video.Ffprobe"), cancellationToken);
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        FfprobePathText = path;
        await DetectFfmpegAsync(cancellationToken);
    }

    [RelayCommand]
    private async Task DetectFfmpegAsync(CancellationToken cancellationToken)
    {
        PersistFfmpegPaths();
        _ffmpegStatus = FfmpegStatus.Detecting;
        NotifyFfmpegStatus();

        try
        {
            _ffmpegLocator.Reset();
            var toolchain = await _ffmpegLocator.ResolveAsync(cancellationToken);
            _ffmpegVersion = toolchain?.Version;
            _ffmpegStatus = toolchain is null ? FfmpegStatus.NotFound : FfmpegStatus.Found;
        }
        catch (OperationCanceledException)
        {
            _ffmpegStatus = FfmpegStatus.NotChecked;
        }
        finally
        {
            NotifyFfmpegStatus();
        }
    }

    [RelayCommand]
    private async Task ResetFfmpegAsync(CancellationToken cancellationToken)
    {
        FfmpegPathText = string.Empty;
        FfprobePathText = string.Empty;
        await DetectFfmpegAsync(cancellationToken);
    }

    private void PersistFfmpegPaths()
    {
        var ffmpeg = NormalizePath(FfmpegPathText);
        var ffprobe = NormalizePath(FfprobePathText);

        _ffmpegOptions.FfmpegPath = ffmpeg;
        _ffmpegOptions.FfprobePath = ffprobe;

        if (_settings.Current.FfmpegPath == ffmpeg && _settings.Current.FfprobePath == ffprobe)
        {
            return;
        }

        _settings.Current.FfmpegPath = ffmpeg;
        _settings.Current.FfprobePath = ffprobe;
        _settings.Save();
        NotifySettingsSaved();
    }

    private static string? NormalizePath(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : path.Trim();

    // ===== 字幕样式默认值 =====

    private bool _subtitleStyleLoading;

    /// <summary>重建字幕样式下拉项：字体取系统已装字体，配色取预设方案，位置对应 ASS 的 Alignment。</summary>
    private void BuildSubtitleStyleOptions()
    {
        // 重建期间 Clear 会把选中项置空，若不屏蔽，会以「默认方案」临时改写已保存的样式。
        var previousLoading = _subtitleStyleLoading;
        _subtitleStyleLoading = true;
        try
        {
            BuildSubtitleFontOptions();

            SubtitleSchemeOptions.Clear();
            foreach (var scheme in SubtitleColorSchemes.All)
            {
                SubtitleSchemeOptions.Add(new SubtitleSchemeOptionViewModel(scheme,
                    Localize(SchemeNameKey(scheme.Id))));
            }

            SubtitleAlignmentOptions.Clear();
            SubtitleAlignmentOptions.Add(new ParamOptionViewModel(nameof(SubtitleAlignment.Bottom),
                Localize("Opt.Align.Bottom")));
            SubtitleAlignmentOptions.Add(new ParamOptionViewModel(nameof(SubtitleAlignment.Middle),
                Localize("Opt.Align.Middle")));
            SubtitleAlignmentOptions.Add(new ParamOptionViewModel(nameof(SubtitleAlignment.Top),
                Localize("Opt.Align.Top")));
        }
        finally
        {
            _subtitleStyleLoading = previousLoading;
        }
    }

    /// <summary>系统字体名缓存：首次枚举要初始化字体服务，推迟到首帧之后再做。</summary>
    private IReadOnlyList<string>? _systemFontNames;

    /// <summary>系统已装字体作为下拉项：默认字体置顶，其余按名称排序。</summary>
    private void BuildSubtitleFontOptions()
    {
        SubtitleFontOptions.Clear();
        SubtitleFontOptions.Add(new ParamOptionViewModel(SubtitleStyle.DefaultFontName,
            SubtitleStyle.DefaultFontName));

        if (_systemFontNames is not null)
        {
            AppendSystemFontOptions(_systemFontNames);
            return;
        }

        // 首次访问 SystemFonts 会初始化字体服务（约 70ms），放到首帧之后补齐，不阻塞启动。
        Dispatcher.UIThread.Post(LoadSystemFontOptions, DispatcherPriority.Background);
    }

    private void LoadSystemFontOptions()
    {
        if (_systemFontNames is not null)
        {
            return;
        }

        var names = new SortedSet<string>(StringComparer.CurrentCultureIgnoreCase);
        try
        {
            foreach (var family in FontManager.Current.SystemFonts)
            {
                var name = family.Name;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    names.Add(name.Trim());
                }
            }
        }
        catch (Exception)
        {
            // 字体枚举在无字体服务环境下可能失败，此时只保留默认字体。
        }

        var defaultName = SubtitleStyle.DefaultFontName;
        _systemFontNames = names
            .Where(name => !string.Equals(name, defaultName, StringComparison.OrdinalIgnoreCase))
            .ToList();
        AppendSystemFontOptions(_systemFontNames);
    }

    private void AppendSystemFontOptions(IEnumerable<string> names)
    {
        var existing = new HashSet<string>(
            SubtitleFontOptions.Select(option => option.Value), StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (existing.Add(name))
            {
                SubtitleFontOptions.Add(new ParamOptionViewModel(name, name));
            }
        }
    }

    /// <summary>把字体名映射为下拉项；系统里没有该字体时临时补一项，避免丢配置。</summary>
    private ParamOptionViewModel? FindFontOption(string? fontName)
    {
        var name = string.IsNullOrWhiteSpace(fontName) ? SubtitleStyle.DefaultFontName : fontName.Trim();
        var existing = SubtitleFontOptions.FirstOrDefault(option =>
            string.Equals(option.Value, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            return existing;
        }

        var fallback = new ParamOptionViewModel(name, name);
        SubtitleFontOptions.Add(fallback);
        return fallback;
    }

    /// <summary>把样式对象回填到首选项界面（启动加载与恢复默认共用）。</summary>
    private void ApplySubtitleStyle(SubtitleStyle style)
    {
        var normalized = style.Normalized();
        _subtitleStyleLoading = true;
        try
        {
            SelectedSubtitleFont = FindFontOption(normalized.FontName);
            SubtitleFontSize = normalized.FontSize;
            SubtitleBold = normalized.Bold;
            SubtitleOutlineWidth = normalized.OutlineWidth;
            SubtitleMarginVertical = normalized.MarginVertical;
            SelectedSubtitleScheme = FindSchemeOption(normalized);
            SelectedSubtitleAlignment = SubtitleAlignmentOptions
                .FirstOrDefault(option => option.Value == normalized.Alignment.ToString());
        }
        finally
        {
            _subtitleStyleLoading = false;
        }

        PersistSubtitleStyle();
    }

    /// <summary>
    /// 把样式映射回方案：先按颜色 + 阴影精确匹配；旧配置没有阴影字段时退化为只比颜色；都不中回默认。
    /// </summary>
    private SubtitleSchemeOptionViewModel? FindSchemeOption(SubtitleStyle style) =>
        SubtitleSchemeOptions.FirstOrDefault(option => option.Scheme.Matches(style))
        ?? SubtitleSchemeOptions.FirstOrDefault(option => option.Scheme.MatchesColors(style))
        ?? SubtitleSchemeOptions.FirstOrDefault();

    /// <summary>配色方案 id 到本地化键：<c>white-black</c> → <c>Opt.Scheme.WhiteBlack</c>。</summary>
    private static string SchemeNameKey(string id) =>
        "Opt.Scheme." + string.Concat(id.Split('-').Select(part =>
            char.ToUpperInvariant(part[0]) + part[1..]));

    /// <summary>由界面当前值构建样式对象（已做区间收敛与颜色校验）。</summary>
    private SubtitleStyle BuildSubtitleStyle()
    {
        var style = new SubtitleStyle
        {
            FontName = SelectedSubtitleFont?.Value,
            FontSize = (int)Math.Round(SubtitleFontSize),
            Bold = SubtitleBold,
            OutlineWidth = SubtitleOutlineWidth,
            MarginVertical = (int)Math.Round(SubtitleMarginVertical),
            Alignment = Enum.TryParse<SubtitleAlignment>(SelectedSubtitleAlignment?.Value, out var alignment)
                ? alignment
                : SubtitleAlignment.Bottom
        };

        var scheme = SelectedSubtitleScheme?.Scheme ?? SubtitleColorSchemes.Default;
        return scheme.ApplyTo(style).Normalized();
    }

    private void PersistSubtitleStyle()
    {
        NotifySubtitlePreview();

        if (_subtitleStyleLoading)
        {
            return;
        }

        var style = BuildSubtitleStyle();
        if (style != _settings.Current.SubtitleStyle)
        {
            _settings.Current.SubtitleStyle = style;
            _settings.Save();
            NotifySettingsSaved();
        }

        // 输入框可能给了越界值：回写收敛后的值，保证界面与已保存值一致。
        _subtitleStyleLoading = true;
        try
        {
            if ((int)Math.Round(SubtitleFontSize) != style.FontSize)
            {
                SubtitleFontSize = style.FontSize;
            }

            if (Math.Abs(SubtitleOutlineWidth - style.OutlineWidth) > 0.001)
            {
                SubtitleOutlineWidth = style.OutlineWidth;
            }

            if ((int)Math.Round(SubtitleMarginVertical) != style.MarginVertical)
            {
                SubtitleMarginVertical = style.MarginVertical;
            }
        }
        finally
        {
            _subtitleStyleLoading = false;
        }
    }

    // ===== 全局水印（音视频合并任务默认套用）=====

    private WatermarkSettings WatermarkConfig => _settings.Current.Watermark ??= WatermarkSettings.Default;

    public IReadOnlyList<string> CornerOptions => new[]
    {
        Localize("Corner.TopLeft"), Localize("Corner.TopCenter"), Localize("Corner.TopRight"),
        Localize("Corner.MiddleLeft"), Localize("Corner.Center"), Localize("Corner.MiddleRight"),
        Localize("Corner.BottomLeft"), Localize("Corner.BottomCenter"), Localize("Corner.BottomRight")
    };

    public bool WatermarkEnabled
    {
        get => WatermarkConfig.Enabled;
        set => SetWatermark(value == WatermarkEnabled,
            config => config with { Enabled = value }, nameof(WatermarkEnabled));
    }

    public string WatermarkLogoText
    {
        get => WatermarkConfig.LogoPath ?? string.Empty;
        set => SetWatermark(string.Equals(value ?? string.Empty, WatermarkLogoText, StringComparison.Ordinal),
            config => config with { LogoPath = string.IsNullOrWhiteSpace(value) ? null : value },
            nameof(WatermarkLogoText));
    }

    public string WatermarkText
    {
        get => WatermarkConfig.Text ?? string.Empty;
        set => SetWatermark(string.Equals(value ?? string.Empty, WatermarkText, StringComparison.Ordinal),
            config => config with { Text = string.IsNullOrWhiteSpace(value) ? null : value },
            nameof(WatermarkText));
    }

    public string WatermarkTextColor
    {
        get => WatermarkConfig.TextColor;
        set => SetWatermark(string.Equals(value, WatermarkTextColor, StringComparison.OrdinalIgnoreCase),
            config => config with { TextColor = value }, nameof(WatermarkTextColor));
    }

    public int WatermarkLogoCornerIndex
    {
        get => (int)WatermarkConfig.LogoCorner;
        set => SetWatermark(value == WatermarkLogoCornerIndex,
            config => config with { LogoCorner = (OverlayCorner)Math.Clamp(value, 0, 8) },
            nameof(WatermarkLogoCornerIndex));
    }

    public int WatermarkTextCornerIndex
    {
        get => (int)WatermarkConfig.TextCorner;
        set => SetWatermark(value == WatermarkTextCornerIndex,
            config => config with { TextCorner = (OverlayCorner)Math.Clamp(value, 0, 8) },
            nameof(WatermarkTextCornerIndex));
    }

    /// <summary>图片水印单独开关：关掉只输出文字水印，反之亦然。</summary>
    public bool WatermarkLogoEnabled
    {
        get => WatermarkConfig.LogoEnabled;
        set => SetWatermark(value == WatermarkLogoEnabled,
            config => config with { LogoEnabled = value }, nameof(WatermarkLogoEnabled));
    }

    public bool WatermarkTextEnabled
    {
        get => WatermarkConfig.TextEnabled;
        set => SetWatermark(value == WatermarkTextEnabled,
            config => config with { TextEnabled = value }, nameof(WatermarkTextEnabled));
    }

    public double WatermarkLogoScale
    {
        get => WatermarkConfig.LogoScalePercent;
        set => SetWatermark(Math.Abs(value - WatermarkLogoScale) < 0.01,
            config => config with { LogoScalePercent = (int)Math.Round(value) }, nameof(WatermarkLogoScale));
    }

    public double WatermarkLogoOpacity
    {
        get => WatermarkConfig.LogoOpacityPercent;
        set => SetWatermark(Math.Abs(value - WatermarkLogoOpacity) < 0.01,
            config => config with { LogoOpacityPercent = (int)Math.Round(value) }, nameof(WatermarkLogoOpacity));
    }

    /// <summary>Logo 的水平边距（按画面宽度的百分比，ffmpeg 侧换算成像素）。</summary>
    public double WatermarkLogoMarginHorizontal
    {
        get => WatermarkConfig.LogoMarginHorizontalPercent;
        set => SetWatermark(Math.Abs(value - WatermarkLogoMarginHorizontal) < 0.01,
            config => config with { LogoMarginHorizontalPercent = (int)Math.Round(value) },
            nameof(WatermarkLogoMarginHorizontal));
    }

    /// <summary>Logo 的垂直边距（按画面高度的百分比）。</summary>
    public double WatermarkLogoMarginVertical
    {
        get => WatermarkConfig.LogoMarginVerticalPercent;
        set => SetWatermark(Math.Abs(value - WatermarkLogoMarginVertical) < 0.01,
            config => config with { LogoMarginVerticalPercent = (int)Math.Round(value) },
            nameof(WatermarkLogoMarginVertical));
    }

    public double WatermarkTextSize
    {
        get => WatermarkConfig.TextSize;
        set => SetWatermark(Math.Abs(value - WatermarkTextSize) < 0.01,
            config => config with { TextSize = (int)Math.Round(value) }, nameof(WatermarkTextSize));
    }

    public double WatermarkTextOpacity
    {
        get => WatermarkConfig.TextOpacityPercent;
        set => SetWatermark(Math.Abs(value - WatermarkTextOpacity) < 0.01,
            config => config with { TextOpacityPercent = (int)Math.Round(value) }, nameof(WatermarkTextOpacity));
    }

    /// <summary>文字的水平边距（按画面宽度的百分比）。</summary>
    public double WatermarkTextMarginHorizontal
    {
        get => WatermarkConfig.TextMarginHorizontalPercent;
        set => SetWatermark(Math.Abs(value - WatermarkTextMarginHorizontal) < 0.01,
            config => config with { TextMarginHorizontalPercent = (int)Math.Round(value) },
            nameof(WatermarkTextMarginHorizontal));
    }

    /// <summary>文字的垂直边距（按画面高度的百分比）。</summary>
    public double WatermarkTextMarginVertical
    {
        get => WatermarkConfig.TextMarginVerticalPercent;
        set => SetWatermark(Math.Abs(value - WatermarkTextMarginVertical) < 0.01,
            config => config with { TextMarginVerticalPercent = (int)Math.Round(value) },
            nameof(WatermarkTextMarginVertical));
    }

    public bool WatermarkTextBoxed
    {
        get => WatermarkConfig.TextBoxed;
        set => SetWatermark(value == WatermarkTextBoxed,
            config => config with { TextBoxed = value }, nameof(WatermarkTextBoxed));
    }

    /// <summary>底框的不透明度（黑色底），文字本身的不透明度仍由 <see cref="WatermarkTextOpacity"/> 控制。</summary>
    public double WatermarkTextBoxOpacity
    {
        get => WatermarkConfig.TextBoxOpacityPercent;
        set => SetWatermark(Math.Abs(value - WatermarkTextBoxOpacity) < 0.01,
            config => config with { TextBoxOpacityPercent = (int)Math.Round(value) },
            nameof(WatermarkTextBoxOpacity));
    }

    /// <summary>底框在文字四周留出的像素宽度。</summary>
    public double WatermarkTextBoxPadding
    {
        get => WatermarkConfig.TextBoxPadding;
        set => SetWatermark(Math.Abs(value - WatermarkTextBoxPadding) < 0.01,
            config => config with { TextBoxPadding = (int)Math.Round(value) },
            nameof(WatermarkTextBoxPadding));
    }

    [RelayCommand]
    private async Task BrowseWatermarkLogoAsync()
    {
        var path = await _dialogs.PickImageAsync(Localize("Pref.Watermark.PickLogo")).ConfigureAwait(true);
        if (!string.IsNullOrEmpty(path))
        {
            WatermarkLogoText = path;
        }
    }

    /// <summary>水印设置写入即存盘：<paramref name="unchanged"/> 为真时不重复保存。</summary>
    private void SetWatermark(bool unchanged, Func<WatermarkSettings, WatermarkSettings> change, string propertyName)
    {
        if (unchanged)
        {
            return;
        }

        _settings.Current.Watermark = change(WatermarkConfig).Normalized();
        _settings.Save();
        NotifySettingsSaved();
        OnPropertyChanged(propertyName);

        // U35：首选项是浮层，合并页在它下面一直活着——不推一把，页面上那份水印快照就永远是旧的，
        // 用户勾着「启用」却拿到没有水印的合并产物。
        MergePage?.ReloadWatermark();
    }

    // ===== 字幕样式预览（按 1920×1080 画布等比缩放到预览条）=====

    /// <summary>样式数值按 1920×1080 画布书写，预览换算的分母就是这个画布宽度。</summary>
    private const double PreviewCanvasWidth = 1920;

    private double _subtitlePreviewWidth = 760;

    /// <summary>
    /// 预览条的实际宽度（逻辑像素），由视图在 SizeChanged 时上报。
    /// 换算比 = 预览宽度 / 1920：以前写死 0.4，只在预览条恰好 768 宽时成立，窗口一变就失真，
    /// 而且字号上限把 110 以上的取值全夹成同一个数，用户改了看不出区别。
    /// </summary>
    public double SubtitlePreviewWidth
    {
        get => _subtitlePreviewWidth;
        set
        {
            var width = Math.Clamp(value, 240, 4000);
            if (Math.Abs(width - _subtitlePreviewWidth) < 0.5)
            {
                return;
            }

            _subtitlePreviewWidth = width;
            OnPropertyChanged(nameof(SubtitlePreviewWidth));
            NotifySubtitlePreview();
        }
    }

    private double PreviewScale => Math.Clamp(_subtitlePreviewWidth / PreviewCanvasWidth, 0.08, 1);

    /// <summary>预览字号：下限 6px 只为「肉眼能找到」，不再用 44 把大字号抹平。</summary>
    public double SubtitlePreviewFontSize => Math.Clamp(SubtitleFontSize * PreviewScale, 6, 400);

    public FontFamily SubtitlePreviewFontFamily =>
        new(SelectedSubtitleFont?.Value ?? SubtitleStyle.DefaultFontName);

    public IBrush SubtitlePreviewForeground =>
        ToBrush(SelectedSubtitleScheme?.Scheme.PrimaryColor, SubtitleStyle.DefaultPrimaryColor);

    public IBrush SubtitlePreviewOutlineBrush =>
        ToBrush(SelectedSubtitleScheme?.Scheme.OutlineColor, SubtitleStyle.DefaultOutlineColor);

    /// <summary>阴影副本的填充色（按 ASS 的 AA 通道换算成 Avalonia 的 alpha）。</summary>
    public IBrush SubtitlePreviewShadowBrush => ToBrush(
        SelectedSubtitleScheme?.Scheme.BackColor,
        SubtitleStyle.DefaultBackColor,
        SelectedSubtitleScheme?.Scheme.BackAlpha ?? SubtitleStyle.DefaultBackAlpha);

    public bool SubtitlePreviewHasShadow => (SelectedSubtitleScheme?.Scheme.Shadow ?? 0) > 0;

    public TranslateTransform SubtitlePreviewShadowShift => new(PreviewShadowOffset, PreviewShadowOffset);

    public FontWeight SubtitlePreviewFontWeight => SubtitleBold ? FontWeight.SemiBold : FontWeight.Normal;

    public VerticalAlignment SubtitlePreviewAlignment => SelectedSubtitleAlignment?.Value switch
    {
        nameof(SubtitleAlignment.Top) => VerticalAlignment.Top,
        nameof(SubtitleAlignment.Middle) => VerticalAlignment.Center,
        _ => VerticalAlignment.Bottom
    };

    public Thickness SubtitlePreviewPadding => SelectedSubtitleAlignment?.Value switch
    {
        nameof(SubtitleAlignment.Top) => new Thickness(0, Math.Clamp(SubtitleMarginVertical * PreviewScale, 0, 40), 0, 0),
        nameof(SubtitleAlignment.Middle) => default,
        _ => new Thickness(0, 0, 0, Math.Clamp(SubtitleMarginVertical * PreviewScale, 0, 40))
    };

    public string SubtitlePreviewOutlineText => Localize("Pref.SubtitleStyle.PreviewOutline",
        SelectedSubtitleScheme?.Scheme.OutlineColor ?? "-", SubtitleOutlineWidth);

    /// <summary>描边宽度为 0 时不显示描边副本。</summary>
    public bool SubtitlePreviewHasOutline => SubtitleOutlineWidth > 0;

    /// <summary>
    /// 预览字号远小于 ASS 画布字号，等比换算后描边常不足 1px，
    /// 这里保底 1px 并保留一位小数，保证肉眼可见。
    /// </summary>
    private double PreviewOutlineOffset => SubtitleOutlineWidth <= 0
        ? 0
        : Math.Max(1, Math.Round(SubtitleOutlineWidth * PreviewScale, 1));

    private double PreviewShadowOffset
    {
        get
        {
            var shadow = SelectedSubtitleScheme?.Scheme.Shadow ?? 0;
            return shadow <= 0 ? 0 : Math.Max(1, Math.Round(shadow * PreviewScale, 1));
        }
    }

    // TextBlock 不支持文字描边，用 8 个方向的描边色副本叠出均匀描边（ASS Outline 的等效做法）。
    public TranslateTransform SubtitlePreviewShiftNW => new(-PreviewOutlineOffset, -PreviewOutlineOffset);

    public TranslateTransform SubtitlePreviewShiftN => new(0, -PreviewOutlineOffset);

    public TranslateTransform SubtitlePreviewShiftNE => new(PreviewOutlineOffset, -PreviewOutlineOffset);

    public TranslateTransform SubtitlePreviewShiftW => new(-PreviewOutlineOffset, 0);

    public TranslateTransform SubtitlePreviewShiftE => new(PreviewOutlineOffset, 0);

    public TranslateTransform SubtitlePreviewShiftSW => new(-PreviewOutlineOffset, PreviewOutlineOffset);

    public TranslateTransform SubtitlePreviewShiftS => new(0, PreviewOutlineOffset);

    public TranslateTransform SubtitlePreviewShiftSE => new(PreviewOutlineOffset, PreviewOutlineOffset);

    private void NotifySubtitlePreview()
    {
        OnPropertyChanged(nameof(SubtitlePreviewFontFamily));
        OnPropertyChanged(nameof(SubtitlePreviewFontSize));
        OnPropertyChanged(nameof(SubtitlePreviewForeground));
        OnPropertyChanged(nameof(SubtitlePreviewOutlineBrush));
        OnPropertyChanged(nameof(SubtitlePreviewHasOutline));
        OnPropertyChanged(nameof(SubtitlePreviewShadowBrush));
        OnPropertyChanged(nameof(SubtitlePreviewShadowShift));
        OnPropertyChanged(nameof(SubtitlePreviewHasShadow));
        OnPropertyChanged(nameof(SubtitlePreviewShiftNW));
        OnPropertyChanged(nameof(SubtitlePreviewShiftN));
        OnPropertyChanged(nameof(SubtitlePreviewShiftNE));
        OnPropertyChanged(nameof(SubtitlePreviewShiftW));
        OnPropertyChanged(nameof(SubtitlePreviewShiftE));
        OnPropertyChanged(nameof(SubtitlePreviewShiftSW));
        OnPropertyChanged(nameof(SubtitlePreviewShiftS));
        OnPropertyChanged(nameof(SubtitlePreviewShiftSE));
        OnPropertyChanged(nameof(SubtitlePreviewFontWeight));
        OnPropertyChanged(nameof(SubtitlePreviewAlignment));
        OnPropertyChanged(nameof(SubtitlePreviewPadding));
        OnPropertyChanged(nameof(SubtitlePreviewOutlineText));
    }

    /// <summary><paramref name="assAlpha"/> 为 ASS 的 AA 通道（0 不透明、255 全透明），缺省视为不透明。</summary>
    private static IBrush ToBrush(string? hex, string fallback, int assAlpha = 0)
    {
        var normalized = SubtitleStyle.NormalizeColor(hex, fallback);
        var color = Color.TryParse(normalized, out var parsed) ? parsed : Colors.White;
        var alpha = (255 - Math.Clamp(assAlpha, 0, 255)) / 255d;
        return new SolidColorBrush(color, alpha);
    }

    /// <summary>把单个样式项恢复为内置默认值（供预览条旁的 ↺ 按钮使用）。</summary>
    [RelayCommand]
    private void ResetSubtitleStyleField(string? field)
    {
        var defaults = new SubtitleStyle();
        switch (field)
        {
            case "font":
                SelectedSubtitleFont = FindFontOption(defaults.FontName);
                break;
            case "fontSize":
                SubtitleFontSize = defaults.FontSize;
                break;
            case "scheme":
                SelectedSubtitleScheme = FindSchemeOption(defaults);
                break;
            case "outlineWidth":
                SubtitleOutlineWidth = defaults.OutlineWidth;
                break;
            case "margin":
                SubtitleMarginVertical = defaults.MarginVertical;
                break;
            case "alignment":
                SelectedSubtitleAlignment = SubtitleAlignmentOptions
                    .FirstOrDefault(option => option.Value == defaults.Alignment.ToString());
                break;
            case "bold":
                SubtitleBold = defaults.Bold;
                break;
        }
    }

    // ===== 首选项：保存提示 =====

    [ObservableProperty]
    private string _settingsSavedText = string.Empty;

    private void NotifySettingsSaved() =>
        SettingsSavedText = Localize("Pref.AutoSaved", DateTime.Now.ToString("HH:mm"));

    partial void OnSelectedSubtitleFontChanged(ParamOptionViewModel? value) => PersistSubtitleStyle();

    partial void OnSubtitleFontSizeChanged(double value) => PersistSubtitleStyle();

    partial void OnSubtitleBoldChanged(bool value) => PersistSubtitleStyle();

    partial void OnSubtitleOutlineWidthChanged(double value) => PersistSubtitleStyle();

    partial void OnSubtitleMarginVerticalChanged(double value) => PersistSubtitleStyle();

    partial void OnSelectedSubtitleSchemeChanged(SubtitleSchemeOptionViewModel? value) => PersistSubtitleStyle();

    partial void OnSelectedSubtitleAlignmentChanged(ParamOptionViewModel? value) => PersistSubtitleStyle();

    partial void OnIsModelsPageChanged(bool value)
    {
        OnPropertyChanged(nameof(IsFilePage));
        OnPropertyChanged(nameof(InspectorWidth));
        OnPropertyChanged(nameof(InspectorMinWidth));
        OnPropertyChanged(nameof(InspectorMaxWidth));
        OnPropertyChanged(nameof(ShowInspectorSplitter));
        OnPropertyChanged(nameof(IsAllFilter));
        OnPropertyChanged(nameof(IsVideoFilter));
        OnPropertyChanged(nameof(IsAudioFilter));
        OnPropertyChanged(nameof(IsSubtitleFilter));
        OnPropertyChanged(nameof(IsModelsLocalActive));
        OnPropertyChanged(nameof(ProjectTitle));
        OnPropertyChanged(nameof(ProjectSummary));

        if (value)
        {
            return;
        }

        SyncPunctuationModel();
        SyncTtsModelOptions();
        SyncAsrModelSelection();
        SyncTranslateModelSelection();
        SyncTtsModelSelection();
        SyncTtsSpeakerSelection();
        BuildInspector();
    }

    private bool SyncPunctuationModel()
    {
        var model = ModelCatalog.All.FirstOrDefault(candidate =>
            candidate.Kind == ModelKind.Punctuation && _modelInstaller.IsInstalled(candidate));

        var path = model is not null ? _modelInstaller.GetModelPath(model) : null;

        if (!PunctuationRestorer.HasModelFile(path))
        {
            path = null;
        }

        if (string.Equals(path, _punctuationOptions.ModelPath, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        _punctuationOptions.ModelPath = path;
        _punctuationRestorer.Reset();
        OnPropertyChanged(nameof(IsPunctuationAvailable));
        return true;
    }

    partial void OnProxyEnabledChanged(bool value) => ApplyProxySettings();

    partial void OnProxyUrlTextChanged(string value) => ApplyProxySettings(persist: false);

    private void ApplyProxySettings(bool persist = true)
    {
        var url = NormalizePath(ProxyUrlText);

        _network.ProxyEnabled = ProxyEnabled;
        _network.ProxyUrl = url;

        if (!persist)
        {
            return;
        }

        if (_settings.Current.ProxyEnabled == ProxyEnabled && _settings.Current.ProxyUrl == url)
        {
            return;
        }

        _settings.Current.ProxyEnabled = ProxyEnabled;
        _settings.Current.ProxyUrl = url;
        _settings.Save();
        NotifySettingsSaved();
    }

    partial void OnDebugModeChanged(bool value)
    {
        if (_settings.Current.DebugMode == value)
        {
            return;
        }

        _settings.Current.DebugMode = value;
        _settings.Save();
        NotifySettingsSaved();
    }

    private void NotifyFfmpegStatus()
    {
        OnPropertyChanged(nameof(FfmpegStatusText));
        OnPropertyChanged(nameof(FfmpegVersionTip));
        OnPropertyChanged(nameof(IsFfmpegStatusOk));
        OnPropertyChanged(nameof(IsFfmpegStatusWarn));
        OnPropertyChanged(nameof(IsFfmpegStatusIdle));
        OnPropertyChanged(nameof(IsFfmpegDetecting));
        OnPropertyChanged(nameof(FfmpegBadgeText));
        OnPropertyChanged(nameof(FfmpegBadgeDotBrush));
        OnPropertyChanged(nameof(FfmpegBadgeTip));

        // 对齐策略字段的「会降级」提示依赖 ffmpeg 检测结果，状态一变就要重算。
        foreach (var field in Sections.SelectMany(section => section.Fields).OfType<SelectFieldViewModel>())
        {
            if (field.Key == "alignMode")
            {
                field.RefreshWarning();
            }
        }
    }

    /// <summary>常驻 TTS 服务的当前状态快照。</summary>
    public TtsServiceStatus TtsService => _ttsHost.Status;

    public bool IsTtsServiceRunning => _ttsHost.Status.IsRunning;

    public bool IsTtsServiceStarting => _ttsServiceBusy;

    /// <summary>运行中的服务是否已经是当前配置（模型 + 参考音色 + 推理设备）；不一致时需要重启。</summary>
    private bool IsTtsServiceCurrent
    {
        get
        {
            var status = _ttsHost.Status;
            if (!status.IsRunning)
            {
                return false;
            }

            var model = ResolveTtsModel();
            if (model is null)
            {
                return false;
            }

            // audio.cpp 的默认音色任务不需要参考音频；crispasr 的克隆模型仍然必填。
            var optionalVoice = TtsModelLocator.UsesOptionalReferenceVoice(model.Engine);
            var voice = ResolveTtsVoice();
            if (voice is null && !optionalVoice)
            {
                return false;
            }

            // 内置音色（CustomVoice）不用参考文本，残留的旧文本不应让服务被误判为过期。
            var needsReferenceText = TtsModelLocator.RequiresReferenceText(model.Backend);
            var configuredReferenceText = ResolveTtsReferenceText();

            // 克隆后端（--voice 是 WAV）缺参考文本时服务必然返回空音频；
            // 这种「旧构建拉起、配置却缺项」的服务不能算当前配置，否则会一路跑到合成才报 500。
            if (needsReferenceText && configuredReferenceText is null)
            {
                return false;
            }

            var languageMatches = string.Equals(status.Language, ConfiguredTtsLanguage,
                StringComparison.OrdinalIgnoreCase);

            return status.UseGpu == TtsDevice.UseGpu
                   && string.Equals(status.Engine ?? EngineSpecs.CrispAsrId, model.Engine,
                       StringComparison.OrdinalIgnoreCase)
                   && string.Equals(status.ModelPath, model.ModelPath, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(status.VoicePath, voice, StringComparison.OrdinalIgnoreCase)
                   && languageMatches
                   && (!needsReferenceText
                       || string.Equals(status.ReferenceText ?? string.Empty, configuredReferenceText ?? string.Empty,
                           StringComparison.Ordinal));
        }
    }

    /// <summary>下发给引擎的显式语言（空串表示不指定，交给引擎默认）。</summary>
    private string? ConfiguredTtsLanguage
        => TtsModelLocator.SupportsLanguageOption(ResolveTtsModel()?.Engine)
           && !string.IsNullOrWhiteSpace(_settings.Current.TtsLanguage)
            ? _settings.Current.TtsLanguage.Trim()
            : null;

    /// <summary>状态栏单键启停：忙时禁用，其余情况总能点（运行中 = 停止 / 重启）。</summary>
    public bool CanToggleTtsService => !_ttsServiceBusy;

    /// <summary>状态栏图标对应的动作：决定显示哪个图标、提示文案写什么。</summary>
    private enum TtsServiceToggleAction
    {
        Start,
        Restart,
        Stop
    }

    /// <summary>
    /// 按当前服务状态推断点击后会发生什么：运行中且配置一致 → 停止；
    /// 运行中但配置已变更、或进程崩过 → 重新启动；其余 → 启动。
    /// </summary>
    private TtsServiceToggleAction ResolveTtsToggleAction()
    {
        var status = _ttsHost.Status;
        if (status.IsRunning)
        {
            return IsTtsServiceCurrent ? TtsServiceToggleAction.Stop : TtsServiceToggleAction.Restart;
        }

        return status.Crashed ? TtsServiceToggleAction.Restart : TtsServiceToggleAction.Start;
    }

    /// <summary>启动图标（未运行时）。</summary>
    public bool ShowsTtsStartIcon => ResolveTtsToggleAction() == TtsServiceToggleAction.Start;

    /// <summary>重新启动图标（进程崩过、或配置变更后需要按新配置重启）。</summary>
    public bool ShowsTtsRestartIcon => ResolveTtsToggleAction() == TtsServiceToggleAction.Restart;

    /// <summary>停止图标（运行中且已是当前配置）。</summary>
    public bool ShowsTtsStopIcon => ResolveTtsToggleAction() == TtsServiceToggleAction.Stop;

    /// <summary>
    /// 状态栏图标的提示文案。图标 + 提示承担原本首选项里两个按钮的职责，
    /// 所以文案要能独立说清点击后的结果；启动中只说明「正在启动」，避免误导成还能再点。
    /// </summary>
    public string TtsServiceToggleTip => _ttsServiceBusy
        // 忙的时候运行态还没翻转：还跑着说明在停止，已经不跑说明在启动。
        ? Localize(_ttsHost.Status.IsRunning ? "Tts.Action.Stopping" : "Tts.Status.Busy")
        : ResolveTtsToggleAction() switch
        {
            TtsServiceToggleAction.Stop => Localize("Tts.Action.Stop"),
            TtsServiceToggleAction.Restart => Localize("Tts.Action.Restart"),
            _ => Localize("Tts.Action.Start")
        };

    public IBrush TtsServiceDotBrush => _ttsHost.Status.IsRunning
        ? GreenDotBrush
        : _ttsServiceBusy ? AmberDotBrush
        : _ttsHost.Status.Crashed ? CrashedDotBrush : StoppedDotBrush;

    public string TtsServiceStatusText
    {
        get
        {
            if (_ttsServiceBusy)
            {
                return Localize("Tts.Status.Busy");
            }

            var status = _ttsHost.Status;
            if (!status.IsRunning)
            {
                return status.Crashed
                    ? Localize("Tts.Status.Crashed",
                        status.ExitCode?.ToString(CultureInfo.InvariantCulture) ?? "?")
                    : Localize("Tts.Status.Stopped");
            }

            var host = Uri.TryCreate(status.BaseUrl, UriKind.Absolute, out var uri)
                ? uri.Authority
                : status.BaseUrl ?? string.Empty;
            var text = Localize("Tts.Status.Running",
                status.ModelFileName ?? status.ModelDisplayName ?? string.Empty, host);
            return IsTtsServiceCurrent ? text : text + Localize("Tts.Status.Stale");
        }
    }

    /// <summary>手动拉起常驻配音服务（模型常驻内存，之后配音任务不再付出冷启动时间）。</summary>
    private async Task StartTtsServiceAsync(CancellationToken cancellationToken)
    {
        if (_ttsServiceBusy || IsTtsServiceCurrent)
        {
            return;
        }

        _ttsServiceBusy = true;
        NotifyTtsService();

        try
        {
            await EnsureTtsServiceAsync(trace: null, cancellationToken).ConfigureAwait(true);
            var model = ResolveTtsModel();
            ShowToast(Localize("Toast.TtsServiceStarted",
                $"{model?.DisplayName ?? string.Empty} · {_ttsActiveRuntime?.Variant ?? string.Empty}"));
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            ShowToast(ex.Message, ToastLevel.Error);
        }
        finally
        {
            _ttsServiceBusy = false;
            NotifyTtsService();
        }
    }

    /// <summary>
    /// 按当前配置确保配音服务就绪：未启动时拉起，模型 / 音色 / 设备变更时自动热重启。
    /// 手动启停与配音任务共用这一条路径；配置缺失或启动失败时抛出带可操作提示的异常。
    /// </summary>
    private async Task EnsureTtsServiceAsync(DebugTrace? trace, CancellationToken cancellationToken)
    {
        if (IsTtsServiceCurrent)
        {
            return;
        }

        // 引擎取自应用目录 tools/<engine>，按模型的 engine 字段与选择的 CPU / GPU 设备挑构建。
        var model = ResolveTtsModel()
            ?? throw new InvalidOperationException(Localize("Toast.TtsModelMissing"));

        var spec = EngineSpecs.Resolve(model.Engine);
        var candidates = _engines.Locator(spec)
            .ResolveCandidates(null, TtsVariantPreference, managedOnly: true)
            .ToList();
        if (candidates.Count == 0)
        {
            throw new InvalidOperationException(Localize("Toast.TtsExeMissingNamed", spec.DisplayName));
        }

        // audio.cpp 的 tts 任务可以不带参考音频（用模型自带音色）；crispasr 克隆模型必须带。
        var voice = ResolveTtsVoice();
        if (voice is null && !TtsModelLocator.UsesOptionalReferenceVoice(spec.Id))
        {
            throw new InvalidOperationException(Localize("Toast.TtsVoiceMissing"));
        }

        // qwen3-tts 这类音色克隆后端缺参考文本会直接拒绝启动，先给出可操作的提示。
        // mp3 等非 WAV 参考音频会在启动前自动转成 WAV，同样需要参考文本；.gguf 音色包除外。
        var referenceText = ResolveTtsReferenceText();
        if (TtsModelLocator.RequiresReferenceText(model.Backend)
            && voice is not null
            && !voice.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
            && referenceText is null)
        {
            throw new InvalidOperationException(Localize("Toast.TtsReferenceTextMissing"));
        }

        // 引擎只接受 WAV，且 qwen3-tts 要求 24 kHz：格式或采样率不符时需要用 ffmpeg 先转一份缓存副本。
        var toolchain = await _ffmpegLocator.ResolveAsync(cancellationToken).ConfigureAwait(true);

        var errors = new List<string>();
        foreach (var candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();

            try
            {
                var session = await _ttsHost
                    .EnsureAsync(candidate.ExecutablePath, model, voice ?? string.Empty, referenceText,
                        TtsDevice.UseGpu, trace, cancellationToken, toolchain?.FfmpegPath,
                        ConfiguredTtsLanguage)
                    .ConfigureAwait(true);

                // /backends 报的是模型后端名与当前激活项（indextts / whisper / …），
                // 不是计算设备（cpu / cuda / vulkan），只校验「模型后端是否按预期激活」。
                var backends = await _ttsHost.GetBackendsAsync(session, cancellationToken).ConfigureAwait(true);
                if (backends.Active is not null
                    && !string.Equals(backends.Active, model.Backend, StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add($"{candidate.Variant}：服务激活的后端是 {backends.Active}，期望 {model.Backend}");
                    await _ttsHost.StopAsync(trace).ConfigureAwait(true);
                    continue;
                }

                _ttsActiveRuntime = candidate;
                return;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                errors.Add($"{candidate.Variant}：{ex.Message}");
                try
                {
                    await _ttsHost.StopAsync(trace).ConfigureAwait(true);
                }
                catch (Exception)
                {
                    // 清理失败不影响继续尝试下一个变体。
                }
            }
        }

        throw new InvalidOperationException(Localize("Toast.TtsServiceFailed", string.Join(" | ", errors)));
    }

    /// <summary>
    /// 状态栏的单键启停入口：运行中且配置未变就停；运行中但配置已变更（模型 / 音色 / 设备）
    /// 或进程崩过，则一次点击完成重启；否则直接拉起。
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanToggleTtsService))]
    private async Task ToggleTtsServiceAsync(CancellationToken cancellationToken)
    {
        if (_ttsServiceBusy)
        {
            return;
        }

        if (_ttsHost.Status.IsRunning)
        {
            if (IsTtsServiceCurrent)
            {
                await StopTtsServiceAsync(cancellationToken).ConfigureAwait(true);
                return;
            }

            // 配置变了：先停掉旧服务，再按新配置拉起，省掉「点两下」。
            await StopTtsServiceAsync(cancellationToken).ConfigureAwait(true);
        }

        await StartTtsServiceAsync(cancellationToken).ConfigureAwait(true);
    }

    private async Task StopTtsServiceAsync(CancellationToken cancellationToken)
    {
        if (_ttsServiceBusy || !_ttsHost.Status.IsRunning)
        {
            return;
        }

        _ttsServiceBusy = true;
        NotifyTtsService();

        try
        {
            await _ttsHost.StopAsync(trace: null).ConfigureAwait(true);
            ShowToast(Localize("Toast.TtsServiceStopped"));
        }
        catch (Exception ex)
        {
            ShowToast(Localize("Toast.TtsServiceFailed", ex.Message), ToastLevel.Error);
        }
        finally
        {
            _ttsServiceBusy = false;
            NotifyTtsService();
        }
    }

    private void OnTtsServiceStatusChanged(object? sender, EventArgs e)
    {
        if (!_ttsHost.Status.IsRunning)
        {
            _ttsActiveRuntime = null;
        }

        if (_disposed)
        {
            return;
        }

        _dispatcher.Post(NotifyTtsService);
    }

    /// <summary>重新读取已安装的配音模型（模型清单 kind=tts），刷新首选项里的下拉项。</summary>
    private void SyncTtsModelOptions()
    {
        var models = TtsModelLocator.ScanInstalled(_modelInstaller);
        var previous = _settings.Current.TtsModelId;

        TtsModelOptions.Clear();
        foreach (var model in models)
        {
            TtsModelOptions.Add(new ParamOptionViewModel(model.Id, model.DisplayName));
        }

        if (TtsModelOptions.Count == 0)
        {
            TtsModelOptions.Add(new ParamOptionViewModel(string.Empty, Localize("Param.TtsModelNone")));
        }

        var target = TtsModelOptions.FirstOrDefault(option =>
                         option.Value.Length > 0 && string.Equals(option.Value, previous, StringComparison.Ordinal))
                     ?? TtsModelOptions[0];

        _syncingTtsModel = true;
        SelectedTtsModelOption = target;
        _syncingTtsModel = false;

        if (!string.Equals(_settings.Current.TtsModelId, target.Value, StringComparison.Ordinal))
        {
            _settings.Current.TtsModelId = target.Value;
            _settings.Save();
        }

        NotifyTtsService();
    }

    partial void OnSelectedTtsModelOptionChanged(ParamOptionViewModel? value)
    {
        if (_syncingTtsModel || value is null)
        {
            return;
        }

        if (string.Equals(_settings.Current.TtsModelId, value.Value, StringComparison.Ordinal))
        {
            return;
        }

        _settings.Current.TtsModelId = value.Value;
        _settings.Save();
        NotifySettingsSaved();
        NotifyTtsService();
    }

    /// <summary>重建配音引擎设备下拉项（仅 CPU / GPU），并回填当前设置。</summary>
    private void SyncTtsDeviceOptions()
    {
        var current = TtsDevice.ToSetting();

        TtsDeviceOptions.Clear();
        TtsDeviceOptions.Add(new ParamOptionViewModel(TtsInferenceDevice.SettingCpu, Localize("Pref.Tts.DeviceCpu")));
        TtsDeviceOptions.Add(new ParamOptionViewModel(TtsInferenceDevice.SettingGpu, Localize("Pref.Tts.DeviceGpu")));

        var target = TtsDeviceOptions.FirstOrDefault(option =>
                         string.Equals(option.Value, current, StringComparison.Ordinal))
                     ?? TtsDeviceOptions[^1];

        _syncingTtsDevice = true;
        SelectedTtsDeviceOption = target;
        _syncingTtsDevice = false;
    }

    partial void OnSelectedTtsDeviceOptionChanged(ParamOptionViewModel? value)
    {
        if (_syncingTtsDevice || value is null)
        {
            return;
        }

        var device = TtsInferenceDevice.FromSetting(value.Value);
        if (string.Equals(TtsDevice.ToSetting(), device.ToSetting(), StringComparison.Ordinal))
        {
            return;
        }

        _settings.Current.TtsDevice = device.ToSetting();
        _settings.Save();
        NotifySettingsSaved();

        // 设备变化会影响可用构建与「启动服务」的前置条件；引擎信息在后台刷新。
        NotifyTtsService();
        _ = RefreshTtsEngineInfoAsync(CancellationToken.None);
    }

    /// <summary>重建 CustomVoice 音色下拉项，并回填当前设置（缺省用 ryan）。</summary>
    private void SyncTtsSpeakerOptions()
    {
        var current = NormalizeReferenceText(_settings.Current.TtsSpeaker) ?? TtsModelLocator.DefaultSpeaker;

        TtsSpeakerOptions.Clear();
        foreach (var speaker in TtsModelLocator.BuiltInSpeakers)
        {
            TtsSpeakerOptions.Add(new ParamOptionViewModel(speaker, speaker));
        }

        var target = TtsSpeakerOptions.FirstOrDefault(option =>
                         string.Equals(option.Value, current, StringComparison.OrdinalIgnoreCase))
                     ?? TtsSpeakerOptions.FirstOrDefault(option =>
                         string.Equals(option.Value, TtsModelLocator.DefaultSpeaker, StringComparison.OrdinalIgnoreCase))
                     ?? TtsSpeakerOptions[0];

        _syncingTtsSpeaker = true;
        SelectedTtsSpeakerOption = target;
        _syncingTtsSpeaker = false;

        if (!string.Equals(_settings.Current.TtsSpeaker, target.Value, StringComparison.OrdinalIgnoreCase))
        {
            _settings.Current.TtsSpeaker = target.Value;
            _settings.Save();
        }
    }

    partial void OnSelectedTtsSpeakerOptionChanged(ParamOptionViewModel? value)
    {
        if (_syncingTtsSpeaker || value is null)
        {
            return;
        }

        if (string.Equals(_settings.Current.TtsSpeaker, value.Value, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _settings.Current.TtsSpeaker = value.Value;
        _settings.Save();
        NotifySettingsSaved();
        NotifyTtsService();
    }

    /// <summary>重建识别设备下拉项（自动 / 仅 CPU / GPU 0–2），并回填当前设置。</summary>
    private void SyncAsrDeviceOptions()
    {
        var previous = AsrInferenceDevice.FromSetting(_settings.Current.AsrDevice).ToSetting();

        AsrDeviceOptions.Clear();
        AsrDeviceOptions.Add(new ParamOptionViewModel(AsrInferenceDevice.SettingAuto,
            Localize("Pref.Asr.DeviceAuto")));
        AsrDeviceOptions.Add(new ParamOptionViewModel(AsrInferenceDevice.SettingCpu,
            Localize("Pref.Asr.DeviceCpu")));

        // 只列出 crispasr 真正看到的 GPU；尚未探测成功时保留一个通用 GPU 0 选项。
        var devices = _asrDevices;
        if (devices is { Count: > 0 })
        {
            foreach (var device in devices)
            {
                AsrDeviceOptions.Add(new ParamOptionViewModel($"gpu{device.Index}",
                    $"{Localize("Pref.Asr.DeviceGpu", device.Index)} · {ShortenDeviceName(device.Description)}"));
            }
        }
        else if (devices is null)
        {
            AsrDeviceOptions.Add(new ParamOptionViewModel("gpu0", Localize("Pref.Asr.DeviceGpu", 0)));
        }

        var target = AsrDeviceOptions.FirstOrDefault(option =>
            string.Equals(option.Value, previous, StringComparison.Ordinal));

        if (target is null && devices is null && previous.StartsWith("gpu", StringComparison.Ordinal))
        {
            // 还没探测过 GPU：先保留已保存的序号，避免启动时把用户设置改掉。
            target = new ParamOptionViewModel(previous,
                Localize("Pref.Asr.DeviceGpu", AsrInferenceDevice.FromSetting(previous).GpuIndex ?? 0));
            AsrDeviceOptions.Add(target);
        }

        target ??= AsrDeviceOptions[0];

        _syncingAsrDevice = true;
        SelectedAsrDeviceOption = target;
        _syncingAsrDevice = false;

        if (devices is null)
        {
            return;
        }

        // 探测完成后如果之前选的 GPU 已不存在（换机器/只装了 CPU 构建），把设置归一到实际选项。
        var normalized = string.Equals(target.Value, AsrInferenceDevice.SettingAuto, StringComparison.Ordinal)
            ? null
            : target.Value;

        if (!string.Equals(_settings.Current.AsrDevice, normalized, StringComparison.Ordinal))
        {
            _settings.Current.AsrDevice = normalized;
            _settings.Save();
        }
    }

    /// <summary>探测 crispasr 实际可用的 GPU，用于生成识别设备下拉项。</summary>
    private async Task RefreshAsrDevicesAsync(CancellationToken cancellationToken)
    {
        try
        {
            // 用 GPU 偏好解析：装了 GPU 构建时它才枚举得出显卡。
            var executable = _crispAsr.Resolve(null, EngineVariantPreference.Gpu)?.ExecutablePath;

            if (executable is null)
            {
                _asrDevices = Array.Empty<CrispAsrDeviceInfo>();
            }
            else
            {
                _asrDevices = CrispAsrDeviceProbe.TryGetCached(executable)
                              ?? await CrispAsrDeviceProbe.ProbeAsync(executable, cancellationToken)
                                  .ConfigureAwait(true);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            _asrDevices = Array.Empty<CrispAsrDeviceInfo>();
        }

        SyncAsrDeviceOptions();
    }

    private static string ShortenDeviceName(string description)
    {
        var text = description.Trim();
        return text.Length <= 36 ? text : text[..35] + "…";
    }

    partial void OnSelectedAsrDeviceOptionChanged(ParamOptionViewModel? value)
    {
        if (_syncingAsrDevice || value is null)
        {
            return;
        }

        var setting = string.Equals(value.Value, AsrInferenceDevice.SettingAuto, StringComparison.Ordinal)
            ? null
            : value.Value;

        if (string.Equals(_settings.Current.AsrDevice, setting, StringComparison.Ordinal))
        {
            return;
        }

        _settings.Current.AsrDevice = setting;
        _settings.Save();
        NotifySettingsSaved();
    }

    [RelayCommand]
    private async Task BrowseTtsVoiceAsync(CancellationToken cancellationToken)
    {
        var files = await _dialogs.PickOpenFilesAsync(Localize("Param.VoicePick"), cancellationToken);
        if (files.Count == 0)
        {
            return;
        }

        TtsVoicePathText = files[0];
    }

    [RelayCommand]
    private void ResetTtsVoice() => TtsVoicePathText = string.Empty;

    partial void OnTtsVoicePathTextChanged(string value) => PersistTtsVoice();

    partial void OnTtsReferenceTextChanged(string value) => PersistTtsReferenceText();

    private void PersistTtsVoice()
    {
        var path = NormalizePath(TtsVoicePathText);
        if (string.Equals(_settings.Current.TtsVoicePath, path, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _settings.Current.TtsVoicePath = path;
        _settings.Save();
        NotifySettingsSaved();
        NotifyTtsService();
    }

    private void PersistTtsReferenceText()
    {
        var text = NormalizeReferenceText(TtsReferenceText);
        if (string.Equals(_settings.Current.TtsReferenceText, text, StringComparison.Ordinal))
        {
            return;
        }

        _settings.Current.TtsReferenceText = text;
        _settings.Save();
        NotifySettingsSaved();
        NotifyTtsService();
    }

    /// <summary>首选项中配置的配音模型；未配置时回退到已安装的第一个。</summary>
    private TtsModelInfo? ResolveTtsModel()
        => TtsModelLocator.FindInstalled(_modelInstaller, _settings.Current.TtsModelId);

    /// <summary>当前配音模型需要的引擎；模型未配置时按 crispasr（也是历史默认）。</summary>
    private EngineSpec ResolveTtsEngineSpec()
    {
        _ttsEngineSpec = EngineSpecs.Resolve(ResolveTtsModel()?.Engine);
        return _ttsEngineSpec;
    }

    /// <summary>配音语言候选：空值为「自动」，其余与 Ming 3.0 支持的语言一一对应。</summary>
    public ObservableCollection<ParamOptionViewModel> TtsLanguageOptions { get; } = new();

    /// <summary>是否显示「配音语言」下拉（audio.cpp 的 Ming 系列）。</summary>
    public bool ShowTtsLanguage => TtsModelLocator.SupportsLanguageOption(ResolveTtsModel()?.Engine);

    [ObservableProperty]
    private ParamOptionViewModel? _selectedTtsLanguageOption;

    private void SyncTtsLanguageOptions()
    {
        var current = NormalizeReferenceText(_settings.Current.TtsLanguage) ?? string.Empty;

        if (TtsLanguageOptions.Count == 0)
        {
            TtsLanguageOptions.Add(new ParamOptionViewModel(string.Empty, Localize("Pref.Tts.LanguageAuto")));
            foreach (var (code, label) in new[]
                     {
                         ("zh", "中文"), ("en", "English"), ("ja", "日本語"), ("ko", "한국어"),
                         ("de", "Deutsch"), ("fr", "Français"), ("es", "Español")
                     })
            {
                TtsLanguageOptions.Add(new ParamOptionViewModel(code, label));
            }
        }

        var target = TtsLanguageOptions.FirstOrDefault(option =>
                         string.Equals(option.Value, current, StringComparison.OrdinalIgnoreCase))
                     ?? TtsLanguageOptions[0];

        _syncingTtsLanguage = true;
        SelectedTtsLanguageOption = target;
        _syncingTtsLanguage = false;
    }

    partial void OnSelectedTtsLanguageOptionChanged(ParamOptionViewModel? value)
    {
        if (_syncingTtsLanguage || value is null)
        {
            return;
        }

        var language = string.IsNullOrWhiteSpace(value.Value) ? null : value.Value;
        if (string.Equals(_settings.Current.TtsLanguage, language, StringComparison.Ordinal))
        {
            return;
        }

        _settings.Current.TtsLanguage = language;
        _settings.Save();
        NotifySettingsSaved();
        NotifyTtsService();
    }

    /// <summary>当前配音模型是否走内置音色（CustomVoice 系列：<c>--voice</c> 传音色名）。</summary>
    public bool IsTtsSpeakerMode => ResolveTtsModel() is { } model
                                    && TtsModelLocator.UsesBuiltInSpeaker(model.Backend);

    /// <summary>是否走「参考音频 + 参考文本」的音色克隆流程。</summary>
    public bool IsTtsReferenceVoiceMode => !IsTtsSpeakerMode;

    /// <summary>
    /// 首选项中配置的音色：CustomVoice 返回内置音色名（缺省 <see cref="TtsModelLocator.DefaultSpeaker"/>），
    /// 其它后端返回存在的参考音频路径（文件不存在时 null）。
    /// </summary>
    private string? ResolveTtsVoice()
    {
        var model = ResolveTtsModel();
        if (model is not null && TtsModelLocator.UsesBuiltInSpeaker(model.Backend))
        {
            return NormalizeReferenceText(_settings.Current.TtsSpeaker) ?? TtsModelLocator.DefaultSpeaker;
        }

        var voice = NormalizePath(_settings.Current.TtsVoicePath);
        return voice is not null && File.Exists(voice) ? voice : null;
    }

    /// <summary>首选项中配置的参考音频逐字转写；留空时返回 null（仅音色克隆后端的必需参数）。</summary>
    private string? ResolveTtsReferenceText()
        => NormalizeReferenceText(_settings.Current.TtsReferenceText);

    private static string? NormalizeReferenceText(string? value)
    {
        var text = value?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private void NotifyTtsService()
    {
        OnPropertyChanged(nameof(TtsService));
        OnPropertyChanged(nameof(TtsServiceStatusText));
        OnPropertyChanged(nameof(TtsServiceDotBrush));
        OnPropertyChanged(nameof(IsTtsServiceRunning));
        OnPropertyChanged(nameof(IsTtsServiceStarting));
        OnPropertyChanged(nameof(CanToggleTtsService));
        OnPropertyChanged(nameof(TtsServiceToggleTip));
        OnPropertyChanged(nameof(ShowsTtsStartIcon));
        OnPropertyChanged(nameof(ShowsTtsRestartIcon));
        OnPropertyChanged(nameof(ShowsTtsStopIcon));
        ToggleTtsServiceCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(IsTtsSpeakerMode));
        OnPropertyChanged(nameof(IsTtsReferenceVoiceMode));
        OnPropertyChanged(nameof(ShowTtsLanguage));
        OnPropertyChanged(nameof(ConfiguredTtsLanguage));
    }

    [RelayCommand]
    private void SelectLanguage(string? culture)
    {
        if (string.IsNullOrEmpty(culture))
        {
            return;
        }

        SelectLanguageOption(AppLanguageExtensions.FromCulture(culture));
    }

    private void SelectLanguageOption(AppLanguage language)
    {
        _localizer.SetLanguage(language);
        SyncLanguageOptions();
    }

    private void SyncLanguageOptions()
    {
        foreach (var option in LanguageOptions)
        {
            option.IsSelected = option.Language == _localizer.Current;
        }

        // 下拉框与按钮列表共用同一份选项，选中项跟着当前语言走，避免切语言后再赋值触发回环。
        _syncingLanguageSelection = true;
        SelectedLanguageOption = LanguageOptions.FirstOrDefault(option => option.IsSelected)
                                 ?? LanguageOptions.FirstOrDefault();
        _syncingLanguageSelection = false;
    }

    partial void OnSelectedLanguageOptionChanged(LanguageOptionViewModel? value)
    {
        if (_syncingLanguageSelection || value is null || value.Language == _localizer.Current)
        {
            return;
        }

        SelectLanguageOption(value.Language);
    }

    /// <summary>外观主题选项是本地化快照，切语言或恢复默认时整表重建并恢复当前选择。</summary>
    private void SyncThemeOptions()
    {
        var current = AppThemes.Parse(_settings.Current.Theme);

        _syncingThemeSelection = true;
        ThemeOptions.Clear();
        ThemeOptions.Add(new ParamOptionViewModel(AppThemes.Serialize(AppTheme.Dark), Localize("Settings.Theme.Dark")));
        ThemeOptions.Add(new ParamOptionViewModel(AppThemes.Serialize(AppTheme.Light), Localize("Settings.Theme.Light")));
        SelectedThemeOption = ThemeOptions.First(option => AppThemes.Parse(option.Value) == current);
        _syncingThemeSelection = false;
    }

    partial void OnSelectedThemeOptionChanged(ParamOptionViewModel? value)
    {
        if (_syncingThemeSelection || value is null)
        {
            return;
        }

        var theme = AppThemes.Parse(value.Value);
        var serialized = AppThemes.Serialize(theme);
        if (string.Equals(_settings.Current.Theme, serialized, StringComparison.Ordinal))
        {
            return;
        }

        _settings.Current.Theme = serialized;
        _settings.Save();
        AppThemes.Apply(theme);
        NotifySettingsSaved();
    }

    private void OnLanguageChanged(object? sender, EventArgs e)
    {
        SyncLanguageOptions();
        SyncThemeOptions();

        foreach (var item in PreferencesTabs)
        {
            item.NotifyLanguageChanged();
        }

        // 「关于」页的版本行与更新状态文案都是本地化快照。
        OnPropertyChanged(nameof(AboutVersionText));
        OnPropertyChanged(nameof(UpdateStatusText));

        // 字幕样式的下拉项文案是本地化快照，切换语言后需要重建并恢复当前选择。
        var subtitleStyle = BuildSubtitleStyle();
        BuildSubtitleStyleOptions();
        ApplySubtitleStyle(subtitleStyle);

        Models.NotifyLanguageChanged();
        SyncTtsDeviceOptions();
        SyncAsrDeviceOptions();
        NotifyTtsService();
        OnPropertyChanged(nameof(ProxyStatusText));
        OnPropertyChanged(nameof(IsProxyInvalid));
        OnPropertyChanged(nameof(FfmpegBadgeText));
        OnPropertyChanged(nameof(GpuBadgeText));
        OnPropertyChanged(nameof(TaskLogSubtitle));
        OnPropertyChanged(nameof(SupportedFormatsText));
        OnPropertyChanged(nameof(DropOverlayTitle));
        OnPropertyChanged(nameof(DropOverlayHint));
        OnPropertyChanged(nameof(VideoFormatsText));
        OnPropertyChanged(nameof(AudioFormatsText));
        OnPropertyChanged(nameof(SubtitleFormatsText));
        OnPropertyChanged(nameof(TrayHintTitle));
        OnPropertyChanged(nameof(TrayHintText));
        OnPropertyChanged(nameof(TrayHintHideText));
        OnPropertyChanged(nameof(TrayHintExitText));
        OnPropertyChanged(nameof(ResetSettingsTitle));
        OnPropertyChanged(nameof(ResetSettingsText));
        OnPropertyChanged(nameof(ResetSettingsConfirmText));
        NotifySettingsSaved();
        NotifySubtitlePreview();

        foreach (var file in _files)
        {
            file.RefreshChips(_groupParams[file.Type]);
            file.NotifyLanguageChanged();
        }

        foreach (var task in _queue)
        {
            task.NotifyLanguageChanged();
        }

        RebuildGroups();
        BuildInspector();
        RefreshQueue();

        OnPropertyChanged(nameof(ProjectTitle));
        OnPropertyChanged(nameof(ProjectSummary));
        OnPropertyChanged(nameof(QueueStatusText));
        OnPropertyChanged(nameof(QueueStatsText));
        OnPropertyChanged(nameof(NowTagText));
        OnPropertyChanged(nameof(QueuePauseText));
        NotifyMini();
        NotifyFfmpegStatus();
        OnPropertyChanged(nameof(IsPunctuationAvailable));
    }


    private void Tick()
    {
        if (!QueueRunning)
        {
            return;
        }

        if (_runLoop is { IsCompleted: false })
        {
            return;
        }

        var next = _queue.FirstOrDefault(q => q.Status == BatchStatus.Pending);
        if (next is null)
        {
            // 没有待执行任务时自动收尾，避免「调度中」一直挂着（例如取消当前任务后没有后续任务）。
            if (CurrentTask is null && QueueRunning)
            {
                QueueRunning = false;
            }

            NotifyMini();
            return;
        }

        _runCts?.Dispose();
        _runCts = new CancellationTokenSource();
        _runLoop = RunTaskAsync(next, _runCts.Token);
    }

    private async Task RunTaskAsync(QueueTaskViewModel task, CancellationToken cancellationToken)
    {
        BeginTask(task);

        // 步骤列表为空说明入队时没勾选任何操作，直接判失败并写明原因，而不是静默跳过。
        if (!HasRunnableSteps(task))
        {
            FailTask(task, Localize("TaskLog.NoOperation"));
            RefreshQueueRows();
            UpdateQueueHint();
            NotifyMini();
            return;
        }

        var trace = DebugTrace.Create(DebugMode);
        string? debugPath = null;

        try
        {
            // 合并任务不挂在文件列表上，直接按队列里保存的编辑态生成计划。
            if (task.Merge is { } mergeJob)
            {
                var mergePlan = _mergePlanner.CreatePlan(mergeJob);
                if (trace is not null)
                {
                    debugPath = InitializeMergeTrace(trace, task, mergePlan);
                }

                task.AddLog(Localize("TaskLog.Source", mergePlan.SourcePath));
                task.AddLog(Localize("TaskLog.Output", mergePlan.OutputDirectory));

                await RunMediaAsync(task, mergePlan, trace, cancellationToken).ConfigureAwait(true);

                if (task.Status == BatchStatus.Running)
                {
                    FinishTask(task);
                }

                return;
            }

            var file = FindFile(task.FileId);
            var plan = file?.SourcePath is { Length: > 0 } sourcePath
                ? _jobPlanner.CreatePlan(file.Type, sourcePath, _groupParams[file.Type], file.Overrides,
                    GetExecutionOrder(file.Type), subtitleStyle: _settings.Current.SubtitleStyle)
                : null;

            if (trace is not null)
            {
                debugPath = InitializeTaskTrace(trace, task, file, plan);
            }

            if (file?.SourcePath is { Length: > 0 } logSource)
            {
                task.AddLog(Localize("TaskLog.Source", logSource));
                task.AddLog(Localize("TaskLog.Output",
                    plan?.OutputDirectory
                    ?? OutputDirectoryResolver.ResolveTaskDirectory(logSource)));
            }

            AsrSettings? asr = null;
            if (file?.SourcePath is { Length: > 0 }
                && MediaParameterResolver.IsEnabled(_groupParams[file.Type], file.Overrides, MediaParameterValues.OpAsr))
            {
                asr = MediaParameterResolver.ResolveAsr(_groupParams[file.Type], file.Overrides);
            }

            TranslateSettings? translate = null;
            if (file?.SourcePath is { Length: > 0 }
                && MediaParameterResolver.IsEnabled(_groupParams[file.Type], file.Overrides,
                    MediaParameterValues.OpTranslate))
            {
                translate = MediaParameterResolver.ResolveTranslate(_groupParams[file.Type], file.Overrides);
            }

            TtsSettings? tts = null;
            if (file is { Type: BatchFileType.Subtitle, SourcePath: { Length: > 0 } }
                && MediaParameterResolver.IsEnabled(_groupParams[file.Type], file.Overrides, MediaParameterValues.OpTts))
            {
                tts = MediaParameterResolver.ResolveTts(_groupParams[file.Type], file.Overrides);
            }

            if (plan is null && asr is null && translate is null && tts is null)
            {
                FailTask(task, Localize("TaskLog.NoOperation"));
            }
            else
            {
                var subtitleSource = file?.SourcePath;

                if (translate is not null && asr is null)
                {
                    var translation = await RunTranslateAsync(task, file!, translate, trace, cancellationToken)
                        .ConfigureAwait(true);
                    subtitleSource = translation.SubtitlePath;
                }
                else if (asr is null)
                {
                    if (plan is not null)
                    {
                        await RunMediaAsync(task, plan, trace, cancellationToken).ConfigureAwait(true);
                    }
                }
                else
                {
                    var mediaSteps = plan?.Steps ?? Array.Empty<MediaJobStep>();
                    var leadingSteps = mediaSteps
                        .Where(step => step.Kind == MediaStepKind.ExtractAudio)
                        .ToList();
                    var trailingSteps = mediaSteps
                        .Where(step => step.Kind != MediaStepKind.ExtractAudio)
                        .ToList();

                    if (plan is not null && leadingSteps.Count > 0)
                    {
                        await RunMediaAsync(task, plan with { Steps = leadingSteps }, trace, cancellationToken)
                            .ConfigureAwait(true);
                    }

                    if (file is not null && task.Status == BatchStatus.Running)
                    {
                        await RunAsrAsync(task, file, asr, trace, cancellationToken).ConfigureAwait(true);
                    }

                    if (plan is not null && trailingSteps.Count > 0 && task.Status == BatchStatus.Running)
                    {
                        await RunMediaAsync(task, plan with { Steps = trailingSteps }, trace, cancellationToken)
                            .ConfigureAwait(true);
                    }
                }

                if (tts is not null && file is not null && task.Status == BatchStatus.Running)
                {
                    await RunTtsAsync(task, file, subtitleSource ?? file.SourcePath!, tts, trace, cancellationToken)
                        .ConfigureAwait(true);
                }
            }

            if (task.Status == BatchStatus.Running)
            {
                FinishTask(task);
            }
        }
        catch (OperationCanceledException)
        {
            ResetTask(task);
        }
        catch (Exception exception)
        {
            trace?.Write($"失败：{exception.GetType().Name}: {exception.Message}");
            if (!string.IsNullOrWhiteSpace(exception.StackTrace))
            {
                trace?.Write(exception.StackTrace);
            }

            FailTask(task, exception.Message);
        }
        finally
        {
            if (trace is not null)
            {
                await SaveTaskTraceAsync(task, trace, debugPath).ConfigureAwait(true);
            }

            _runLoop = null;
            RefreshQueueRows();
            UpdateQueueHint();
            NotifyMini();
        }
    }

    /// <summary>
    /// 调试模式：把任务元信息、运行环境与参数写入日志，并返回日志落盘路径。
    /// 源文件缺失时返回 null，此时只有任务日志面板可见本次采集内容。
    /// </summary>
    /// <summary>合并任务的调试日志路径：没有文件项，直接从计划里取输出目录。</summary>
    private static string InitializeMergeTrace(DebugTrace trace, QueueTaskViewModel task, MediaJobPlan plan)
    {
        trace.Section("任务");
        trace.Write($"名称：{task.Name}");
        trace.Section("合并");
        trace.Write($"视频：{plan.SourcePath}");
        trace.Write($"输出目录：{plan.OutputDirectory}");
        trace.Write($"输出：{plan.Steps.FirstOrDefault()?.OutputPath}");
        return TaskDebugLog.ResolvePath(plan.OutputDirectory, plan.SourcePath);
    }

    private string? InitializeTaskTrace(DebugTrace trace, QueueTaskViewModel task, BatchFileItemViewModel? file,
        MediaJobPlan? plan)
    {
        trace.Section("任务");
        trace.Write($"名称：{task.Name}");
        trace.Write($"类型：{task.Type}");

        trace.Section("环境");
        trace.Write($"应用版本：{typeof(App).Assembly.GetName().Version}");
        trace.Write($"运行时：{RuntimeInformation.FrameworkDescription}");
        trace.Write($"系统：{RuntimeInformation.OSDescription}（{RuntimeInformation.ProcessArchitecture}）");
        trace.Write($"处理器数：{Environment.ProcessorCount}");
        trace.Write($"程序目录：{AppContext.BaseDirectory}");

        if (file?.SourcePath is not { Length: > 0 } sourcePath)
        {
            return null;
        }

        trace.Section("文件");
        trace.Write($"源文件：{sourcePath}");

        var outputDirectory = plan?.OutputDirectory
            ?? OutputDirectoryResolver.ResolveTaskDirectory(sourcePath);
        trace.Write($"输出目录：{outputDirectory}");

        TraceParameters(trace, file);
        return TaskDebugLog.ResolvePath(outputDirectory, sourcePath);
    }

    /// <summary>记录该文件生效的参数（参数组 + 文件覆盖），便于对照产物排查。</summary>
    private void TraceParameters(DebugTrace trace, BatchFileItemViewModel file)
    {
        var group = _groupParams[file.Type];

        trace.Section("参数");
        trace.Write($"参数组：{file.Type}");

        var enabled = group.Ops.Where(pair => pair.Value).Select(pair => pair.Key).ToArray();
        trace.Write("启用项：" + (enabled.Length == 0 ? "(无)" : string.Join(", ", enabled)));

        foreach (var (key, value) in group.Values)
        {
            trace.Write($"  {key} = {value}");
        }

        foreach (var segment in group.Segments)
        {
            trace.Write($"  片段：{segment.Start} → {segment.End}");
        }

        if (file.Overrides.Count == 0)
        {
            return;
        }

        trace.Section("文件覆盖参数");
        foreach (var (key, value) in file.Overrides.Ops)
        {
            trace.Write($"  {key} = {value}");
        }

        foreach (var (key, value) in file.Overrides.Values)
        {
            trace.Write($"  {key} = {value}");
        }

        if (file.Overrides.Segments is { } segments)
        {
            foreach (var segment in segments)
            {
                trace.Write($"  片段：{segment.Start} → {segment.End}");
            }
        }
    }

    /// <summary>调试模式：任务结束后把采集内容写入输出目录，并在任务日志中给出路径。</summary>
    private async Task SaveTaskTraceAsync(QueueTaskViewModel task, DebugTrace trace, string? path)
    {
        trace.Section("结果");
        trace.Write($"状态：{task.Status}");

        if (!string.IsNullOrEmpty(task.DurationText))
        {
            trace.Write($"耗时：{task.DurationText}");
        }

        if (path is null)
        {
            task.AddLog(Localize("TaskLog.DebugLogFailed"), TaskLogLevel.Warn);
            task.Refresh();
            return;
        }

        var header = "# Subline 调试日志\n"
            + $"# 生成时间：{DateTime.Now:yyyy-MM-dd HH:mm:ss}\n"
            + $"# 任务：{task.Name}\n";

        var saved = await TaskDebugLog.SaveAsync(path, header + trace.ToText()).ConfigureAwait(true);
        task.AddLog(saved is null
            ? Localize("TaskLog.DebugLogFailed")
            : Localize("TaskLog.DebugLog", saved), saved is null ? TaskLogLevel.Warn : TaskLogLevel.Info);
        task.Refresh();
    }

    private void BeginTask(QueueTaskViewModel task)
    {
        task.ClearLogs();
        task.FailureSummary = null;
        task.Status = BatchStatus.Running;
        task.StartedAt = DateTime.Now;
        task.AddLog(Localize("TaskLog.Started", task.Name), TaskLogLevel.Info);

        for (var i = 0; i < task.Steps.Count; i++)
        {
            task.Steps[i].Status = i == 0 ? QueueStepStatus.Running : QueueStepStatus.Pending;
            task.Steps[i].Progress = 0;
        }

        task.Progress = 0;

        var file = FindFile(task.FileId);
        if (file is not null)
        {
            file.Status = BatchStatus.Running;
            file.Progress = 0;
        }

        NowTask = task;
        RefreshQueueRows();
        UpdateQueueHint();
        NotifyMini();
    }

    private async Task RunMediaAsync(QueueTaskViewModel task, MediaJobPlan plan, DebugTrace? trace,
        CancellationToken cancellationToken)
    {
        var map = BuildPlanStepMap(task, plan);
        var progress = new Progress<MediaJobProgress>(value => ApplyJobProgress(task, map, value));

        var result = await _mediaProcessor.ProcessAsync(plan, progress, cancellationToken, trace)
            .ConfigureAwait(true);

        if (result.Canceled)
        {
            throw new OperationCanceledException(cancellationToken);
        }

        if (!result.Succeeded)
        {
            if (!string.IsNullOrWhiteSpace(result.ErrorTail))
            {
                task.AddLog(Localize("TaskLog.ProcessError"), TaskLogLevel.Error);
                foreach (var line in result.ErrorTail
                             .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                             .TakeLast(20))
                {
                    task.AddLog(line.Trim(), TaskLogLevel.Error);
                }
            }

            // 结构化失败要给出可翻译的说明；Media 层的 ErrorTail 是给日志看的。
            var failureMessage = result.Failure switch
            {
                { Kind: MediaJobFailureKind.HardwareEncoderUnavailable, Encoder: { } encoder } =>
                    Localize("TaskLog.HardwareEncoderUnsupported",
                        VideoEncoders.HardwareName(encoder) ?? encoder.ToString()),
                { Kind: MediaJobFailureKind.WatermarkFontUnavailable } =>
                    Localize("TaskLog.WatermarkFontUnavailable"),
                _ => null
            };

            if (failureMessage is not null)
            {
                task.AddLog(failureMessage, TaskLogLevel.Error);
                FailTask(task, failureMessage);
                return;
            }

            FailTask(task, SummarizeError(result.ErrorTail));
            return;
        }

        foreach (var output in result.Outputs)
        {
            task.AddLog(Localize("TaskLog.OutputFile", output), TaskLogLevel.Success);
        }
    }

    private async Task RunAsrAsync(QueueTaskViewModel task, BatchFileItemViewModel file, AsrSettings settings,
        DebugTrace? trace, CancellationToken cancellationToken)
    {
        var stepIndex = BeginStep(task, "Step.Asr");

        // 模型目录只以清单为准：crispasr 的 gguf 模型落在 <模型根目录>/asr/<id>，
        // 手工放进 models/ 的目录不再兜底，未安装就直接提示去下载。
        var descriptor = ModelCatalog.Find(settings.ModelId);
        if (descriptor is null || descriptor.Kind != ModelKind.Asr)
        {
            throw new InvalidOperationException(
                LocalizeByEdition("Toast.AsrModelMissing", "Toast.AsrModelMissingImport"));
        }

        var modelDirectory = _modelInstaller.GetModelPath(descriptor);
        if (!_modelInstaller.IsInstalled(descriptor)
            || !_transcription.IsModelAvailable(modelDirectory))
        {
            throw new InvalidOperationException(
                LocalizeByEdition("Toast.AsrModelMissing", "Toast.AsrModelMissingImport"));
        }

        // 设备选择不仅影响 --no-gpu/-dev，还要决定用哪个构建（cpu / vulkan / cuda …）。
        var device = AsrInferenceDevice.FromSetting(_settings.Current.AsrDevice);
        var preference = device.ForceCpu
            ? EngineVariantPreference.Cpu
            : device.GpuIndex is not null
                ? EngineVariantPreference.Gpu
                : EngineVariantPreference.Auto;

        var runtime = _crispAsr.Resolve(null, preference);
        var enginePath = runtime?.ExecutablePath;
        if (runtime is null || enginePath is null)
        {
            throw new InvalidOperationException(Localize("Toast.TtsExeMissing"));
        }

        trace?.Write($"引擎构建：{runtime.Variant} · {enginePath}");

        if (device.GpuIndex is not null && EngineLocator.IsCpuVariant(runtime.Variant))
        {
            // 只装了 CPU 构建时用不了 GPU：提示一次，任务继续。
            var warning = Localize("TaskLog.AsrGpuUnavailable");
            trace?.Write(warning);
            task.AddLog(warning, TaskLogLevel.Warn);
        }

        var alignerPath = ResolveForcedAligner(settings.ModelId);

        var toolchain = await _ffmpegLocator.ResolveAsync(cancellationToken).ConfigureAwait(true);
        if (toolchain is null)
        {
            throw new InvalidOperationException(Localize("Toast.FfmpegMissing"));
        }

        var sourcePath = Path.GetFullPath(file.SourcePath!);

        // ASS 的 PlayRes 要跟源画幅走，否则竖屏 / 超宽屏字幕会整体走形；SRT/VTT 没有画布概念，不用白跑一次探测。
        var frame = settings.Format == SubtitleFormat.Ass
            ? await _probe.ProbeAsync(sourcePath, cancellationToken).ConfigureAwait(true)
            : null;

        var request = new TranscriptionRequest(
            sourcePath,
            modelDirectory,
            OutputDirectoryResolver.ResolveTaskDirectory(sourcePath),
            settings.Language,
            settings.UseVad,
            settings.MaxCharsPerLine,
            toolchain.FfmpegPath,
            settings.PunctuationWriteToText,
            settings.ModelId,
            EnhanceSpeech: settings.EnhanceSpeech,
            Trace: trace,
            EnginePath: enginePath,
            AlignerPath: alignerPath,
            Device: device,
            Format: settings.Format,
            Style: _settings.Current.SubtitleStyle,
            FrameWidth: frame?.Width ?? 0,
            FrameHeight: frame?.Height ?? 0);

        var progress = new Progress<double>(value => ApplyStepProgress(task, stepIndex, value));
        var transcription = await _transcription.TranscribeAsync(request, progress, cancellationToken)
            .ConfigureAwait(true);

        task.AddLog(Localize("TaskLog.AsrDone", transcription.CueCount,
            transcription.Duration.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture),
            transcription.VadMode), TaskLogLevel.Success);
        task.AddLog(Localize("TaskLog.OutputFile", transcription.SubtitlePath), TaskLogLevel.Success);

        CompleteStep(task, stepIndex, Path.GetFileName(transcription.SubtitlePath));
    }

    private async Task<SubtitleTranslationResult> RunTranslateAsync(QueueTaskViewModel task,
        BatchFileItemViewModel file, TranslateSettings settings, DebugTrace? trace,
        CancellationToken cancellationToken)
    {
        var stepIndex = BeginStep(task, "Step.Translate");

        var sourcePath = Path.GetFullPath(file.SourcePath!);
        if (!SubtitleDocumentReader.Supports(sourcePath))
        {
            throw new NotSupportedException(Localize("Toast.SubtitleUnsupported"));
        }

        if (string.IsNullOrWhiteSpace(settings.ProfileId))
        {
            throw new InvalidOperationException(
                LocalizeByEdition("Toast.TranslateModelMissing", "Toast.TranslateModelMissingImport"));
        }

        var request = new SubtitleTranslationRequest(
            sourcePath,
            OutputDirectoryResolver.ResolveTaskDirectory(sourcePath),
            settings.TargetLanguage,
            settings.ProfileId,
            Prompt: settings.Prompt,
            DebugMode: DebugMode,
            Trace: trace);

        task.AddLog(Localize("TaskLog.TranslateRequest",
            settings.TargetLanguage,
            string.IsNullOrWhiteSpace(settings.ProfileId) ? Localize("TaskLog.DefaultModel") : settings.ProfileId));

        var progress = new Progress<double>(value => ApplyStepProgress(task, stepIndex, value));
        var result = await _subtitleTranslation.TranslateAsync(request, progress, cancellationToken)
            .ConfigureAwait(true);

        task.AddLog(Localize("TaskLog.TranslateDone", result.CueCount, result.ChangedCount, result.RequestCount),
            result.RevertedCount > 0 ? TaskLogLevel.Warn : TaskLogLevel.Success);

        if (result.RevertedCount > 0)
        {
            task.AddLog(Localize("TaskLog.TranslateReverted", result.RevertedCount), TaskLogLevel.Warn);
        }

        task.AddLog(Localize("TaskLog.OutputFile", result.SubtitlePath), TaskLogLevel.Success);

        if (!string.IsNullOrEmpty(result.DebugPath))
        {
            task.AddLog(Localize("TaskLog.DebugOutput", result.DebugPath), TaskLogLevel.Warn);
        }

        CompleteStep(task, stepIndex, Path.GetFileName(result.SubtitlePath));
        ShowToast(Localize("Toast.TranslateDone", Path.GetFileName(result.SubtitlePath)));
        return result;
    }

    /// <summary>配音：逐条合成字幕文本，按对齐策略贴合或回写时间轴，产出 <c>{stem}.dub.wav</c>。</summary>
    private async Task RunTtsAsync(QueueTaskViewModel task, BatchFileItemViewModel file, string sourcePath,
        TtsSettings settings, DebugTrace? trace, CancellationToken cancellationToken)
    {
        var stepIndex = BeginStep(task, "Step.Tts");

        if (!File.Exists(sourcePath))
        {
            throw new FileNotFoundException(Localize("Toast.TtsSourceMissing"), sourcePath);
        }

        var model = ResolveTtsModel();
        if (model is null)
        {
            throw new InvalidOperationException(Localize("Toast.TtsModelMissing"));
        }

        var voicePath = ResolveTtsVoice();
        if (voicePath is null)
        {
            throw new InvalidOperationException(Localize("Toast.TtsVoiceMissing"));
        }

        // 克隆后端缺参考文本时引擎只会回「空音频」，先给出可操作的提示，而不是让用户去猜。
        if (TtsModelLocator.RequiresReferenceText(model.Backend)
            && !voicePath.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase)
            && ResolveTtsReferenceText() is null)
        {
            throw new InvalidOperationException(Localize("Toast.TtsReferenceTextMissing"));
        }

        // 服务是可选的基础设施：未启动或配置已变更时自动拉起 / 热重启，用户无需理解这一层。
        if (!IsTtsServiceCurrent)
        {
            _ttsServiceBusy = true;
            NotifyTtsService();

            try
            {
                await EnsureTtsServiceAsync(trace, cancellationToken).ConfigureAwait(true);
            }
            finally
            {
                _ttsServiceBusy = false;
                NotifyTtsService();
            }

            task.AddLog(Localize("TaskLog.TtsServiceAutoStart",
                _ttsHost.Status.ModelFileName ?? _ttsHost.Status.ModelDisplayName ?? string.Empty));
        }

        // 引擎定位结果写入任务调试日志，便于事后确认到底用了哪个变体/版本。
        if (trace is not null)
        {
            var runtime = _ttsActiveRuntime;
            trace.Section("配音引擎");
            trace.Write(runtime is null
                ? $"可执行文件：未知（服务已在运行，地址 {_ttsHost.Status.BaseUrl}）"
                : $"可执行文件：{runtime.ExecutablePath}");
            trace.Write(runtime is null
                ? "变体：未知"
                : $"变体：{runtime.Variant}（版本 {runtime.Version ?? _engines.Manifest(EngineSpecs.CrispAsr).Version}）");
            trace.Write($"模型：{model.ModelPath}");
            trace.Write(TtsModelLocator.UsesBuiltInSpeaker(model.Backend)
                ? $"内置音色：{voicePath}"
                : $"参考音色：{voicePath}");
            trace.Write($"服务地址：{_ttsHost.Status.BaseUrl}");
        }

        // 输出目录跟任务源文件走；当配音输入是翻译产物时，避免为翻译副本再建一个目录。
        var taskSource = Path.GetFullPath(file.SourcePath!);
        var outputDirectory = OutputDirectoryResolver.ResolveTaskDirectory(taskSource);

        var toolchain = await _ffmpegLocator.ResolveAsync(cancellationToken).ConfigureAwait(true);

        var request = new TtsRequest(
            Path.GetFullPath(sourcePath),
            outputDirectory,
            model,
            voicePath,
            settings.SpeedRatio,
            settings.AlignMode,
            toolchain?.FfmpegPath,
            trace);

        task.AddLog(Localize("TaskLog.TtsRequest", model.DisplayName,
            Path.GetFileName(voicePath)));

        var progress = new Progress<double>(value => ApplyStepProgress(task, stepIndex, value));
        var result = await _tts.SynthesizeAsync(request, progress, cancellationToken).ConfigureAwait(true);

        task.AddLog(Localize("TaskLog.TtsDone", result.CueCount,
                result.Duration.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture),
                result.StretchedCount, result.ReflowedCount),
            result.ReflowedCount > 0 ? TaskLogLevel.Warn : TaskLogLevel.Success);

        // T10：没装 ffmpeg 时「字幕驱动 / 混合」只能退化成音频驱动，必须让用户知道时间轴被回写了。
        var alignDegraded = !result.TempoAvailable && settings.AlignMode != TtsAlignMode.Audio;
        if (alignDegraded)
        {
            task.AddLog(Localize("TaskLog.TtsAlignDegraded"), TaskLogLevel.Warn);
        }

        task.AddLog(Localize("TaskLog.OutputFile", result.AudioPath), TaskLogLevel.Success);

        if (!string.IsNullOrEmpty(result.SubtitlePath))
        {
            task.AddLog(Localize("TaskLog.TtsSubtitle", result.SubtitlePath), TaskLogLevel.Warn);
        }

        CompleteStep(task, stepIndex, Path.GetFileName(result.AudioPath));
        ShowToast(alignDegraded
            ? Localize("Toast.TtsAlignDegraded", Path.GetFileName(result.AudioPath))
            : Localize("Toast.TtsDone", Path.GetFileName(result.AudioPath)));
    }

    private int BeginStep(QueueTaskViewModel task, string labelKey)
    {
        var stepIndex = -1;
        for (var i = 0; i < task.Steps.Count; i++)
        {
            if (task.Steps[i].LabelKey == labelKey)
            {
                stepIndex = i;
                break;
            }
        }

        if (stepIndex >= 0)
        {
            for (var i = 0; i < stepIndex; i++)
            {
                task.Steps[i].Status = QueueStepStatus.Done;
                task.Steps[i].Progress = 100;
            }

            task.Steps[stepIndex].Status = QueueStepStatus.Running;
            task.Steps[stepIndex].Progress = 0;
            task.Steps[stepIndex].DetailText = string.Empty;
            task.Refresh();
            task.AddLog(Localize("TaskLog.StepStart", task.Steps[stepIndex].Label));
        }

        return stepIndex;
    }

    private void CompleteStep(QueueTaskViewModel task, int stepIndex, string? detail = null)
    {
        if (stepIndex >= 0 && stepIndex < task.Steps.Count)
        {
            task.Steps[stepIndex].Status = QueueStepStatus.Done;
            task.Steps[stepIndex].Progress = 100;
            task.Steps[stepIndex].DetailText = detail ?? string.Empty;

            var label = task.Steps[stepIndex].Label;
            task.AddLog(
                string.IsNullOrEmpty(detail)
                    ? Localize("TaskLog.StepDone", label)
                    : Localize("TaskLog.StepDoneWith", label, detail),
                TaskLogLevel.Success);

            // U8：用已完成的步骤数刷新剩余时间估算
            task.UpdateEta(stepIndex + 1, task.Steps.Count);
        }

        task.Refresh();
        UpdateQueueHint();
        NotifyMini();
    }

    private void ApplyStepProgress(QueueTaskViewModel task, int stepIndex, double percent, string? detail = null)
    {
        if (stepIndex >= 0 && stepIndex < task.Steps.Count)
        {
            task.Steps[stepIndex].Progress = Math.Clamp(percent, 0, 100);
            task.Steps[stepIndex].DetailText = detail ?? string.Empty;
        }

        var total = task.Steps.Sum(step => step.Status == QueueStepStatus.Done ? 100 : step.Progress);
        task.Progress = task.Steps.Count > 0 ? Math.Round(total / task.Steps.Count) : 0;

        // U8：单步耗时很长时（转录 / 合成），按步骤内的百分比折算进度，ETA 才不会一直空着
        task.UpdateEta(stepIndex + (Math.Clamp(percent, 0, 100) / 100.0), task.Steps.Count);
        task.Refresh();

        if (IsTaskLogOpen && ReferenceEquals(LogTask, task))
        {
            OnPropertyChanged(nameof(TaskLogSubtitle));
        }

        var file = FindFile(task.FileId);
        if (file is not null)
        {
            file.Status = BatchStatus.Running;
            file.Progress = task.Progress;
        }

        NotifyMini();
        OnPropertyChanged(nameof(QueueStatsText));
    }

    private static int[] BuildPlanStepMap(QueueTaskViewModel task, MediaJobPlan plan)
    {
        var map = new int[plan.Steps.Count];

        for (var i = 0; i < plan.Steps.Count; i++)
        {
            var key = plan.Steps[i].Kind switch
            {
                MediaStepKind.VideoTranscode => "Step.VideoTranscode",
                MediaStepKind.AudioTranscode => "Step.AudioTranscode",
                MediaStepKind.ExtractAudio => "Step.ExtractAudio",
                _ => "Step.Segments"
            };

            var index = 0;
            for (var s = 0; s < task.Steps.Count; s++)
            {
                if (task.Steps[s].LabelKey == key)
                {
                    index = s;
                    break;
                }
            }

            map[i] = index;
        }

        return map;
    }

    private void ApplyJobProgress(QueueTaskViewModel task, int[] map, MediaJobProgress value)
    {
        if (map.Length == 0)
        {
            return;
        }

        var stepIndex = Math.Clamp(value.StepIndex, 0, map.Length - 1);
        var target = map[stepIndex];

        var groupTotal = map.Count(index => index == target);
        var groupDone = 0;
        for (var i = 0; i < stepIndex && i < map.Length; i++)
        {
            if (map[i] == target)
            {
                groupDone++;
            }
        }

        for (var i = 0; i < task.Steps.Count; i++)
        {
            if (i < target)
            {
                task.Steps[i].Status = QueueStepStatus.Done;
                task.Steps[i].Progress = 100;
            }
            else if (i == target)
            {
                task.Steps[i].Status = QueueStepStatus.Running;
            }
        }

        var stepPercent = groupTotal > 0
            ? (groupDone + Math.Clamp(value.StepPercent, 0, 100) / 100d) * 100 / groupTotal
            : value.StepPercent;

        task.Steps[target].Progress = Math.Clamp(stepPercent, 0, 100);
        var total = task.Steps.Sum(step => step.Status == QueueStepStatus.Done ? 100 : step.Progress);
        task.Progress = task.Steps.Count > 0 ? Math.Round(total / task.Steps.Count) : value.OverallPercent;
        task.Refresh();

        var file = FindFile(task.FileId);
        if (file is not null)
        {
            file.Status = BatchStatus.Running;
            file.Progress = task.Progress;
        }

        NotifyMini();
        OnPropertyChanged(nameof(QueueStatsText));
    }

    /// <summary>
    /// 任务被取消后的收尾。用户点名「取消当前任务」时置为 <see cref="BatchStatus.Cancelled"/>，
    /// 这样调度器不会立刻把它重新捡起来；暂停队列导致的取消仍回到排队状态。
    /// </summary>
    private void ResetTask(QueueTaskViewModel task)
    {
        var cancelled = ReferenceEquals(task, _cancelledTask);
        if (cancelled)
        {
            _cancelledTask = null;
        }

        var status = cancelled ? BatchStatus.Cancelled : BatchStatus.Pending;

        task.Status = status;
        task.Progress = 0;
        task.FinishedAt = DateTime.Now;
        task.FailureSummary = cancelled ? Localize("TaskLog.CancelledSummary") : null;
        task.AddLog(Localize("TaskLog.Canceled"), TaskLogLevel.Warn);

        foreach (var step in task.Steps)
        {
            step.Status = QueueStepStatus.Pending;
            step.Progress = 0;
        }

        var file = FindFile(task.FileId);
        if (file is not null)
        {
            file.Status = status;
            file.Progress = 0;
        }

        RefreshQueue();
    }

    private void FailTask(QueueTaskViewModel task, string detail)
    {
        task.Status = BatchStatus.Failed;
        task.FinishedAt = DateTime.Now;
        task.FailureSummary = SummarizeError(detail);
        task.AddLog(Localize("TaskLog.Failed", detail), TaskLogLevel.Error);

        foreach (var step in task.Steps.Where(s => s.Status == QueueStepStatus.Running))
        {
            step.Status = QueueStepStatus.Pending;
        }

        var file = FindFile(task.FileId);
        if (file is not null)
        {
            file.Status = BatchStatus.Failed;
        }

        // 文案是「{0} 处理失败：{1}」，只给 task.Name 会抛 FormatException，把真实失败原因整段盖掉。
        ShowFailureToast(task, Localize("Toast.TaskFailed", task.Name, task.FailureSummary), detail);
        RefreshQueue();
        NotifyGroupCounts();
        UpdateQueueHint();
    }

    private string SummarizeError(string errorTail)
    {
        var lines = errorTail
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .TakeLast(2)
            .ToArray();

        var text = string.Join(" / ", lines);
        if (text.Length == 0)
        {
            return Localize("Meta.Unknown");
        }

        return text.Length > 160 ? text[..160] : text;
    }

    private void FinishTask(QueueTaskViewModel task)
    {
        task.Status = BatchStatus.Done;
        task.Progress = 100;
        task.FinishedAt = DateTime.Now;
        task.FailureSummary = null;
        task.AddLog(Localize("TaskLog.Finished", task.DurationText), TaskLogLevel.Success);

        foreach (var step in task.Steps)
        {
            step.Status = QueueStepStatus.Done;
            step.Progress = 100;
        }

        var file = FindFile(task.FileId);
        if (file is not null)
        {
            file.Status = BatchStatus.Done;
            file.Progress = 100;
        }

        if (_queue.Count > 0 && _queue.All(q => q.Status == BatchStatus.Done))
        {
            QueueRunning = false;
        }

        RefreshQueue();
        NotifyGroupCounts();
    }

    private int EnqueueFiles(IReadOnlyList<BatchFileItemViewModel> files)
    {
        var added = 0;

        foreach (var file in files)
        {
            var existing = _queue.FirstOrDefault(q => q.FileId == file.Id);
            if (existing is null)
            {
                _queue.Add(CreateQueueTask(file));
                added++;
            }
            else if (existing.Status is BatchStatus.Done or BatchStatus.Failed)
            {
                existing.Steps.Clear();
                foreach (var step in BuildSteps(file))
                {
                    existing.Steps.Add(step);
                }

                existing.Status = BatchStatus.Pending;
                existing.Progress = 0;
                added++;
            }
            else if (existing.Status == BatchStatus.Running)
            {
                continue;
            }

            file.Status = BatchStatus.Pending;
            file.Progress = 0;
        }

        RefreshQueue();
        return added;
    }

    private QueueTaskViewModel CreateQueueTask(BatchFileItemViewModel file)
        => new(file.Id, file.Name, file.Type, BuildSteps(file), this);

    private IReadOnlyList<QueueStepViewModel> BuildSteps(BatchFileItemViewModel file)
    {
        var segmentCount = (file.Overrides.Segments ?? _groupParams[file.Type].Segments).Count;
        var steps = EnabledStepKeys(file)
            .Select(stepKey => stepKey == "Step.Segments"
                ? new QueueStepViewModel(this, stepKey, segmentCount)
                : new QueueStepViewModel(this, stepKey))
            .ToList();

        if (steps.Count == 0)
        {
            steps.Add(new QueueStepViewModel(this, "Step.None"));
        }

        return steps;
    }

    /// <summary>该文件在当前参数组下实际启用的步骤键，顺序即执行顺序。</summary>
    private IReadOnlyList<string> EnabledStepKeys(BatchFileItemViewModel file)
    {
        var group = _groupParams[file.Type];

        bool IsOn(string op) => file.Overrides.Ops.TryGetValue(op, out var value)
            ? value
            : group.Ops.GetValueOrDefault(op);

        var keys = new List<string>();
        foreach (var opKey in GetExecutionOrder(file.Type))
        {
            if (!IsOn(opKey))
            {
                continue;
            }

            var stepKey = opKey switch
            {
                "transcode" => file.Type == BatchFileType.Audio ? "Step.AudioTranscode" : "Step.VideoTranscode",
                "extractSegments" => "Step.Segments",
                "extractAudio" => "Step.ExtractAudio",
                "asr" => "Step.Asr",
                "translate" => "Step.Translate",
                "tts" => "Step.Tts",
                _ => null
            };

            if (stepKey is not null)
            {
                keys.Add(stepKey);
            }
        }

        return keys;
    }

    private bool HasEnabledStep(BatchFileItemViewModel file) => EnabledStepKeys(file).Count > 0;

    /// <summary>任务是否至少有一个真实步骤（<c>Step.None</c> 表示入队时未勾选任何操作）。</summary>
    private static bool HasRunnableSteps(QueueTaskViewModel task)
        => task.Steps.Any(step => step.LabelKey != "Step.None");

    private void ResetForRetry(QueueTaskViewModel task)
    {
        task.ClearLogs();
        task.Status = BatchStatus.Pending;
        task.Progress = 0;
        task.FailureSummary = null;

        foreach (var step in task.Steps)
        {
            step.Status = QueueStepStatus.Pending;
            step.Progress = 0;
            step.DetailText = string.Empty;
        }

        var file = FindFile(task.FileId);
        if (file is not null)
        {
            file.Status = BatchStatus.Pending;
            file.Progress = 0;
        }
    }

    /// <summary>把任务插到队首；有任务正在执行时插到它后面，避免打断当前任务。</summary>
    private void MoveToQueueFront(IReadOnlyList<QueueTaskViewModel> tasks)
    {
        if (tasks.Count == 0)
        {
            return;
        }

        var ordered = tasks
            .Distinct()
            .OrderBy(task => _queue.IndexOf(task))
            .ToList();

        var running = _queue.FirstOrDefault(q => q.Status == BatchStatus.Running);
        _queue.RemoveAll(q => ordered.Contains(q));

        var insertAt = running is null ? 0 : _queue.IndexOf(running) + 1;
        _queue.InsertRange(Math.Clamp(insertAt, 0, _queue.Count), ordered);
    }

    private void StartQueueIfIdle()
    {
        if (QueueRunning || CurrentTask is not null)
        {
            return;
        }

        var pending = _queue.Where(q => q.Status == BatchStatus.Pending && HasRunnableSteps(q)).ToList();
        if (pending.Count == 0)
        {
            return;
        }

        if (!EnsurePrerequisites(pending))
        {
            return;
        }

        QueueRunning = true;
    }

    private void OnParamsEdited()
    {
        var affected = IsFileMode && ActiveFile is not null
            ? new List<BatchFileItemViewModel> { ActiveFile }
            : _files.Where(f => f.Type == _currentType).ToList();

        SyncQueueParams(affected);

        foreach (var file in affected)
        {
            file.RefreshChips(_groupParams[file.Type]);
            file.NotifyOverridesChanged();
        }

        RefreshInspectorMarks();
        RefreshSectionSummaries();
        UpdateQueueHint();
    }

    private void RefreshSectionSummaries()
    {
        foreach (var section in Sections)
        {
            section.RefreshSummary();
        }
    }

    private void SyncQueueParams(IReadOnlyList<BatchFileItemViewModel> affected)
    {
        var synced = 0;
        var running = 0;
        var finished = 0;

        foreach (var file in affected)
        {
            var item = _queue.FirstOrDefault(q => q.FileId == file.Id);
            if (item is null)
            {
                continue;
            }

            if (item.Status == BatchStatus.Running)
            {
                running++;
            }
            else if (item.Status == BatchStatus.Pending)
            {
                item.Steps.Clear();
                foreach (var step in BuildSteps(file))
                {
                    item.Steps.Add(step);
                }

                item.Progress = 0;
                synced++;
            }
            else
            {
                finished++;
            }
        }

        if (synced == 0 && running == 0 && finished == 0)
        {
            return;
        }

        RefreshQueue();

        if (running > 0 && synced > 0)
        {
            ShowToast(Localize("Toast.ParamsSyncMixed", synced, running), ToastLevel.Warn);
        }
        else if (running > 0)
        {
            ShowToast(Localize("Toast.ParamsSyncRunning", running), ToastLevel.Warn);
        }
        else if (synced > 0)
        {
            ShowToast(Localize("Toast.ParamsSynced", synced));
        }
        else if (finished > 0)
        {
            ShowToast(Localize("Toast.ParamsUpdated"));
        }
    }

    private void RefreshInspectorMarks()
    {
        var file = IsFileMode ? ActiveFile : null;

        foreach (var section in Sections)
        {
            foreach (var field in section.Fields)
            {
                field.IsOverridden = file is not null && file.Overrides.Has(field.Key);
            }
        }

        file?.NotifyOverridesChanged();
    }

    private void BuildInspector()
    {
        var file = IsFileMode ? ActiveFile : null;
        var group = _groupParams[_currentType];

        InspectorType = _currentType;
        InspectorSubject = file?.Name ?? Localize(FileVisuals.LabelKey(_currentType));
        InspectorAccentBrush = FileVisuals.Accent(_currentType);
        InspectorDescription = file is null
            ? Localize("Inspector.SharedSummary", CountOf(_currentType))
            : Localize("Inspector.FileSummary");
        CanUseFileMode = file is not null;
        IsResetVisible = file is not null;

        var asrModelChanged = _currentType != BatchFileType.Subtitle && SyncAsrModelSelection();
        var translateModelChanged = _currentType == BatchFileType.Subtitle && SyncTranslateModelSelection();

        // 配音模型 / 音色默认值来自全局设置，首次渲染参数面板时回填到分组参数里。
        if (_currentType == BatchFileType.Subtitle)
        {
            SyncTtsModelSelection();
            SyncTtsSpeakerSelection();
        }

        Sections.Clear();

        var definitions = ParamSchema.For(_currentType).ToDictionary(section => section.OpKey);
        foreach (var opKey in GetSectionOrder(_currentType))
        {
            if (!definitions.TryGetValue(opKey, out var definition))
            {
                continue;
            }

            var isOn = file is not null && file.Overrides.Ops.TryGetValue(definition.OpKey, out var overridden)
                ? overridden
                : group.Ops.GetValueOrDefault(definition.OpKey);

            var section = new ParamSectionViewModel(this, definition, isOn,
                _currentType != BatchFileType.Subtitle, IsSectionExpanded(definition.OpKey));

            var nativePunctuation = AsrModelCatalog.SupportsNativePunctuation(EffectiveValue("asrModel"));
            var punctuationWrite = EffectivePunctuationWrite(nativePunctuation);

            var fields = definition.Fields.AsEnumerable();
            if (definition.OpKey == MediaParameterValues.OpAsr)
            {
                fields = new[] { CreateAsrModelField() }.Concat(fields);

                if (nativePunctuation)
                {
                    fields = fields.Concat(ParamSchema.NativePunctuationFields);
                }
                else if (IsPunctuationAvailable)
                {
                    fields = fields.Concat(ParamSchema.PunctuationFields);
                }
            }
            else if (definition.OpKey == MediaParameterValues.OpTranslate)
            {
                // 面板里只有处理模型；目标语言由参数节提供，提示词不再单独维护。
                fields = new[] { CreateTranslateModelField() }.Concat(fields);
            }
            else if (definition.OpKey == MediaParameterValues.OpTts)
            {
                // 配音模型与内置音色都在参数面板里选；值写回全局设置，供引擎服务使用。
                // CustomVoice 之外的后端不使用内置音色，因此音色只在对应模型下出现。
                fields = new[] { CreateTtsModelField() }
                    .Concat(IsTtsSpeakerMode ? new[] { CreateTtsSpeakerField() } : [])
                    .Concat(fields);
            }

            foreach (var field in fields)
            {
                var isOverridden = file is not null && file.Overrides.Has(field.Key);
                var fieldValue = field.Key switch
                {
                    "punctWrite" => punctuationWrite,
                    // 旧版本的目标语言存的是「简体中文 / 日本語」这类标签，渲染前归一成语言编码。
                    "translateTarget" => TargetLanguages.NormalizeCode(EffectiveValue(field.Key)),
                    _ => EffectiveValue(field.Key)
                };
                var label = field.LabelText ?? Localize(field.LabelKey);

                ParamFieldViewModel fieldModel = field.Kind switch
                {
                    ParamFieldKind.Select => CreateSelectField(field, isOverridden, fieldValue),
                    ParamFieldKind.AutoComplete => CreateSearchField(field, isOverridden, fieldValue),
                    ParamFieldKind.Range => new RangeFieldViewModel(this, field.Key, label,
                        isOverridden, field.Minimum, field.Maximum, EffectiveRange(field.Key)),
                    ParamFieldKind.Toggle => new ToggleFieldViewModel(this, field.Key, label,
                        isOverridden, string.Equals(fieldValue, "true", StringComparison.OrdinalIgnoreCase))
                    {
                        Hint = field.HintKey is null ? null : Localize(field.HintKey)
                    },
                    ParamFieldKind.Note => new NoteFieldViewModel(this, field.Key, label,
                        isOverridden),
                    ParamFieldKind.Text => new PathFieldViewModel(this, field.Key, label,
                        isOverridden, fieldValue, field.Key == "subtitleFile" ? PickSubtitleFileAsync : null,
                        field.IsMultiline)
                    {
                        Hint = field.HintKey is null ? null : Localize(field.HintKey)
                    },

                    _ => new SegmentsFieldViewModel(this, field.Key, label,
                        isOverridden, EffectiveSegments(file))
                };

                section.Fields.Add(fieldModel);
            }

            ApplySubtitleFieldVisibility(section);
            section.RefreshSummary();
            Sections.Add(section);
        }

        if (asrModelChanged || translateModelChanged)
        {
            OnParamsEdited();
        }
        else
        {
            UpdateQueueHint();
        }
    }

    /// <summary>下拉字段：模型下拉用动态提示，其余字段优先用 schema 声明的静态提示文案。</summary>
    private SelectFieldViewModel CreateSelectField(ParamFieldDef field, bool isOverridden, string value)
    {
        var options = field.Options;
        var selected = value;
        string? note = null;

        if (field.Key == "vcodec")
        {
            (options, selected, note) = ResolveVideoEncoderChoice(field.Options, value);
        }

        var model = new SelectFieldViewModel(this, field.Key, Localize(field.LabelKey), isOverridden,
            options, selected, field.Key == "asrModel" ? GetAsrModelHint : null,
            field.Key switch
            {
                "alignMode" => GetAlignModeWarning,
                "vcodec" => GetVideoEncoderWarning,
                _ => (Func<string, string?>?)null
            }, OptionHintFor(field.Key));

        if (note is not null)
        {
            model.Hint = note;
        }
        else if (field.Key == "vcodec")
        {
            // 说明「为什么只有这几项」：下拉里少了 NVENC 时，用户至少知道是探测结果，而不是功能丢了。
            model.Hint = GetVideoEncoderSummary() ?? model.Hint;
        }
        else if (field.HintKey is not null && field.Key != "asrModel")
        {
            model.Hint = Localize(field.HintKey);
        }

        return model;
    }

    /// <summary>
    /// 可搜索下拉字段：选项在这里动态生成（目标语言来自 <see cref="TargetLanguages"/>），
    /// 避免把 102 项写死在参数表里。
    /// </summary>
    private SearchFieldViewModel CreateSearchField(ParamFieldDef field, bool isOverridden, string value)
    {
        var options = TargetLanguages.All
            .Select(language => new ParamOption(language.Code, language.Display))
            .ToList();

        var model = new SearchFieldViewModel(this, field.Key, Localize(field.LabelKey), isOverridden,
            options, value);

        if (field.HintKey is not null)
        {
            model.Hint = Localize(field.HintKey);
        }

        return model;
    }

    /// <summary>
    /// 视频编码下拉只留本机真正能用的硬件编码：探测没跑完时先按全量显示，
    /// 结果回来后重建；原来选中的硬件若不可用，落到本机最优的 H.264 编码（没有硬件就是 libx264）。
    /// 这里改的是「选项与默认值」，不是运行期回退——任务执行时再遇到不支持的编码器会直接报错。
    /// </summary>
    private (IReadOnlyList<ParamOption> Options, string Value, string? Note) ResolveVideoEncoderChoice(
        IReadOnlyList<ParamOption> options, string value)
    {
        if (_supportedVideoEncoders is not { } supported)
        {
            return (options, value, null);
        }

        var filtered = VideoEncoderChoices.Filter(options, supported);
        if (ReferenceEquals(filtered, options))
        {
            return (options, value, null);
        }

        var encoder = MediaParameterValues.ParseEncoder(value);
        if (VideoEncoderChoices.IsAvailable(encoder, supported))
        {
            return (filtered, value, null);
        }

        var fallback = VideoEncoderChoices.Preferred(supported);
        SetParamValue("vcodec", MediaParameterValues.FormatEncoder(fallback));

        // 选项里的第一项就是 schema 默认值：用户没选过、只是默认落在不支持的硬件上，静默收敛到本机可用项即可，
        // 否则每次在没有 NVENC 的机器上打开都会弹一条「不支持」的提示，属于噪音。
        var note = options.Count > 0 && options[0].Value == value
            ? null
            : Localize("Param.VideoCodecUnsupported",
                VideoEncoders.HardwareName(encoder) ?? value,
                Localize(VideoEncoderChoices.LabelKey(fallback)));

        return (filtered, MediaParameterValues.FormatEncoder(fallback), note);
    }

    /// <summary>把「本机探测到哪些硬件编码」写在参数提示里；探测没完成或没有硬件时各给一句话。</summary>
    private string? GetVideoEncoderSummary()
    {
        if (_supportedVideoEncoders is not { } supported)
        {
            return null;
        }

        if (supported.Count == 0)
        {
            return Localize("Param.VideoCodecNoHardware");
        }

        var names = VideoEncoders.PlatformCandidates()
            .Where(supported.Contains)
            .Select(encoder => Localize(VideoEncoderChoices.LabelKey(encoder)))
            .ToArray();

        return names.Length == 0 ? Localize("Param.VideoCodecNoHardware") : Localize("Param.VideoCodecDetected", string.Join(" / ", names));
    }

    /// <summary>兜底提示：理论上选项里已经筛掉了不可用项，这里防的是旧配置 / 外部写入的值。</summary>
    private string? GetVideoEncoderWarning(string value)
    {
        if (_supportedVideoEncoders is not { } supported)
        {
            return null;
        }

        var encoder = MediaParameterValues.ParseEncoder(value);
        return VideoEncoderChoices.IsAvailable(encoder, supported)
            ? null
            : Localize("Param.VideoCodecUnavailable", VideoEncoders.HardwareName(encoder) ?? value);
    }

    /// <summary>
    /// T10：ffmpeg 缺失时，「字幕驱动 / 混合」都无法按槽位变速，会静默退化成音频驱动回写时间轴。
    /// 这里在字段下方常驻标注，避免用户以为拿到的是所选模式的时间轴。
    /// </summary>
    private string? GetAlignModeWarning(string alignMode)
        => _ffmpegStatus == FfmpegStatus.NotFound
           && !string.Equals(alignMode, MediaParameterValues.TtsAlignAudio, StringComparison.Ordinal)
            ? Localize("Param.AlignModeNoFfmpeg")
            : null;

    /// <summary>
    /// 模型类下拉的选项注解：ASR / TTS 直接列清单里声明的支持语言，音色给推荐语言。
    /// 注解是「有空间就显示在下拉项后面、放不下就看悬停」的短文案，长句说明仍走字段级 Hint。
    /// </summary>
    private Func<string, (string? Hint, string? ToolTip)>? OptionHintFor(string key)
    {
        if (key is "asrModel" or "ttsModel")
        {
            return GetModelLanguageHint;
        }

        if (key == "ttsSpeaker")
        {
            return GetTtsSpeakerHint;
        }

        return null;
    }

    /// <summary>
    /// 把 models.json 的语言代码翻成短名（中 / 英 / 日 …）；未知代码直接略过。
    /// 返回「行内注解 + 悬停全量」：语言超过三种时行内只留前三项，完整表放进悬停提示。
    /// </summary>
    private (string? Hint, string? ToolTip) GetModelLanguageHint(string modelId)
    {
        var descriptor = ModelCatalog.Find(modelId);
        if (descriptor is null || descriptor.Languages.Count == 0)
        {
            return (null, null);
        }

        var names = descriptor.Languages
            .Select(code => Localize($"Lang.{code}"))
            .Where(name => !string.IsNullOrWhiteSpace(name)
                           && !name.StartsWith("Lang.", StringComparison.Ordinal))
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        if (names.Length == 0)
        {
            return (null, null);
        }

        var full = string.Join(" / ", names);
        var inline = names.Length <= 3 ? full : string.Join(" / ", names.Take(3)) + "…";
        return (inline, full);
    }

    /// <summary>
    /// 内置音色的推荐语言与性别（与上游 Qwen3-TTS CustomVoice 音色表一致）：
    /// 中文 serena / vivian / uncle_fu / dylan（北京）/ eric（四川），英文 ryan / aiden，
    /// 日语 ono_anna，韩语 sohee；其中 vivian / serena / ono_anna / sohee 为女声，其余为男声。
    /// </summary>
    private (string? Hint, string? ToolTip) GetTtsSpeakerHint(string speaker)
    {
        var (language, female) = speaker.ToLowerInvariant() switch
        {
            "ryan" or "aiden" => ("en", false),
            "ono_anna" => ("ja", true),
            "sohee" => ("ko", true),
            "serena" or "vivian" => ("zh", true),
            "uncle_fu" or "dylan" or "eric" => ("zh", false),
            _ => (string.Empty, false)
        };

        if (language.Length == 0)
        {
            return (null, null);
        }

        var languageName = Localize($"Lang.{language}");
        if (languageName.StartsWith("Lang.", StringComparison.Ordinal))
        {
            return (null, null);
        }

        var genderName = Localize(female ? "Param.SpeakerFemale" : "Param.SpeakerMale");
        var text = Localize("Param.SpeakerHint", languageName, genderName);
        return (text, text);
    }

    private ParamFieldDef CreateAsrModelField()
        => new("asrModel", "Param.AsrModel", ParamFieldKind.Select, GetInstalledAsrModelOptions());

    /// <summary>配音模型下拉：数据源与首选项一致（清单里已安装的 kind=tts 条目）。</summary>
    private ParamFieldDef CreateTtsModelField()
    {
        IReadOnlyList<ParamOption> options = TtsModelLocator
            .ScanInstalled(_modelInstaller)
            .Select(model => new ParamOption(model.Id, model.DisplayName))
            .ToList();

        if (options.Count == 0)
        {
            options = new[] { new ParamOption(string.Empty, "Param.TtsModelNone") };
        }

        return new("ttsModel", "Param.TtsModel", ParamFieldKind.Select, options);
    }

    /// <summary>内置音色下拉：CustomVoice 系列才有意义，值写回全局 TtsSpeaker。</summary>
    private ParamFieldDef CreateTtsSpeakerField()
    {
        var options = TtsModelLocator.BuiltInSpeakers
            .Select(speaker => new ParamOption(speaker, speaker))
            .ToList();

        return new("ttsSpeaker", "Param.TtsSpeaker", ParamFieldKind.Select, options);
    }

    /// <summary>参数面板首次渲染时，把全局设置里的音色回填成当前选中值。</summary>
    private bool SyncTtsSpeakerSelection()
    {
        if (_currentType != BatchFileType.Subtitle || !IsTtsSpeakerMode)
        {
            return false;
        }

        var options = TtsModelLocator.BuiltInSpeakers;
        if (options.Count == 0)
        {
            return false;
        }

        var fallback = NormalizeReferenceText(_settings.Current.TtsSpeaker) ?? TtsModelLocator.DefaultSpeaker;
        var current = EffectiveValue("ttsSpeaker");
        var target = options.FirstOrDefault(speaker => string.Equals(speaker, current, StringComparison.OrdinalIgnoreCase))
                     ?? options.FirstOrDefault(speaker => string.Equals(speaker, fallback, StringComparison.OrdinalIgnoreCase))
                     ?? options[0];

        if (string.Equals(current, target, StringComparison.Ordinal))
        {
            return false;
        }

        if (IsFileMode && ActiveFile is not null && ActiveFile.Overrides.Has("ttsSpeaker"))
        {
            ActiveFile.Overrides.Values["ttsSpeaker"] = target;
        }
        else
        {
            _groupParams[_currentType].Values["ttsSpeaker"] = target;
        }

        return true;
    }

    /// <summary>参数面板首次出现在配音分组时，把全局设置里的模型回填成当前选中值。</summary>
    private bool SyncTtsModelSelection()
    {
        if (_currentType != BatchFileType.Subtitle)
        {
            return false;
        }

        var options = TtsModelLocator
            .ScanInstalled(_modelInstaller)
            .Select(model => new ParamOption(model.Id, model.DisplayName))
            .ToList();

        if (options.Count == 0)
        {
            return false;
        }

        var current = EffectiveValue("ttsModel");
        var target = options.FirstOrDefault(option =>
                         string.Equals(option.Value, current, StringComparison.Ordinal))
                     ?? options.FirstOrDefault(option =>
                         string.Equals(option.Value, _settings.Current.TtsModelId, StringComparison.Ordinal))
                     ?? options[0];

        if (string.Equals(current, target.Value, StringComparison.Ordinal))
        {
            return false;
        }

        if (IsFileMode && ActiveFile is not null && ActiveFile.Overrides.Has("ttsModel"))
        {
            ActiveFile.Overrides.Values["ttsModel"] = target.Value;
        }
        else
        {
            _groupParams[_currentType].Values["ttsModel"] = target.Value;
        }

        return true;
    }

    private ParamFieldDef CreateTranslateModelField()
    {
        IReadOnlyList<ParamOption> options = GetTranslateModelOptions();
        if (options.Count == 0)
        {
            // 没有模型时下拉里只有一句「未安装」，再补一句提示说明去哪装。
            return new ParamFieldDef("translateModel", "Param.ProcessingModel", ParamFieldKind.Select,
                new[] { new ParamOption(string.Empty, "Param.ProcessingModelNone") },
                hintKey: "Param.TranslateModelHintNone");
        }

        if (options.Count == 1)
        {
            // 只装了一个模型时下拉没有可选内容，硬渲染反而让人以为点不开；直接显示模型名。
            return new ParamFieldDef("translateModel", "Param.ProcessingModel", ParamFieldKind.Note)
            {
                LabelText = Localize("Param.ProcessingModelSingle", options[0].LabelKey)
            };
        }

        return new ParamFieldDef("translateModel", "Param.ProcessingModel", ParamFieldKind.Select, options);
    }

    /// <summary>
    /// 「处理模型」下拉：已安装的本地翻译模型，取值统一用 <c>local:</c> 前缀，
    /// 由 <see cref="LlmClientRouter"/> 分派到本机 llama-server。
    /// </summary>
    private IReadOnlyList<ParamOption> GetTranslateModelOptions()
    {
        var options = new List<ParamOption>();
        foreach (var local in LocalTranslateModelLocator.ScanInstalled(_modelInstaller))
        {
            options.Add(new ParamOption(
                LlmClientRouter.ToLocalProfileId(local.Id),
                $"{local.Name} · {Localize("Param.ProcessingModelLocal")}"));
        }

        return options;
    }

    private bool SyncTranslateModelSelection()
    {
        if (_currentType != BatchFileType.Subtitle)
        {
            return false;
        }

        var options = GetTranslateModelOptions();
        if (options.Count == 0)
        {
            return false;
        }

        var current = EffectiveValue("translateModel");
        var target = options.FirstOrDefault(option =>
                         string.Equals(option.Value, current, StringComparison.Ordinal))
                     ?? options[0];

        if (string.Equals(current, target.Value, StringComparison.Ordinal))
        {
            return false;
        }

        if (IsFileMode && ActiveFile is not null && ActiveFile.Overrides.Has("translateModel"))
        {
            ActiveFile.Overrides.Values["translateModel"] = target.Value;
        }
        else
        {
            _groupParams[_currentType].Values["translateModel"] = target.Value;
        }

        return true;
    }

    private string GetAsrModelHint(string modelId)
    {
        if (GetInstalledAsrModelOptions().Count == 0)
        {
            return Localize("Param.AsrModelHintNone");
        }

        if (AsrModelCatalog.IsCrispAsr(modelId))
        {
            return Localize("Param.AsrModelHintCrispAsr");
        }

        return Localize(AsrModelCatalog.IsParakeet(modelId)
            ? "Param.AsrModelHintParakeet"
            : "Param.AsrModelHintSenseVoice");
    }

    private IReadOnlyList<ParamOption> GetInstalledAsrModelOptions()
    {
        var options = new List<ParamOption>();
        foreach (var modelId in AsrModelCatalog.SupportedModelIds)
        {
            var model = ModelCatalog.Find(modelId);
            if (model is null || model.Kind != ModelKind.Asr || !_modelInstaller.IsInstalled(model))
            {
                continue;
            }

            // 清单名已经包含型号与量化信息（如 Qwen3-ASR 0.6B Q4_K），直接作为展示名。
            options.Add(new ParamOption(modelId, model.Name));
        }

        return options;
    }

    /// <summary>已安装的强制对齐器；只有 Qwen3-ASR 系后端才使用，缺省不影响识别。</summary>
    private string? ResolveForcedAligner(string modelId)
    {
        if (!modelId.StartsWith("qwen3-asr", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var descriptor = ModelCatalog.Find(AsrModelCatalog.Qwen3ForcedAligner);
        if (descriptor is null || !_modelInstaller.IsInstalled(descriptor))
        {
            return null;
        }

        return CrispAsrTranscriber.ResolveModelFile(_modelInstaller.GetModelPath(descriptor));
    }

    private bool SyncAsrModelSelection()
    {
        if (_currentType == BatchFileType.Subtitle)
        {
            return false;
        }

        var options = GetInstalledAsrModelOptions();
        if (options.Count == 0)
        {
            return false;
        }

        var current = EffectiveValue("asrModel");
        var normalized = AsrModelCatalog.NormalizeModelId(current);
        var target = options.FirstOrDefault(option =>
                         string.Equals(option.Value, normalized, StringComparison.Ordinal))
                     ?? options[0];

        if (string.Equals(current, target.Value, StringComparison.Ordinal))
        {
            return false;
        }

        SetParamValue("asrModel", target.Value);
        return true;
    }

    private string EffectiveValue(string key)
    {
        var file = IsFileMode ? ActiveFile : null;
        if (file is not null && file.Overrides.Values.TryGetValue(key, out var value))
        {
            return value;
        }

        return _groupParams[_currentType].Values.GetValueOrDefault(key, string.Empty);
    }

    private string EffectivePunctuationWrite(bool nativePunctuation)
    {
        var value = EffectiveValue("punctWrite");
        if (!string.IsNullOrWhiteSpace(value))
        {
            return value;
        }

        return nativePunctuation ? "true" : "false";
    }

    private double EffectiveRange(string key)
    {
        var raw = EffectiveValue(key);
        return double.TryParse(raw, NumberStyles.Any, CultureInfo.InvariantCulture, out var value) ? value : 100;
    }

    private List<SegmentRange> EffectiveSegments(BatchFileItemViewModel? file)
    {
        var source = file?.Overrides.Segments ?? _groupParams[_currentType].Segments;
        return source.Select(s => s.Clone()).ToList();
    }

    private void RebuildGroups()
    {
        Groups.Clear();

        var types = Filter switch
        {
            "video" => new[] { BatchFileType.Video },
            "audio" => new[] { BatchFileType.Audio },
            "subtitle" => new[] { BatchFileType.Subtitle },
            _ => new[] { BatchFileType.Video, BatchFileType.Audio, BatchFileType.Subtitle }
        };

        foreach (var type in types)
        {
            var files = _files.Where(f => f.Type == type).ToList();
            if (files.Count == 0)
            {
                continue;
            }

            var group = new FileGroupViewModel(this, type, files);
            group.SyncSelection(ActiveFile is not null && ActiveFile.Type == type ? ActiveFile : null);
            Groups.Add(group);
        }

        OnPropertyChanged(nameof(ShowFilterEmptyState));
    }

    private void NotifyGroupCounts()
    {
        foreach (var group in Groups)
        {
            group.NotifyCounts();
        }
    }

    private void SyncSelection(BatchFileItemViewModel? file)
    {
        _syncingSelection = true;
        foreach (var group in Groups)
        {
            group.SyncSelection(file is not null && group.Files.Contains(file) ? file : null);
        }

        _syncingSelection = false;
    }

    private void UpdateActiveRows()
    {
        foreach (var file in _files)
        {
            file.IsActive = ReferenceEquals(file, ActiveFile);
        }
    }

    private void RefreshQueue()
    {
        QueueTasks.Clear();

        for (var i = 0; i < _queue.Count; i++)
        {
            _queue[i].Index = i + 1;
            _queue[i].Refresh();
            QueueTasks.Add(_queue[i]);
        }

        RefreshQueueRows();
        NowTask = CurrentTask;
        NowEmptyText = BuildNowEmptyText();
        OnPropertyChanged(nameof(QueueStatsText));
        OnPropertyChanged(nameof(QueueStatusText));
        OnPropertyChanged(nameof(NowTagText));
        OnPropertyChanged(nameof(QueuePauseText));
        OnPropertyChanged(nameof(CanToggleQueue));
        OnPropertyChanged(nameof(HasRetryableTasks));
        OnPropertyChanged(nameof(CanCancelCurrentTask));
        NotifyMini();
        UpdateQueueHint();
    }

    private void RefreshQueueRows()
    {
        for (var i = 0; i < _queue.Count; i++)
        {
            var task = _queue[i];
            task.Index = i + 1;

            task.Refresh();
        }

        OnPropertyChanged(nameof(QueueStatsText));
        OnPropertyChanged(nameof(QueueStatusText));
        OnPropertyChanged(nameof(NowTagText));
        OnPropertyChanged(nameof(CanToggleQueue));
        OnPropertyChanged(nameof(QueuePauseText));
        OnPropertyChanged(nameof(HasRetryableTasks));
        OnPropertyChanged(nameof(CanCancelCurrentTask));
    }

    private string BuildNowEmptyText()
    {
        if (_queue.Count == 0)
        {
            return Localize("Status.QueueEmptyHint");
        }

        if (QueueAllDone)
        {
            return Localize("Status.AllDone");
        }

        if (!_queue.Any(q => q.Status is BatchStatus.Pending or BatchStatus.Running))
        {
            return Localize("Status.NeedsRetry");
        }

        return QueueRunning ? Localize("Status.Scheduling") : Localize("Status.ReadyWait");
    }

    private void UpdateQueueHint()
    {
        var affected = IsFileMode && ActiveFile is not null
            ? new List<BatchFileItemViewModel> { ActiveFile }
            : _files.Where(f => f.Type == _currentType).ToList();

        var related = affected
            .Select(file => _queue.FirstOrDefault(q => q.FileId == file.Id))
            .Where(q => q is not null)
            .Cast<QueueTaskViewModel>()
            .ToList();

        if (related.Count == 0)
        {
            HasQueueHint = false;
            QueueHintText = string.Empty;
            return;
        }

        var running = related.Count(q => q.Status == BatchStatus.Running);
        var pending = related.Count(q => q.Status == BatchStatus.Pending);
        var finished = related.Count(q =>
            q.Status is BatchStatus.Done or BatchStatus.Failed or BatchStatus.Cancelled);

        if (running > 0)
        {
            IsQueueHintWarn = true;
            QueueHintText = Localize("Queue.Hint.Running", running);
        }
        else if (pending > 0)
        {
            IsQueueHintWarn = false;
            QueueHintText = Localize("Queue.Hint.Pending", pending);
        }
        else if (finished > 0)
        {
            IsQueueHintWarn = true;
            QueueHintText = Localize("Queue.Hint.Finished", finished);
        }
        else
        {
            HasQueueHint = false;
            QueueHintText = string.Empty;
            return;
        }

        HasQueueHint = true;
    }

    private void NotifyMini()
    {
        OnPropertyChanged(nameof(MiniName));
        OnPropertyChanged(nameof(MiniStep));
        OnPropertyChanged(nameof(MiniProgress));
        OnPropertyChanged(nameof(MiniPct));
        OnPropertyChanged(nameof(MiniQueueText));
        OnPropertyChanged(nameof(MiniDotBrush));
        OnPropertyChanged(nameof(IsMiniEmpty));
        OnPropertyChanged(nameof(IsMiniRunning));
        OnPropertyChanged(nameof(IsMiniPaused));
        OnPropertyChanged(nameof(IsMiniIdle));
        OnPropertyChanged(nameof(CanToggleQueue));
        OnPropertyChanged(nameof(QueuePauseText));
    }

    private void NotifyCounts()
    {
        OnPropertyChanged(nameof(AllCountText));
        OnPropertyChanged(nameof(VideoCountText));
        OnPropertyChanged(nameof(AudioCountText));
        OnPropertyChanged(nameof(SubtitleCountText));
        OnPropertyChanged(nameof(ProjectSummary));
        OnPropertyChanged(nameof(IsFilesEmpty));
        OnPropertyChanged(nameof(ShowEmptyState));
    }

    private void RefreshSelectionCounts()
    {
        SelectedCount = _files.Count(f => f.IsChecked);
        OnPropertyChanged(nameof(IsAllChecked));
    }

    private List<BatchFileItemViewModel> VisibleFiles()
        => Filter switch
        {
            "video" => _files.Where(f => f.Type == BatchFileType.Video).ToList(),
            "audio" => _files.Where(f => f.Type == BatchFileType.Audio).ToList(),
            "subtitle" => _files.Where(f => f.Type == BatchFileType.Subtitle).ToList(),
            _ => _files.ToList()
        };

    private BatchFileItemViewModel? FindFile(string id) => _files.FirstOrDefault(f => f.Id == id);

    private int CountOf(BatchFileType type) => _files.Count(f => f.Type == type);

    private static BatchFileType ParseType(string? key) => key switch
    {
        "audio" => BatchFileType.Audio,
        "subtitle" => BatchFileType.Subtitle,
        _ => BatchFileType.Video
    };

    private void ShowToast(string message) => ShowToast(message, ToastLevel.Success);

    /// <summary>
    /// 推入一条提示（U7）：同文案同级别合并计数，最多同时显示 <see cref="MaxToasts"/> 条，
    /// 超出时先挤掉最旧的临时提示，常驻提示（失败）保留。
    /// </summary>
    private ToastViewModel ShowToast(string message, ToastLevel level, string? detail = null,
        bool persistent = false, TimeSpan? lifetime = null)
    {
        var existing = Toasts.FirstOrDefault(toast =>
            toast.Level == level && string.Equals(toast.Message, message, StringComparison.Ordinal));

        if (existing is not null)
        {
            existing.Count++;
            RescheduleToast(existing, persistent || existing.IsPersistent, lifetime);
            return existing;
        }

        var toast = new ToastViewModel(message, level, persistent, detail, DismissToast);
        Toasts.Add(toast);

        while (Toasts.Count > MaxToasts)
        {
            var victim = Toasts.FirstOrDefault(candidate => !candidate.IsPersistent) ?? Toasts[0];
            DismissToast(victim);
        }

        RescheduleToast(toast, persistent, lifetime);
        return toast;
    }

    /// <summary>失败提示：常驻，并给出「重试」「打开日志」两个下一步动作（U6）。</summary>
    private void ShowFailureToast(QueueTaskViewModel task, string summary, string detail)
    {
        var toast = ShowToast(summary, ToastLevel.Error, detail, persistent: true);

        toast.PrimaryActionText = Localize("Toast.Action.Retry");
        toast.PrimaryActionCommand = new AsyncRelayCommand(() =>
        {
            DismissToast(toast);
            RetryTask(task);

            // 重试只是重排队首；队列没在跑时顺手启动，避免点了「重试」却什么都不发生。
            if (!QueueRunning && CanToggleQueue && ToggleQueueCommand.CanExecute(null))
            {
                ToggleQueueCommand.Execute(null);
            }

            return Task.CompletedTask;
        });

        toast.SecondaryActionText = Localize("Toast.Action.OpenLog");
        toast.SecondaryActionCommand = new RelayCommand(() =>
        {
            DismissToast(toast);
            OpenTaskLog(task);
        });
    }

    private void RescheduleToast(ToastViewModel toast, bool persistent, TimeSpan? lifetime = null)
    {
        if (_toastTimers.Remove(toast, out var previous))
        {
            previous.Cancel();
            previous.Dispose();
        }

        if (persistent)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _toastTimers[toast] = cts;
        _ = ExpireToastAsync(toast, cts, lifetime ?? ToastLifetime);
    }

    private async Task ExpireToastAsync(ToastViewModel toast, CancellationTokenSource cts, TimeSpan lifetime)
    {
        try
        {
            await Task.Delay(lifetime, cts.Token).ConfigureAwait(false);
            _dispatcher.Post(() => DismissToast(toast));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void DismissToast(ToastViewModel toast)
    {
        if (_toastTimers.Remove(toast, out var cts))
        {
            cts.Cancel();
            cts.Dispose();
        }

        Toasts.Remove(toast);
    }

    /// <summary>Esc / 关闭浮层时清掉会自动消失的提示，常驻的失败提示留给用户自己处理。</summary>
    private void DismissTransientToasts()
    {
        foreach (var toast in Toasts.Where(candidate => !candidate.IsPersistent).ToList())
        {
            DismissToast(toast);
        }
    }

    // ==================== U1 / U3：支持格式说明 ====================

    /// <summary>空状态与拖拽遮罩共用的「支持哪些格式」（U1 / U3）。</summary>
    public string SupportedFormatsText => Localize("Drop.SupportedFormats",
        FormatExtensions(BatchFileTypes.VideoExtensionsOrdered),
        FormatExtensions(BatchFileTypes.AudioExtensionsOrdered),
        FormatExtensions(BatchFileTypes.SubtitleExtensionsOrdered));

    /// <summary>空状态格式表（U33）：三行拆开，便于「标签 + 码位」两列对齐。标签走 XAML 的 L.Drop.Label.*。</summary>
    public string VideoFormatsText => FormatExtensions(BatchFileTypes.VideoExtensionsOrdered);

    /// <inheritdoc cref="VideoFormatsText" />
    public string AudioFormatsText => FormatExtensions(BatchFileTypes.AudioExtensionsOrdered);

    /// <inheritdoc cref="VideoFormatsText" />
    public string SubtitleFormatsText => FormatExtensions(BatchFileTypes.SubtitleExtensionsOrdered);

    private static string FormatExtensions(IReadOnlyList<string> extensions)
        => string.Join(" ", extensions.Select(extension => extension.TrimStart('.', '*').ToUpperInvariant()));

    // ==================== U2：首次关闭到托盘的说明 ====================

    /// <summary>用户确认「知道了」：之后窗口直接收进托盘。</summary>
    public event EventHandler? TrayHintHideRequested;

    /// <summary>用户在说明里选择「直接退出」。</summary>
    public event EventHandler? TrayHintExitRequested;

    /// <summary>快捷键 Ctrl+Q 请求退出应用。</summary>
    public event EventHandler? ExitRequested;

    public string TrayHintTitle => Localize("Tray.Hint.Title");

    public string TrayHintText => Localize("Tray.Hint.Text");

    public string TrayHintHideText => Localize("Tray.Hint.Hide");

    public string TrayHintExitText => Localize("Tray.Hint.Exit");

    /// <summary>
    /// 关闭窗口时由 View 调用（U2）：首次返回 false 并把「收进托盘」讲清楚，
    /// 之后返回 true 表示可以按原逻辑直接隐藏。
    /// </summary>
    public bool RequestTrayClose()
    {
        if (_settings.Current.TrayHintShown)
        {
            return true;
        }

        IsTrayHintVisible = true;
        return false;
    }

    [RelayCommand]
    private void ConfirmTrayHint()
    {
        RememberTrayHint();
        IsTrayHintVisible = false;
        TrayHintHideRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ExitFromTrayHint()
    {
        RememberTrayHint();
        IsTrayHintVisible = false;
        TrayHintExitRequested?.Invoke(this, EventArgs.Empty);
    }

    private void RememberTrayHint()
    {
        if (_settings.Current.TrayHintShown)
        {
            return;
        }

        _settings.Current.TrayHintShown = true;
        _settings.Save();
    }

    // ==================== 任务预检：运行时与模型 ====================

    /// <summary>预检发现缺失的运行时与模型；非空时阻止队列开始。</summary>
    public ObservableCollection<PrerequisiteItemViewModel> MissingPrerequisites { get; } = new();

    [ObservableProperty]
    private bool _isPrerequisiteVisible;

    public string PrerequisiteTitle => Localize("Preflight.Title");

    public string PrerequisiteText => Localize("Preflight.Text");

    [RelayCommand]
    private void ClosePrerequisites() => IsPrerequisiteVisible = false;

    [RelayCommand]
    private void OpenPrerequisiteModels()
    {
        IsPrerequisiteVisible = false;
        OpenModelsPage();
    }

    /// <summary>任务开始前检查运行时与模型；缺失时展示下载入口并返回 false。</summary>
    private bool EnsurePrerequisites(IReadOnlyList<QueueTaskViewModel> pending)
    {
        var missing = CollectMissingPrerequisites(pending);
        if (missing.Count == 0)
        {
            return true;
        }

        MissingPrerequisites.Clear();
        foreach (var item in missing)
        {
            MissingPrerequisites.Add(item);
        }

        IsPrerequisiteVisible = true;
        return false;
    }

    private List<PrerequisiteItemViewModel> CollectMissingPrerequisites(IEnumerable<QueueTaskViewModel> tasks)
    {
        var missing = new List<PrerequisiteItemViewModel>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string key, string title, string kind, string? url, string? detail = null)
        {
            if (!seen.Add(key))
            {
                return;
            }

            missing.Add(new PrerequisiteItemViewModel(
                title,
                string.IsNullOrWhiteSpace(detail) ? kind : $"{kind} · {detail}",
                url,
                url is null ? null : new RelayCommand(() => OpenExternalLink(url))));
        }

        void AddEngine(string? engineId)
        {
            var spec = EngineSpecs.Resolve(engineId);
            if (_engines.Locator(spec).Resolve(null) is not null)
            {
                return;
            }

            Add($"engine:{spec.Id}", spec.DisplayName, Localize("Preflight.Engine"), EngineDownloadUrl(spec));
        }

        void AddModel(string key, ModelDescriptor? descriptor, string fallbackTitle)
        {
            if (descriptor is null)
            {
                Add(key, fallbackTitle, Localize("Preflight.Model"), _edition.Links.ModelPackages);
                return;
            }

            if (_modelInstaller.IsInstalled(descriptor))
            {
                return;
            }

            Add(key, descriptor.Name, Localize("Preflight.Model"), descriptor.DownloadUrls.FirstOrDefault());
        }

        foreach (var task in tasks)
        {
            if (task.Merge is not null)
            {
                continue;
            }

            var file = FindFile(task.FileId);
            if (file?.SourcePath is not { Length: > 0 })
            {
                continue;
            }

            var group = _groupParams[file.Type];

            if (MediaParameterResolver.IsEnabled(group, file.Overrides, MediaParameterValues.OpAsr))
            {
                var asr = MediaParameterResolver.ResolveAsr(group, file.Overrides);
                var descriptor = ModelCatalog.Find(asr.ModelId);
                if (descriptor is not { Kind: ModelKind.Asr })
                {
                    Add($"model:{asr.ModelId}", asr.ModelId, Localize("Preflight.Model"),
                        _edition.Links.ModelPackages);
                }
                else
                {
                    var usable = _modelInstaller.IsInstalled(descriptor)
                                 && _transcription.IsModelAvailable(_modelInstaller.GetModelPath(descriptor));
                    if (!usable)
                    {
                        AddModel($"model:{descriptor.Id}", descriptor, descriptor.Name);
                    }

                    AddEngine(descriptor.EngineId);
                }

                if (asr.PunctuationWriteToText && !AsrModelCatalog.SupportsNativePunctuation(asr.ModelId))
                {
                    AddModel("model:punctuation",
                        ModelCatalog.All.FirstOrDefault(candidate => candidate.Kind == ModelKind.Punctuation),
                        Localize("Preflight.PunctuationModel"));
                }

                if (asr.EnhanceSpeech)
                {
                    AddModel($"model:{SpeechEnhancer.ModelId}", ModelCatalog.Find(SpeechEnhancer.ModelId),
                        Localize("Preflight.EnhanceModel"));
                }
            }

            if (MediaParameterResolver.IsEnabled(group, file.Overrides, MediaParameterValues.OpTranslate))
            {
                var translate = MediaParameterResolver.ResolveTranslate(group, file.Overrides);
                var descriptor = ModelCatalog.Find(translate.ProfileId);

                if (descriptor is { Kind: ModelKind.Translate })
                {
                    if (!_modelInstaller.IsInstalled(descriptor))
                    {
                        AddModel($"model:{descriptor.Id}", descriptor, descriptor.Name);
                    }

                    AddEngine(descriptor.EngineId);
                }
                else
                {
                    Add($"model:{translate.ProfileId}", Localize("Preflight.TranslateModel"),
                        Localize("Preflight.Model"), _edition.Links.ModelPackages);
                }
            }

            if (file.Type == BatchFileType.Subtitle
                && MediaParameterResolver.IsEnabled(group, file.Overrides, MediaParameterValues.OpTts))
            {
                var model = ResolveTtsModel();
                if (model is null)
                {
                    Add("model:tts", Localize("Preflight.TtsModel"), Localize("Preflight.Model"),
                        _edition.Links.ModelPackages);
                }
                else
                {
                    AddEngine(model.Engine);
                }

                if (ResolveTtsVoice() is null
                    && (model is null || !TtsModelLocator.UsesOptionalReferenceVoice(model.Engine)))
                {
                    Add("voice:tts", Localize("Preflight.TtsVoice"), Localize("Preflight.Model"), null);
                }
            }
        }

        return missing;
    }

    /// <summary>运行时下载地址：优先当前平台的 CPU 构建，取不到时退回第一个可用构建。</summary>
    private string? EngineDownloadUrl(EngineSpec spec)
    {
        var manifest = _engines.Manifest(spec);
        var assets = manifest.ForCurrentPlatform();
        var asset = assets.FirstOrDefault(candidate =>
                        candidate.Variant.Contains("cpu", StringComparison.OrdinalIgnoreCase))
                    ?? assets.FirstOrDefault();
        return asset is null ? null : manifest.ResolveUrl(asset);
    }

    // ==================== U18：恢复默认设置 / 配置目录 / 快捷键说明 ====================

    /// <summary>「恢复默认…」的二次确认浮层（U18）。</summary>
    [ObservableProperty]
    private bool _isResetSettingsVisible;

    public string ResetSettingsTitle => Localize("Pref.Reset.Title");

    public string ResetSettingsText => Localize("Pref.Reset.Text");

    public string ResetSettingsConfirmText => Localize("Pref.Reset.Confirm");

    /// <summary>打开配置文件所在目录（U18）：备份或手动编辑都从这里进。</summary>
    [RelayCommand]
    private void OpenSettingsFolder()
    {
        var path = Path.GetDirectoryName(_settings.SettingsFilePath);
        if (string.IsNullOrEmpty(path) || !_shell.OpenFolder(path))
        {
            ShowToast(Localize("Toast.OpenFolderFailed", path ?? string.Empty), ToastLevel.Error);
        }
    }

    /// <summary>F1：直接跳到首选项的「快捷键」页（原为独立浮层，已并入首选项）。</summary>
    [RelayCommand]
    private void OpenShortcuts()
    {
        IsMergePage = false;
        IsModelsPage = false;
        IsPreferencesOpen = true;
        SelectPreferencesTab(PreferencesTab.Shortcuts);
    }

    [RelayCommand]
    private void RequestResetSettings() => IsResetSettingsVisible = true;

    [RelayCommand]
    private void CancelResetSettings() => IsResetSettingsVisible = false;

    /// <summary>
    /// 恢复默认设置（U18）：先确认，确认后把「可恢复」的设置项写回内置默认值并立即生效，
    /// 同时给一条带「撤销」的提示（撤销写回确认前的快照）。
    /// 刻意保留提示词库、检查器分区顺序、托盘说明与窗口尺寸以外的用户数据。
    /// </summary>
    [RelayCommand]
    private void ConfirmResetSettings()
    {
        IsResetSettingsVisible = false;

        var snapshot = JsonSerializer.Serialize(_settings.Current);

        var defaults = new AppSettings
        {
            SectionOrder = _settings.Current.SectionOrder,
            TrayHintShown = _settings.Current.TrayHintShown
        };

        ApplySettings(defaults);

        var toast = ShowToast(Localize("Toast.SettingsReset"), ToastLevel.Success,
            lifetime: UndoToastLifetime);
        toast.PrimaryActionText = Localize("Toast.Action.Undo");
        toast.PrimaryActionCommand = new RelayCommand(() =>
        {
            DismissToast(toast);

            var restored = JsonSerializer.Deserialize<AppSettings>(snapshot);
            if (restored is not null)
            {
                ApplySettings(restored);
            }
        });
    }

    /// <summary>把 <paramref name="source"/> 整体写回设置并同步到界面（恢复默认 / 撤销共用）。</summary>
    private void ApplySettings(AppSettings source)
    {
        var target = _settings.Current;

        target.Language = source.Language;
        target.LanguageEdition = source.LanguageEdition;
        target.FfmpegPath = source.FfmpegPath;
        target.FfprobePath = source.FfprobePath;
        target.TtsModelId = source.TtsModelId;
        target.TtsVoicePath = source.TtsVoicePath;
        target.TtsReferenceText = source.TtsReferenceText;
        target.TtsSpeaker = source.TtsSpeaker;
        target.AsrDevice = source.AsrDevice;
        target.TtsDevice = source.TtsDevice;
        target.SubtitleStyle = source.SubtitleStyle;
        target.Watermark = source.Watermark;
        target.PreferencesTab = source.PreferencesTab;
        target.TrayHintShown = source.TrayHintShown;
        target.SidebarWidthPx = source.SidebarWidthPx;
        target.InspectorWidthPx = source.InspectorWidthPx;

        target.DebugMode = source.DebugMode;
        target.ProxyEnabled = source.ProxyEnabled;
        target.ProxyUrl = source.ProxyUrl;
        target.SectionOrder = source.SectionOrder;

        _settings.Save();
        ReloadSettingsState();
    }

    /// <summary>
    /// 把设置重新灌进界面状态（U18 恢复默认后调用）。构造函数里是逐字段初始化，
    /// 这里是运行期刷新，所以一律走属性 + 显式通知，保证所有绑定立刻重算。
    /// </summary>
    private void ReloadSettingsState()
    {
        var current = _settings.Current;

        FfmpegPathText = current.FfmpegPath ?? string.Empty;
        FfprobePathText = current.FfprobePath ?? string.Empty;
        TtsVoicePathText = current.TtsVoicePath ?? string.Empty;
        TtsReferenceText = current.TtsReferenceText ?? string.Empty;
        ProxyEnabled = current.ProxyEnabled;
        ProxyUrlText = current.ProxyUrl ?? string.Empty;
        DebugMode = current.DebugMode;

        _sidebarWidth = current.SidebarWidthPx > 0 ? current.SidebarWidthPx : DefaultSidebarWidth;
        _inspectorWidth = current.InspectorWidthPx > 0
            ? current.InspectorWidthPx
            : DefaultInspectorWidth;
        OnPropertyChanged(nameof(SidebarWidth));
        OnPropertyChanged(nameof(InspectorWidth));

        ActivePreferencesTab = current.PreferencesTab?.ToLowerInvariant() switch
        {
            "watermark" => PreferencesTab.Watermark,
            "subtitle" => PreferencesTab.Subtitle,
            "engines" => PreferencesTab.Engines,
            "shortcuts" => PreferencesTab.Shortcuts,
            "about" => PreferencesTab.About,
            "donation" => PreferencesTab.Donation,
            _ => PreferencesTab.General
        };

        ApplyProxySettings();
        SyncLanguageOptions();
        SyncThemeOptions();
        SyncPreferencesTabs();
        SyncTtsModelOptions();
        SyncTtsDeviceOptions();
        SyncTtsSpeakerOptions();
        SyncTtsLanguageOptions();
        SyncAsrDeviceOptions();
        ApplySubtitleStyle(current.SubtitleStyle ?? new SubtitleStyle());

        // 恢复默认后外观也要立刻回到默认深色，而不是等下次启动。
        AppThemes.Apply(AppThemes.Parse(current.Theme));

        // 语言为 null 表示跟随系统：只在本会话生效，不写回设置。
        _localizer.SetLanguage(
            AppLanguageExtensions.FromCulture(CultureInfo.CurrentUICulture.Name),
            persist: false);

        // 水印、配音音色等没有单独刷新入口，统一让所有绑定重算一次（一次性、低频操作）。
        OnPropertyChanged(string.Empty);
    }

    // ==================== U4：全局快捷键对应的命令 ====================

    /// <summary>
    /// Ctrl+Enter：有勾选文件就入队，否则切换队列运行状态。
    /// 让「一直按同一个键往前推」成为可能，而不必记住当前该按哪个按钮。
    /// </summary>
    [RelayCommand]
    private void PrimaryAction()
    {
        if (IsFilePage && SelectedCount > 0 && EnqueueSelectedCommand.CanExecute(null))
        {
            EnqueueSelectedCommand.Execute(null);
            return;
        }

        if (ToggleQueueCommand.CanExecute(null))
        {
            ToggleQueueCommand.Execute(null);
        }
    }

    /// <summary>Ctrl+A：勾选当前筛选下的全部文件。</summary>
    [RelayCommand]
    private void SelectAllFiles()
    {
        if (IsFilePage)
        {
            IsAllChecked = true;
        }
    }

    /// <summary>Ctrl+Q：请求退出；由 View 决定走托盘还是直接关闭。</summary>
    [RelayCommand]
    private void RequestExit() => ExitRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>
    /// Esc：按「最外侧优先」逐层收起恢复默认确认 → 托盘说明 → 任务日志 → 首选项 → 队列 → 临时提示。
    /// 队列收起后不影响正在运行的任务。
    /// </summary>
    [RelayCommand]
    private void CloseOverlays()
    {
        if (IsResetSettingsVisible)
        {
            IsResetSettingsVisible = false;
            return;
        }

        if (IsTrayHintVisible)
        {
            ConfirmTrayHint();
            return;
        }

        if (IsTaskLogOpen)
        {
            IsTaskLogOpen = false;
            return;
        }

        if (IsPreferencesOpen)
        {
            ClosePreferences();
            return;
        }

        if (IsQueueOpen)
        {
            IsQueueOpen = false;
            return;
        }

        DismissTransientToasts();
    }

    partial void OnFilterChanged(string value)
    {
        OnPropertyChanged(nameof(IsAllFilter));
        OnPropertyChanged(nameof(IsVideoFilter));
        OnPropertyChanged(nameof(IsAudioFilter));
        OnPropertyChanged(nameof(IsSubtitleFilter));
        OnPropertyChanged(nameof(IsAllChecked));
        OnPropertyChanged(nameof(ProjectTitle));
    }

    partial void OnIsFileModeChanged(bool value)
    {
        OnPropertyChanged(nameof(IsGroupTabActive));
        OnPropertyChanged(nameof(IsFileTabActive));
    }

    partial void OnIsMergePageChanged(bool value)
    {
        OnPropertyChanged(nameof(IsFilePage));
        OnPropertyChanged(nameof(InspectorWidth));
        OnPropertyChanged(nameof(InspectorMinWidth));
        OnPropertyChanged(nameof(InspectorMaxWidth));
        OnPropertyChanged(nameof(ShowInspectorSplitter));
        OnPropertyChanged(nameof(ProjectTitle));
        OnPropertyChanged(nameof(ProjectSummary));
        OnPropertyChanged(nameof(IsAllFilter));
        OnPropertyChanged(nameof(IsVideoFilter));
        OnPropertyChanged(nameof(IsAudioFilter));
        OnPropertyChanged(nameof(IsSubtitleFilter));
    }

    /// <summary>首选项页与文件页互斥：列宽（检查器收起为 0）与侧栏激活态都要跟着刷新。</summary>
    partial void OnIsPreferencesOpenChanged(bool value)
    {
        // 离开页面时把只在内存里编辑的项落盘（FFmpeg 路径、网络代理）。
        if (!value)
        {
            PersistFfmpegPaths();
            ApplyProxySettings();
        }

        OnPropertyChanged(nameof(IsFilePage));
        OnPropertyChanged(nameof(InspectorWidth));
        OnPropertyChanged(nameof(InspectorMinWidth));
        OnPropertyChanged(nameof(InspectorMaxWidth));
        OnPropertyChanged(nameof(ShowInspectorSplitter));
        OnPropertyChanged(nameof(ProjectTitle));
        OnPropertyChanged(nameof(ProjectSummary));
        OnPropertyChanged(nameof(IsAllFilter));
        OnPropertyChanged(nameof(IsVideoFilter));
        OnPropertyChanged(nameof(IsAudioFilter));
        OnPropertyChanged(nameof(IsSubtitleFilter));
    }

    partial void OnMergePageChanging(MergeViewModel? oldValue, MergeViewModel? newValue)
    {
        if (oldValue is null || ReferenceEquals(oldValue, newValue))
        {
            return;
        }

        oldValue.CloseRequested -= OnMergePageCloseRequested;
        oldValue.Dispose();
    }

    partial void OnIsInspectorCollapsedChanged(bool value)
    {
        OnPropertyChanged(nameof(InspectorWidth));
        OnPropertyChanged(nameof(InspectorMinWidth));
        OnPropertyChanged(nameof(InspectorMaxWidth));
        OnPropertyChanged(nameof(ShowInspectorSplitter));
    }

    partial void OnIsSidebarCollapsedChanged(bool value)
    {
        OnPropertyChanged(nameof(SidebarWidth));
        OnPropertyChanged(nameof(SidebarMinWidth));
        OnPropertyChanged(nameof(SidebarMaxWidth));
    }

    partial void OnNowTaskChanged(QueueTaskViewModel? value)
    {
        OnPropertyChanged(nameof(HasNowTask));
        OnPropertyChanged(nameof(NowEmptyVisible));
    }

    partial void OnQueueRunningChanged(bool value)
    {
        OnPropertyChanged(nameof(NowTagText));
        OnPropertyChanged(nameof(QueuePauseText));
        OnPropertyChanged(nameof(QueueStatusText));
        OnPropertyChanged(nameof(CanCancelCurrentTask));
        NotifyMini();
    }

    public void Dispose()
    {
        _disposed = true;
        _localizer.LanguageChanged -= OnLanguageChanged;
        _ttsHost.StatusChanged -= OnTtsServiceStatusChanged;
        _timer.Dispose();

        foreach (var cts in _toastTimers.Values)
        {
            cts.Cancel();
            cts.Dispose();
        }

        _toastTimers.Clear();

        _runCts?.Cancel();
        _runCts?.Dispose();
        MergePage?.Dispose();
    }

    private enum FfmpegStatus
    {
        NotChecked,
        Detecting,
        Found,
        NotFound
    }
}
