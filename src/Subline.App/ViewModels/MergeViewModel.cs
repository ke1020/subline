using Avalonia;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Subline.Core;
using Subline.Localization;
using Subline.Media;
using Subline.Services;

namespace Subline.ViewModels;

/// <summary>
/// 「音视频合并」页面：视频 + 附加音轨 → 合成新文件，可选烧录/内嵌字幕与全局水印。
/// 支持两种来源：直接新建，或从任务队列带 <see cref="MergeJob"/> 恢复编辑。
/// </summary>
public sealed partial class MergeViewModel : ObservableObject, IDisposable
{
    // 输出格式 / 视频编码 / 质量 直接复用「转码」参数段的定义，保证两条链路选项目一致。
    private static readonly IReadOnlyList<ParamOption> ContainerOptions = TranscodeOptions("container");
    private static readonly IReadOnlyList<ParamOption> AllEncoderOptions = TranscodeOptions("vcodec");
    private static readonly IReadOnlyList<ParamOption> QualityOptions = TranscodeOptions("quality");

    private readonly IDialogService _dialogs;
    private readonly Localizer _localizer;
    private readonly ISettingsStore _settings;
    private readonly Action<MergeJob> _enqueue;

    /// <summary>
    /// 下拉实际展示的编码选项：<see cref="AllEncoderOptions"/> 按本机探测结果过滤后的结果。
    /// 探测没跑完时与全量一致，结果回来后由 <see cref="ApplySupportedEncoders"/> 收敛。
    /// </summary>
    private IReadOnlyList<ParamOption> _encoderOptions = AllEncoderOptions;

    /// <summary>
    /// 本页使用的水印设置：新建任务时是首选项那份的副本（<see cref="ReloadWatermark"/> 会刷新），
    /// 从队列恢复的任务则固定用该任务自己保存的那份，不再跟随全局设置。
    /// </summary>
    private WatermarkSettings _watermark;

    private readonly bool _watermarkFromJob;

    /// <summary>上次与首选项对齐时的「启用」状态：只有它变了才去动页面上的勾选框。</summary>
    private bool _settingsEnabled;

    private Bitmap? _previewLogo;

    [ObservableProperty]
    private string _videoPath = string.Empty;

    [ObservableProperty]
    private string _audioPath = string.Empty;

