namespace Subline.Core;

public enum MergeAudioMode
{
    /// <summary>保留源视频的音轨。</summary>
    Keep,

    /// <summary>用附加音轨替换源音轨。</summary>
    Replace,

    /// <summary>附加音轨与源音轨混音。</summary>
    Mix
}

public enum MergeSubtitleMode
{
    /// <summary>不处理字幕。</summary>
    None,

    /// <summary>作为可开关的软字幕轨内嵌。</summary>
    Embed,

    /// <summary>烧录进画面（硬字幕）。</summary>
    Burn
}

/// <summary>九宫格定位，水印 Logo 与文字共用。</summary>
public enum OverlayCorner
{
    TopLeft,
    TopCenter,
    TopRight,
    MiddleLeft,
    Center,
    MiddleRight,
    BottomLeft,
    BottomCenter,
    BottomRight
}

/// <summary>
/// 全局水印设置：在首选项里统一配置，合并任务默认套用，单个任务可选择不使用。
/// 可序列化进 <c>settings.json</c>（只用简单属性）。
/// 边距拆成水平 / 垂直两项：水平按画面<b>宽度</b>取百分比，垂直按画面<b>高度</b>取百分比——
/// 16:9 画面下同一个百分比在两个方向上的像素数本来就不一样，合成一个值必然一头不对。
/// </summary>
public sealed record WatermarkSettings(
    bool Enabled = false,
    string? LogoPath = null,
    bool LogoEnabled = true,
    OverlayCorner LogoCorner = OverlayCorner.TopRight,
    int LogoScalePercent = 15,
    int LogoOpacityPercent = 85,
    int LogoMarginHorizontalPercent = 3,
    int LogoMarginVerticalPercent = 3,
    string? Text = null,
    bool TextEnabled = true,
    OverlayCorner TextCorner = OverlayCorner.BottomLeft,
    int TextSize = 28,
    string TextColor = "#FFFFFF",
    int TextOpacityPercent = 80,
    int TextMarginHorizontalPercent = 3,
    int TextMarginVerticalPercent = 3,
    bool TextBoxed = true,
    int TextBoxOpacityPercent = 35,
    int TextBoxPadding = 10)
{
    /// <summary>图片水印是否参与输出：总开关、单项开关、路径三者都要成立。</summary>
    public bool HasLogo => Enabled && LogoEnabled && !string.IsNullOrWhiteSpace(LogoPath);

    /// <summary>文字水印是否参与输出：总开关、单项开关、文案三者都要成立。</summary>
    public bool HasText => Enabled && TextEnabled && !string.IsNullOrWhiteSpace(Text);

    public static WatermarkSettings Default { get; } = new();

    /// <summary>把越界的数值收敛回可用区间，避免首选项里手改出非法值。</summary>
    public WatermarkSettings Normalized() => this with
    {
        LogoScalePercent = Math.Clamp(LogoScalePercent, 2, 80),
        LogoOpacityPercent = Math.Clamp(LogoOpacityPercent, 0, 100),
        LogoMarginHorizontalPercent = Math.Clamp(LogoMarginHorizontalPercent, 0, 30),
        LogoMarginVerticalPercent = Math.Clamp(LogoMarginVerticalPercent, 0, 30),
        TextSize = Math.Clamp(TextSize, 8, 160),
        TextOpacityPercent = Math.Clamp(TextOpacityPercent, 0, 100),
        TextMarginHorizontalPercent = Math.Clamp(TextMarginHorizontalPercent, 0, 30),
        TextMarginVerticalPercent = Math.Clamp(TextMarginVerticalPercent, 0, 30),
        TextBoxOpacityPercent = Math.Clamp(TextBoxOpacityPercent, 0, 100),
        TextBoxPadding = Math.Clamp(TextBoxPadding, 0, 60)
    };
}

