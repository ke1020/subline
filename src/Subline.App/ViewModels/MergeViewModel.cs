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
    private static readonly IReadOnlyList<ParamOption> EncoderOptions = TranscodeOptions("vcodec");
    private static readonly IReadOnlyList<ParamOption> QualityOptions = TranscodeOptions("quality");

    private readonly IDialogService _dialogs;
    private readonly Localizer _localizer;
    private readonly ISettingsStore _settings;
    private readonly Action<MergeJob> _enqueue;
    private readonly WatermarkSettings _watermark;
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

    [ObservableProperty]
    private int _qualityIndex = 1;

    [ObservableProperty]
    private string _status = string.Empty;

    public MergeViewModel(IDialogService dialogs, Localizer localizer, ISettingsStore settings,
        Action<MergeJob> enqueue, MergeJob? job = null)
    {
        _dialogs = dialogs;
        _localizer = localizer;
        _settings = settings;
        _enqueue = enqueue;
        _watermark = (job?.Watermark ?? settings.Current.Watermark ?? WatermarkSettings.Default).Normalized();
        UseWatermark = _watermark.Enabled;

        if (job is not null)
        {
            Restore(job);
        }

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

    public string[] EncoderLabels => EncoderOptions.Select(option => Localize(option.LabelKey)).ToArray();

    /// <summary>当前选中的容器扩展名（用于输出路径预览与任务构建）。</summary>
    private string SelectedExtension =>
        MediaParameterValues.ParseContainerExtension(SelectedValue(ContainerOptions, ContainerIndex).Value);

    public bool IsAudioPathEnabled => AudioModeIndex is 1 or 2;

    public bool IsSubtitlePathEnabled => SubtitleModeIndex is 1 or 2;

    public string SourceVolumeText => $"{SourceVolume:0}%";

    public string AddedVolumeText => $"{AddedVolume:0}%";

    public bool HasPreviewText => UseWatermark && _watermark.HasText;

    public string PreviewText => HasPreviewText ? _watermark.Text! : string.Empty;

    /// <summary>预览用：把水印颜色与字号按窗口尺寸缩小显示。</summary>
    public IBrush PreviewTextBrush => TryBrush(_watermark.TextColor);

    public double PreviewFontSize => Math.Clamp(_watermark.TextSize * 0.75, 10, 34);

    public Bitmap? PreviewLogo => UseWatermark && _watermark.HasLogo ? _previewLogo : null;

    public bool HasPreviewLogo => PreviewLogo is not null;

    public int TextRow => Cell(_watermark.TextCorner).Row;
    public int TextColumn => Cell(_watermark.TextCorner).Column;
    public int TextSize => _watermark.TextSize;
    public string TextColor => _watermark.TextColor;
    public bool TextBoxed => _watermark.TextBoxed;
    public int LogoRow => Cell(_watermark.LogoCorner).Row;
    public int LogoColumn => Cell(_watermark.LogoCorner).Column;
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
            if (_watermark.HasLogo)
            {
                parts.Add(Localize("Merge.WatermarkLogo", CornerLabel(_watermark.LogoCorner),
                    _watermark.LogoScalePercent, _watermark.LogoOpacityPercent));
            }

            if (_watermark.HasText)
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
        MediaParameterValues.ParseEncoder(SelectedValue(EncoderOptions, EncoderIndex).Value),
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
        EncoderIndex = IndexOfOption(EncoderOptions,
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
        if (!_watermark.HasLogo)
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

    private static (int Row, int Column) Cell(OverlayCorner corner) => corner switch
    {
        OverlayCorner.TopLeft => (0, 0),
        OverlayCorner.TopCenter => (0, 1),
        OverlayCorner.TopRight => (0, 2),
        OverlayCorner.MiddleLeft => (1, 0),
        OverlayCorner.Center => (1, 1),
        OverlayCorner.MiddleRight => (1, 2),
        OverlayCorner.BottomLeft => (2, 0),
        OverlayCorner.BottomCenter => (2, 1),
        _ => (2, 2)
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