    [ObservableProperty]
    private string _subtitlePath = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAudioPathEnabled))]
    private int _audioModeIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSubtitlePathEnabled))]
    private int _subtitleModeIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SourceVolumeText))]
    private double _sourceVolume = 100;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AddedVolumeText))]
    private double _addedVolume = 60;

    [ObservableProperty]
    private bool _loopAudio;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviewText), nameof(HasPreviewText), nameof(PreviewLogo),
        nameof(HasPreviewLogo), nameof(WatermarkSummary))]
    private bool _useWatermark;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(OutputPathPreview))]
    private int _containerIndex;

    [ObservableProperty]
    private int _encoderIndex;

    /// <summary>编码器被本机不支持时的明确提示；为空表示当前选择本机可用。</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVideoEncoderNotice))]
    private string? _videoEncoderNotice;

    [ObservableProperty]
    private int _qualityIndex = 1;

    [ObservableProperty]
    private string _status = string.Empty;

    public MergeViewModel(IDialogService dialogs, Localizer localizer, ISettingsStore settings,
        Action<MergeJob> enqueue, MergeJob? job = null, IReadOnlySet<VideoEncoderKind>? supportedEncoders = null)
    {
        _dialogs = dialogs;
        _localizer = localizer;
        _settings = settings;
        _enqueue = enqueue;
        _watermark = (job?.Watermark ?? settings.Current.Watermark ?? WatermarkSettings.Default).Normalized();
        _watermarkFromJob = job is not null;
        _settingsEnabled = _watermark.Enabled;
        UseWatermark = _watermark.Enabled;

        if (job is not null)
        {
            Restore(job);
        }

        // 探测结果若是空集合（本机没有可用硬件编码），这里同样会把硬件选项摘掉。
        ApplySupportedEncoders(supportedEncoders);

        LoadPreviewLogo();
    }

    public string[] ContainerLabels => ContainerOptions.Select(option => Localize(option.LabelKey)).ToArray();

    public string[] QualityLabels => QualityOptions.Select(option => Localize(option.LabelKey)).ToArray();

    public string[] AudioModeLabels => new[]
    {
        Localize("Merge.AudioKeep"), Localize("Merge.AudioReplace"), Localize("Merge.AudioMix")
    };

    public string[] SubtitleModeLabels => new[]
    {
        Localize("Merge.SubtitleNone"), Localize("Merge.SubtitleEmbed"), Localize("Merge.SubtitleBurn")
    };

    public string[] EncoderLabels => _encoderOptions.Select(option => Localize(option.LabelKey)).ToArray();

    public bool HasVideoEncoderNotice => !string.IsNullOrEmpty(VideoEncoderNotice);

    /// <summary>当前选中的容器扩展名（用于输出路径预览与任务构建）。</summary>
    private string SelectedExtension =>
        MediaParameterValues.ParseContainerExtension(SelectedValue(ContainerOptions, ContainerIndex).Value);

    public bool IsAudioPathEnabled => AudioModeIndex is 1 or 2;

    public bool IsSubtitlePathEnabled => SubtitleModeIndex is 1 or 2;

    public string SourceVolumeText => $"{SourceVolume:0}%";

    public string AddedVolumeText => $"{AddedVolume:0}%";

    /// <summary>
    /// 水印内容是否存在：只看文案 / Logo 路径本身，不看 <see cref="WatermarkSettings.Enabled"/>。
    /// 「有没有内容」和「这次要不要用」是两件事——后者由页面勾选框（<see cref="UseWatermark"/>）决定。
    /// 直接复用 <see cref="WatermarkSettings.HasText"/> 会把两者混在一起：首选项里没启用水印时，
    /// 用户在本页手动勾上「应用全局水印」，预览仍然是空的，而实际输出却有水印。
    /// </summary>
    private bool HasTextContent => _watermark.TextEnabled && !string.IsNullOrWhiteSpace(_watermark.Text);

    private bool HasLogoContent => _watermark.LogoEnabled && !string.IsNullOrWhiteSpace(_watermark.LogoPath);

    public bool HasPreviewText => UseWatermark && HasTextContent;

    public string PreviewText => HasPreviewText ? _watermark.Text! : string.Empty;

    /// <summary>预览用：把水印颜色与字号按窗口尺寸缩小显示。</summary>
    public IBrush PreviewTextBrush => TryBrush(_watermark.TextColor);

    public double PreviewFontSize => Math.Clamp(_watermark.TextSize * 0.75, 10, 34);

    public Bitmap? PreviewLogo => UseWatermark && HasLogoContent ? _previewLogo : null;

    public bool HasPreviewLogo => PreviewLogo is not null;

    /// <summary>预览的不透明度直接跟参数走：文字与图片各用各的，与输出一致。</summary>
    public double PreviewTextOpacity => Math.Clamp(_watermark.TextOpacityPercent, 0, 100) / 100d;

    public double PreviewLogoOpacity => Math.Clamp(_watermark.LogoOpacityPercent, 0, 100) / 100d;

    /// <summary>
    /// 预览示意：边距只作用于水印靠近的那两条边（靠左上就压左边与上边），另外两条边留 0。
    /// 与 ffmpeg 里 overlay / drawtext 的 x、y 各只减一次边距是同一套语义——四边等距内缩会让水印
    /// 看起来停在画面中间，反而比实际输出离边更远。
    /// </summary>
    public Thickness PreviewTextMargin => MarginFor(_watermark.TextCorner, _watermark.TextMarginPercent);

    public Thickness PreviewLogoMargin => MarginFor(_watermark.LogoCorner, _watermark.LogoMarginPercent);

    public HorizontalAlignment PreviewTextHorizontal => AlignHorizontal(_watermark.TextCorner);
    public VerticalAlignment PreviewTextVertical => AlignVertical(_watermark.TextCorner);
    public HorizontalAlignment PreviewLogoHorizontal => AlignHorizontal(_watermark.LogoCorner);
    public VerticalAlignment PreviewLogoVertical => AlignVertical(_watermark.LogoCorner);

    /// <summary>文字底框：预览里给文本垫一层半透明黑底，浓淡与留白都取首选项里的参数。</summary>
    public IBrush PreviewTextBoxBrush => _watermark.TextBoxed && _watermark.TextBoxOpacityPercent > 0
        ? new SolidColorBrush(Color.FromArgb(
            (byte)(Math.Clamp(_watermark.TextBoxOpacityPercent, 0, 100) * 255 / 100), 0, 0, 0))
        : Brushes.Transparent;

    /// <summary>底框留白：% 参数按预览尺寸折半；没开底框时留白也归零，免得文字白缩一截。</summary>
    public Thickness PreviewTextPadding => _watermark.TextBoxed
        ? new Thickness(Math.Clamp(_watermark.TextBoxPadding * 0.5, 0, 16))
        : default;

    public double LogoWidth => 220 * Math.Clamp(_watermark.LogoScalePercent, 2, 80) / 100d;

    public string WatermarkSummary
    {
        get
        {
            if (!UseWatermark)
            {
                return Localize("Merge.WatermarkOff");
            }

            var parts = new List<string>();
            if (HasLogoContent)
            {
                parts.Add(Localize("Merge.WatermarkLogo", CornerLabel(_watermark.LogoCorner),
                    _watermark.LogoScalePercent, _watermark.LogoOpacityPercent));
            }

            if (HasTextContent)
            {
                parts.Add(Localize("Merge.WatermarkText", CornerLabel(_watermark.TextCorner), _watermark.TextOpacityPercent));
            }

            return parts.Count == 0 ? Localize("Merge.WatermarkEmpty") : string.Join(" · ", parts);
        }
    }

    public string OutputPathPreview
    {
        get
        {
            if (string.IsNullOrWhiteSpace(VideoPath))
            {
                return string.Empty;
            }

            var directory = OutputDirectoryResolver.ResolveTaskDirectory(VideoPath, _settings.Current.OutputDirectory);
            var stem = Path.GetFileNameWithoutExtension(VideoPath);
            return Path.Combine(directory, $"{stem}_merge.{SelectedExtension}");
        }
    }

    public event EventHandler? CloseRequested;

    /// <summary>页面关闭时释放预览图，避免反复进入页面堆积 GIF/位图句柄。</summary>
    public void Dispose()
    {
        _previewLogo?.Dispose();
        _previewLogo = null;
    }

    /// <summary>
    /// 首选项里的全局水印改动立刻反映到本页（U35）：首选项是浮层，合并页在它打开期间一直活着，
    /// 构造时快照下来的那份会过期——预览还是空、勾选框还是关的，入队后输出的文件自然也没有水印。
    /// 从队列恢复的任务用的是该任务自己保存的参数，不跟随全局设置。
    /// </summary>
    public void ReloadWatermark()
    {
        if (_watermarkFromJob)
        {
            return;
        }

        var latest = (_settings.Current.Watermark ?? WatermarkSettings.Default).Normalized();
        if (latest == _watermark)
        {
            return;
        }

        var logoChanged = !string.Equals(latest.LogoPath, _watermark.LogoPath, StringComparison.Ordinal);
        _watermark = latest;

        if (logoChanged)
        {
            _previewLogo?.Dispose();
            _previewLogo = null;
            LoadPreviewLogo();
        }

        // 只有首选项里的「启用」本身变了才动页面勾选框；用户在本页手动取消过的话，
        // 后面调个字号不该把开关又给他打开。
        if (latest.Enabled != _settingsEnabled)
        {
            _settingsEnabled = latest.Enabled;
            UseWatermark = latest.Enabled;
        }

        // UseWatermark 自身变化会带上其余派生通知；没变时得手动补一轮。
        // 尤其是「本来已启用、只是首选项里刚填上文案」：开关没动，HasPreviewText 却要从 false 变 true。
        OnPropertyChanged(nameof(HasPreviewText));
        OnPropertyChanged(nameof(PreviewText));
        OnPropertyChanged(nameof(PreviewTextBrush));
        OnPropertyChanged(nameof(PreviewFontSize));
        OnPropertyChanged(nameof(PreviewLogo));
        OnPropertyChanged(nameof(HasPreviewLogo));
        OnPropertyChanged(nameof(PreviewTextOpacity));
        OnPropertyChanged(nameof(PreviewLogoOpacity));
        OnPropertyChanged(nameof(PreviewTextHorizontal));
        OnPropertyChanged(nameof(PreviewTextVertical));
        OnPropertyChanged(nameof(PreviewLogoHorizontal));
        OnPropertyChanged(nameof(PreviewLogoVertical));
        OnPropertyChanged(nameof(PreviewTextBoxBrush));
        OnPropertyChanged(nameof(PreviewTextPadding));
        OnPropertyChanged(nameof(LogoWidth));
        OnPropertyChanged(nameof(PreviewTextMargin));
        OnPropertyChanged(nameof(PreviewLogoMargin));
        OnPropertyChanged(nameof(WatermarkSummary));
    }

    /// <summary>
    /// 把本机探测到的硬件编码能力落到下拉上：用不了的硬件选项不显示（用户压根选不到），
    /// 任务里带的编码器若本机不支持，改选本机最优的 H.264 并<b>明确提示</b>——
    /// 这里不做「静默换软件编码照跑」，否则用户会以为硬件编码生效了。
    /// 探测没跑完时保持全量显示，结果回来后再调用一次即可（幂等）。
    /// </summary>
    public void ApplySupportedEncoders(IReadOnlySet<VideoEncoderKind>? supported)
    {
        if (supported is null)
        {
            return;
        }

        var current = MediaParameterValues.ParseEncoder(SelectedValue(_encoderOptions, EncoderIndex).Value);
        var filtered = VideoEncoderChoices.Filter(AllEncoderOptions, supported);
        var optionsChanged = !ReferenceEquals(filtered, _encoderOptions);

        VideoEncoderKind target;
        string? notice = null;

        if (VideoEncoderChoices.IsAvailable(current, supported) && Contains(filtered, current))
        {
            target = current;
        }
        else
        {
            target = VideoEncoderChoices.Preferred(supported);
            notice = Localize("Param.VideoCodecUnsupported",
                VideoEncoders.HardwareName(current) ?? current.ToString(),
                Localize(VideoEncoderChoices.LabelKey(target)));
        }

        _encoderOptions = filtered;

        if (optionsChanged)
        {
            OnPropertyChanged(nameof(EncoderLabels));
        }

        // 过滤后旧下标会指向别的编码器，必须跟着新列表重算。
        EncoderIndex = VideoEncoderChoices.IndexOf(filtered, target);

        // 换 ItemsSource 时控件可能把选中项清成 -1（再回写成旧值），补一次通知让界面回到正确项。
        if (optionsChanged)
        {
            OnPropertyChanged(nameof(EncoderIndex));
        }

        VideoEncoderNotice = notice;
    }

    private static bool Contains(IReadOnlyList<ParamOption> options, VideoEncoderKind encoder)
        => options.Any(option => MediaParameterValues.ParseEncoder(option.Value) == encoder);

    [RelayCommand]
    private async Task BrowseVideoAsync()
    {
        var path = await _dialogs.PickMediaAsync(Localize("Merge.PickVideo")).ConfigureAwait(true);
        if (!string.IsNullOrEmpty(path))
        {
            VideoPath = path;
            OnPropertyChanged(nameof(OutputPathPreview));
        }
    }

    [RelayCommand]
    private async Task BrowseAudioAsync()
    {
        var path = await _dialogs.PickMediaAsync(Localize("Merge.PickAudio")).ConfigureAwait(true);
        if (!string.IsNullOrEmpty(path))
        {
            AudioPath = path;
        }
    }

    [RelayCommand]
    private async Task BrowseSubtitleAsync()
    {
        var path = await _dialogs.PickSubtitleAsync(Localize("Merge.PickSubtitle")).ConfigureAwait(true);
        if (!string.IsNullOrEmpty(path))
        {
            SubtitlePath = path;
        }
    }

    [RelayCommand]
    private void Enqueue()
    {
        if (string.IsNullOrWhiteSpace(VideoPath) || !File.Exists(VideoPath))
        {
            Status = Localize("Merge.StatusNeedsVideo");
            return;
        }

        if (IsAudioPathEnabled && (string.IsNullOrWhiteSpace(AudioPath) || !File.Exists(AudioPath)))
        {
            Status = Localize("Merge.StatusNeedsAudio");
            return;
        }

        _enqueue(BuildJob());
        Status = Localize("Merge.StatusEnqueued");
        CloseRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke(this, EventArgs.Empty);

    public MergeJob BuildJob() => new(
        VideoPath,
        string.IsNullOrWhiteSpace(AudioPath) ? null : AudioPath,
        AudioModeIndex switch { 1 => MergeAudioMode.Replace, 2 => MergeAudioMode.Mix, _ => MergeAudioMode.Keep },
        (int)Math.Round(SourceVolume),
        (int)Math.Round(AddedVolume),
        LoopAudio,
        SubtitleModeIndex switch { 1 => MergeSubtitleMode.Embed, 2 => MergeSubtitleMode.Burn, _ => MergeSubtitleMode.None },
        string.IsNullOrWhiteSpace(SubtitlePath) ? null : SubtitlePath,
        _watermark with { Enabled = UseWatermark },
        SelectedExtension,
        MediaParameterValues.ParseEncoder(SelectedValue(_encoderOptions, EncoderIndex).Value),
        MediaParameterValues.ParseQualityCrf(SelectedValue(QualityOptions, QualityIndex).Value));

    private void Restore(MergeJob job)
    {
        VideoPath = job.VideoPath;
        AudioPath = job.AudioPath ?? string.Empty;
        AudioModeIndex = job.AudioMode switch
        {
            MergeAudioMode.Replace => 1,
            MergeAudioMode.Mix => 2,
            _ => 0
        };
        SourceVolume = job.SourceVolumePercent;
        AddedVolume = job.AddedVolumePercent;
        LoopAudio = job.LoopAudio;
        SubtitleModeIndex = job.SubtitleMode switch
        {
            MergeSubtitleMode.Embed => 1,
            MergeSubtitleMode.Burn => 2,
            _ => 0
        };
        SubtitlePath = job.SubtitlePath ?? string.Empty;

        ContainerIndex = IndexOfOption(ContainerOptions,
            option => MediaParameterValues.ParseContainerExtension(option.Value) == job.ContainerExtension, 0);
        // 先按全量选项定位，再由 ApplySupportedEncoders 判断本机是否支持，避免这里就把任务参数丢掉。
        EncoderIndex = IndexOfOption(AllEncoderOptions,
            option => MediaParameterValues.ParseEncoder(option.Value) == job.Encoder, 0);
        QualityIndex = IndexOfOption(QualityOptions,
            option => MediaParameterValues.ParseQualityCrf(option.Value) == job.QualityCrf, 1);
    }

    /// <summary>取「转码」参数段里某个下拉字段的选项，作为合并页的同一份选项来源。</summary>
    private static IReadOnlyList<ParamOption> TranscodeOptions(string fieldKey)
    {
        var section = ParamSchema.For(BatchFileType.Video)
            .FirstOrDefault(item => item.OpKey == MediaParameterValues.OpTranscode);
        var field = section?.Fields.FirstOrDefault(item => item.Key == fieldKey);
        return field?.Options ?? Array.Empty<ParamOption>();
    }

    private static ParamOption SelectedValue(IReadOnlyList<ParamOption> options, int index)
        => options.Count == 0
            ? new ParamOption(string.Empty, string.Empty)
            : options[Math.Clamp(index, 0, options.Count - 1)];

    private static int IndexOfOption(IReadOnlyList<ParamOption> options, Func<ParamOption, bool> predicate, int fallback)
    {
        for (var i = 0; i < options.Count; i++)
        {
            if (predicate(options[i]))
            {
                return i;
            }
        }

        return fallback;
    }

    private void LoadPreviewLogo()
    {
        if (!HasLogoContent)
        {
            return;
        }

        try
        {
            _previewLogo = new Bitmap(_watermark.LogoPath!);
        }
        catch
        {
            _previewLogo = null;
        }
    }

    private string CornerLabel(OverlayCorner corner) => Localize(corner switch
    {
        OverlayCorner.TopLeft => "Corner.TopLeft",
        OverlayCorner.TopCenter => "Corner.TopCenter",
        OverlayCorner.TopRight => "Corner.TopRight",
        OverlayCorner.MiddleLeft => "Corner.MiddleLeft",
        OverlayCorner.Center => "Corner.Center",
        OverlayCorner.MiddleRight => "Corner.MiddleRight",
        OverlayCorner.BottomLeft => "Corner.BottomLeft",
        OverlayCorner.BottomCenter => "Corner.BottomCenter",
        _ => "Corner.BottomRight"
    });

    /// <summary>预览画面约 300×169，30% 边距折成 48px——够看出差别，又不至于把水印推到正中。</summary>
    private static Thickness MarginFor(OverlayCorner corner, int percent)
    {
        var margin = Math.Round(Math.Clamp(percent, 0, 30) * 1.6);
        return corner switch
        {
            OverlayCorner.TopLeft => new Thickness(margin, margin, 0, 0),
            OverlayCorner.TopCenter => new Thickness(0, margin, 0, 0),
            OverlayCorner.TopRight => new Thickness(0, margin, margin, 0),
            OverlayCorner.MiddleLeft => new Thickness(margin, 0, 0, 0),
            OverlayCorner.Center => default,
            OverlayCorner.MiddleRight => new Thickness(0, 0, margin, 0),
            OverlayCorner.BottomLeft => new Thickness(margin, 0, 0, margin),
            OverlayCorner.BottomCenter => new Thickness(0, 0, 0, margin),
            _ => new Thickness(0, 0, margin, margin)
        };
    }

    private static HorizontalAlignment AlignHorizontal(OverlayCorner corner) => corner switch
    {
        OverlayCorner.TopLeft or OverlayCorner.MiddleLeft or OverlayCorner.BottomLeft => HorizontalAlignment.Left,
        OverlayCorner.TopCenter or OverlayCorner.Center or OverlayCorner.BottomCenter => HorizontalAlignment.Center,
        _ => HorizontalAlignment.Right
    };

    private static VerticalAlignment AlignVertical(OverlayCorner corner) => corner switch
    {
        OverlayCorner.TopLeft or OverlayCorner.TopCenter or OverlayCorner.TopRight => VerticalAlignment.Top,
        OverlayCorner.MiddleLeft or OverlayCorner.Center or OverlayCorner.MiddleRight => VerticalAlignment.Center,
        _ => VerticalAlignment.Bottom
    };

    private static IBrush TryBrush(string hex)
    {
        try
        {
            return new SolidColorBrush(Color.Parse(string.IsNullOrWhiteSpace(hex) ? "#FFFFFF" : hex));
        }
        catch
        {
            return Brushes.White;
        }
    }

    private string Localize(string key) => _localizer[key];

    private string Localize(string key, params object?[] args) => _localizer.Format(key, args);
}