/// <summary>一次「音视频合并」任务的编辑态：入队后原样保存，便于从队列恢复编辑。</summary>
public sealed record MergeJob(
    string VideoPath,
    string? AudioPath,
    MergeAudioMode AudioMode,
    int SourceVolumePercent,
    int AddedVolumePercent,
    bool LoopAudio,
    MergeSubtitleMode SubtitleMode,
    string? SubtitlePath,
    WatermarkSettings Watermark,
    string ContainerExtension,
    VideoEncoderKind Encoder,
    int QualityCrf,
    SubtitleStyle? SubtitleStyle = null)
{
    /// <summary>是否真的有附加音轨参与（选了替换/混音且路径有效）。</summary>
    public bool HasAudioTrack => AudioMode != MergeAudioMode.Keep
        && !string.IsNullOrWhiteSpace(AudioPath);

    public bool BurnsSubtitles => SubtitleMode == MergeSubtitleMode.Burn
        && !string.IsNullOrWhiteSpace(SubtitlePath);

    public bool EmbedsSubtitles => SubtitleMode == MergeSubtitleMode.Embed
        && !string.IsNullOrWhiteSpace(SubtitlePath);

    /// <summary>是否需要重编码（有滤镜或烧录字幕时不能直接 copy 视频流）。</summary>
    public bool NeedsFilters => BurnsSubtitles || Watermark.HasLogo || Watermark.HasText;

    /// <summary>合并步骤的编码器挂在 Job 上而不是步骤的 Video 上，可用性校验要单独看这里。</summary>
    public bool IsHardware => VideoEncoders.IsHardware(Encoder);

    /// <summary>硬件编码器与 AV1 都要先探测 ffmpeg 是否提供该编码器。</summary>
    public bool NeedsEncoderCatalog => IsHardware || Encoder is VideoEncoderKind.Av1;

    public string SourceStem => Path.GetFileNameWithoutExtension(VideoPath);

    /// <summary>输出文件名：<c>{stem}_merge.{ext}</c>。</summary>
    public string OutputFileName => $"{SourceStem}_merge.{ContainerExtension}";

    /// <summary>随容器收敛音轨编码与字幕轨处理，避免 WebM/AVI 拿到 AAC + mov_text。</summary>
    public MergeJob Normalized()
    {
        var (extension, encoder) = VideoContainerRules.Normalize(ContainerExtension, Encoder);

        // AVI / MXF 放不下通用字幕轨：能烧录就改烧录，否则直接丢弃字幕。
        var subtitleMode = SubtitleMode;
        if (subtitleMode == MergeSubtitleMode.Embed && extension is "avi" or "mxf")
        {
            subtitleMode = string.IsNullOrWhiteSpace(SubtitlePath) ? MergeSubtitleMode.None : MergeSubtitleMode.Burn;
        }

        return this with
        {
            SubtitleMode = subtitleMode,
            ContainerExtension = extension,
            Encoder = encoder,
            QualityCrf = Math.Clamp(QualityCrf, 0, 51),
            SourceVolumePercent = Math.Clamp(SourceVolumePercent, 0, 200),
            AddedVolumePercent = Math.Clamp(AddedVolumePercent, 0, 200),
            Watermark = Watermark.Normalized()
        };
    }
}

/// <summary>
/// 交给 ffmpeg 构建器的合并参数：携带源视频尺寸（百分比换算 Logo 宽度 / 边距 / 字号）
/// 与色彩信息（HDR 源重编码时要原样写回标签，否则播放器会按 BT.709 解释而发灰）。
/// </summary>
public sealed record MergeRenderSettings(
    MergeJob Job,
    int VideoWidth,
    int VideoHeight,
    string? ColorPrimaries = null,
    string? ColorTransfer = null,
    string? ColorMatrix = null,
    int? BitDepth = null)
{
    public static MergeRenderSettings Create(MergeJob job) => new(job, 0, 0);

    /// <summary>
    /// 是否还缺源视频尺寸：Logo 宽度按画面宽度换算，文字与 Logo 的边距也按画面尺寸换算，
    /// 所以只要有任意一种水印，没探测到尺寸都会让参数退化成固定值（边距恒 16px）。
    /// </summary>
    public bool NeedsVideoSize =>
        (Job.Watermark.HasLogo || Job.Watermark.HasText) && (VideoWidth <= 0 || VideoHeight <= 0);
}
