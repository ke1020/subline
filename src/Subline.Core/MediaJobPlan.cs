namespace Subline.Core;

public enum MediaStepKind
{
    VideoTranscode,
    AudioTranscode,
    ExtractAudio,
    CutSegment,

    /// <summary>音视频合并：多输入 + 滤镜（换/混音轨、烧录字幕、Logo/文字水印）。</summary>
    Merge
}

public enum VideoEncoderKind
{
    /// <summary>NVIDIA NVENC（Windows / Linux，需要 N 卡与可用驱动）。</summary>
    H264Nvenc,
    HevcNvenc,

    /// <summary>Intel Quick Sync Video（需要 Intel 核显或 Arc 独显）。</summary>
    H264Qsv,
    HevcQsv,

    /// <summary>AMD AMF（仅 Windows，需要 AMD 显卡与 Adrenalin 驱动）。</summary>
    H264Amf,
    HevcAmf,

    /// <summary>Apple VideoToolbox（仅 macOS，M 系列与 Intel Mac 都走这里）。</summary>
    H264Videotoolbox,
    HevcVideotoolbox,

    /// <summary>Linux VAAPI（Intel / AMD 显卡，需要 /dev/dri 渲染节点）。</summary>
    H264Vaapi,
    HevcVaapi,

    H264Software,
    HevcSoftware,

    /// <summary>VP9（libvpx-vp9），WebM 的主流编码。</summary>
    Vp9,

    /// <summary>AV1（libsvtav1，缺失时回退 libaom-av1）。</summary>
    Av1,

    /// <summary>MPEG-4 Part 2（<c>mpeg4</c>），AVI 的经典编码。</summary>
    Mpeg4,

    ProRes422,
    ProRes422Hq,
    ProRes4444,
    DnxHrSq,
    DnxHrHq,
    Ffv1
}

/// <summary>
/// 硬件编码器的统一描述：探测「本机支持哪些硬件编码」、界面过滤与任务校验都以这里为准，
/// 避免每处再各写一遍 <c>is H264Nvenc or HevcNvenc</c> 而漏掉新增的平台。
/// </summary>
public static class VideoEncoders
{
    public static bool IsHardware(VideoEncoderKind encoder) => HardwareName(encoder) is not null;

    public static bool IsHevc(VideoEncoderKind encoder) => encoder is VideoEncoderKind.HevcNvenc
        or VideoEncoderKind.HevcQsv or VideoEncoderKind.HevcAmf or VideoEncoderKind.HevcVideotoolbox
        or VideoEncoderKind.HevcVaapi or VideoEncoderKind.HevcSoftware;

    public static bool IsH264(VideoEncoderKind encoder) => encoder is VideoEncoderKind.H264Nvenc
        or VideoEncoderKind.H264Qsv or VideoEncoderKind.H264Amf or VideoEncoderKind.H264Videotoolbox
        or VideoEncoderKind.H264Vaapi or VideoEncoderKind.H264Software;

    /// <summary>硬件编码器在 ffmpeg 里的名字；软件编码返回 <c>null</c>。</summary>
    public static string? HardwareName(VideoEncoderKind encoder) => encoder switch
    {
        VideoEncoderKind.H264Nvenc => "h264_nvenc",
        VideoEncoderKind.HevcNvenc => "hevc_nvenc",
        VideoEncoderKind.H264Qsv => "h264_qsv",
        VideoEncoderKind.HevcQsv => "hevc_qsv",
        VideoEncoderKind.H264Amf => "h264_amf",
        VideoEncoderKind.HevcAmf => "hevc_amf",
        VideoEncoderKind.H264Videotoolbox => "h264_videotoolbox",
        VideoEncoderKind.HevcVideotoolbox => "hevc_videotoolbox",
        VideoEncoderKind.H264Vaapi => "h264_vaapi",
        VideoEncoderKind.HevcVaapi => "hevc_vaapi",
        _ => null
    };

    /// <summary>同代的软件编码器：硬件不可用时用来提示「改选哪一项」。</summary>
    public static VideoEncoderKind SoftwareEquivalent(VideoEncoderKind encoder) => IsHevc(encoder)
        ? VideoEncoderKind.HevcSoftware
        : VideoEncoderKind.H264Software;

    /// <summary>某个平台理论上可能提供哪些硬件编码器（探测前的候选列表）。</summary>
    public static IReadOnlyList<VideoEncoderKind> PlatformCandidates()
    {
        if (OperatingSystem.IsMacOS())
        {
            return new[]
            {
                VideoEncoderKind.H264Videotoolbox, VideoEncoderKind.HevcVideotoolbox
            };
        }

        if (OperatingSystem.IsWindows())
        {
            return new[]
            {
                VideoEncoderKind.H264Nvenc, VideoEncoderKind.HevcNvenc,
                VideoEncoderKind.H264Qsv, VideoEncoderKind.HevcQsv,
                VideoEncoderKind.H264Amf, VideoEncoderKind.HevcAmf
            };
        }

        return new[]
        {
            VideoEncoderKind.H264Nvenc, VideoEncoderKind.HevcNvenc,
            VideoEncoderKind.H264Vaapi, VideoEncoderKind.HevcVaapi,
            VideoEncoderKind.H264Qsv, VideoEncoderKind.HevcQsv
        };
    }
}

public enum VideoRateControl
{
    Crf,
    Vbr,
    Cbr,
    Lossless
}

public enum VideoAudioCodec
{
    Aac,
    Ac3,
    Pcm16,
    Pcm24,

    /// <summary>Opus（libopus）：WebM 容器唯一常用的有损音轨。</summary>
    Opus,

    /// <summary>MP3（libmp3lame）：AVI 容器的兼容性最好的有损音轨。</summary>
    Mp3,

    Copy
}

public enum SubtitleTrackMode
{
    /// <summary>复制源字幕轨（容器不支持时移除）。</summary>
    Copy,

    /// <summary>把外挂字幕文件内嵌为软字幕轨。</summary>
    Embed,

    /// <summary>把外挂字幕文件烧录进画面（必须重编码视频）。</summary>
    Burn,

    /// <summary>移除全部字幕轨。</summary>
    Remove
}

public enum AudioFormatKind
{
    Wav,
    Flac,
    Mp3,
    Aac,
    Alac,
    Aiff
}

public sealed record VideoAudioSettings(
    VideoAudioCodec Codec,
    int BitrateKbps,
    int Channels)
{
    public bool IsCopy => Codec == VideoAudioCodec.Copy;
}

public sealed record VideoTranscodeSettings(
    string ContainerExtension,
    VideoEncoderKind Encoder,
    int QualityCrf,
    int? TargetWidth,
    int? TargetHeight,
    VideoRateControl RateControl = VideoRateControl.Crf,
    int? TargetBitrateKbps = null,
    int? MaxBitrateKbps = null,
    int? BufferSizeKbps = null,
    string? Profile = null,
    string? Level = null,
    string? PixelFormat = null,
    int? GopSize = null,
    int? BFrameCount = null,
    double? FrameRate = null,
    string? ScaleFilter = null,
    string? CropFilter = null,
    string? ColorPrimaries = null,
    string? ColorTransfer = null,
    string? ColorMatrix = null,
    string? ColorRange = null,
    bool? FastStart = null,
    VideoAudioSettings? VideoAudio = null,
    SubtitleTrackMode Subtitles = SubtitleTrackMode.Copy,
    string? SubtitlePath = null,
    SubtitleStyle? SubtitleBurnStyle = null)
{
    /// <summary>内嵌 / 烧录需要外挂字幕文件作为额外输入。</summary>
    public bool NeedsSubtitleInput => Subtitles is SubtitleTrackMode.Embed or SubtitleTrackMode.Burn
        && !string.IsNullOrWhiteSpace(SubtitlePath);

    public bool IsHardware => VideoEncoders.IsHardware(Encoder);

    public bool IsHevc => VideoEncoders.IsHevc(Encoder);

    public bool IsVp9 => Encoder is VideoEncoderKind.Vp9;

    public bool IsAv1 => Encoder is VideoEncoderKind.Av1;

    public bool IsMpeg4 => Encoder is VideoEncoderKind.Mpeg4;

    public bool IsProRes => Encoder is VideoEncoderKind.ProRes422 or VideoEncoderKind.ProRes422Hq
        or VideoEncoderKind.ProRes4444;

    public bool IsDnxHr => Encoder is VideoEncoderKind.DnxHrSq or VideoEncoderKind.DnxHrHq;

    public bool IsWebm => ContainerExtension is "webm";

    public bool IsAvi => ContainerExtension is "avi";

    /// <summary>硬件编码器与 AV1 都需要先探测 ffmpeg 是否提供该编码器（AV1 在 libsvtav1 / libaom-av1 间择一）。</summary>
    public bool NeedsEncoderCatalog => IsHardware || IsAv1;

    public bool SupportsFastStart => ContainerExtension is "mp4" or "mov";

    /// <summary>容器是否支持常见文本字幕轨：AVI 与 MXF 不支持，WebM 只接受 WebVTT。</summary>
    public bool SupportsSubtitleTracks => ContainerExtension is "mp4" or "mov" or "mkv" or "webm";

    public bool UseFastStart => FastStart ?? SupportsFastStart;
}

/// <summary>
/// 容器与编码器/音轨的兼容规则：把界面上可能出现的任意组合收敛成 ffmpeg 能直接处理的组合，
/// 避免用户选了「WebM + H.264」这类非法搭配后在执行阶段才失败。
/// </summary>
public static class VideoContainerRules
{
    public const string Mp4 = "mp4";
    public const string Mkv = "mkv";
    public const string Mov = "mov";
    public const string Avi = "avi";
    public const string Webm = "webm";
    public const string Mxf = "mxf";

    /// <summary>该容器是否接受该编码器（mp4 / mkv 视为通用容器）。</summary>
    public static bool IsAllowed(string extension, VideoEncoderKind encoder) => extension switch
    {
        Webm => encoder is VideoEncoderKind.Vp9 or VideoEncoderKind.Av1,
        Avi => encoder is VideoEncoderKind.Mpeg4 or VideoEncoderKind.Ffv1
            || VideoEncoders.IsH264(encoder),
        Mov => encoder is not (VideoEncoderKind.Vp9 or VideoEncoderKind.Av1),
        Mxf => encoder is VideoEncoderKind.DnxHrSq or VideoEncoderKind.DnxHrHq,
        _ => true
    };

    /// <summary>编码器最常用的容器（组合不合法时回落到这里）。</summary>
    public static string PreferredExtension(VideoEncoderKind encoder) => encoder switch
    {
        VideoEncoderKind.Vp9 or VideoEncoderKind.Av1 => Webm,
        VideoEncoderKind.Mpeg4 => Avi,
        VideoEncoderKind.ProRes422 or VideoEncoderKind.ProRes422Hq or VideoEncoderKind.ProRes4444 => Mov,
        VideoEncoderKind.DnxHrSq or VideoEncoderKind.DnxHrHq => Mxf,
        VideoEncoderKind.Ffv1 => Mkv,
        _ => Mp4
    };

    /// <summary>
    /// 收敛「容器 + 编码器」：
    /// 1) 专业中间格式（ProRes / DNxHR / FFV1）固定容器；
    /// 2) WebM / AVI / MXF 这类「容器本身就是用户意图」的组合，改编码器而不是改容器；
    /// 3) 其余冲突（如 MOV + VP9）保持编码器，换到它的常用容器。
    /// </summary>
    public static (string Extension, VideoEncoderKind Encoder) Normalize(string extension, VideoEncoderKind encoder)
    {
        switch (encoder)
        {
            case VideoEncoderKind.ProRes422:
            case VideoEncoderKind.ProRes422Hq:
            case VideoEncoderKind.ProRes4444:
                return (Mov, encoder);

            case VideoEncoderKind.DnxHrSq:
            case VideoEncoderKind.DnxHrHq:
                return (Mxf, encoder);

            case VideoEncoderKind.Ffv1:
                return (Mkv, encoder);
        }

        if (IsAllowed(extension, encoder))
        {
            return (extension, encoder);
        }

        return extension switch
        {
            // WebM 里只能是 VP9 / AV1，AVI 里用 MPEG-4，MXF 里用 DNxHR。
            Webm => (Webm, VideoEncoderKind.Vp9),
            Avi => (Avi, VideoEncoderKind.Mpeg4),
            Mxf => (Mxf, VideoEncoderKind.DnxHrSq),
            _ => (PreferredExtension(encoder), encoder)
        };
    }

    /// <summary>收敛音轨编码：WebM 只认 Opus，AVI 默认走 MP3，MXF 固定 PCM。</summary>
    public static VideoAudioCodec NormalizeAudio(string extension, VideoAudioCodec codec) => extension switch
    {
        Webm => VideoAudioCodec.Opus,
        Avi => codec == VideoAudioCodec.Copy ? VideoAudioCodec.Copy : VideoAudioCodec.Mp3,
        Mxf => VideoAudioCodec.Pcm24,
        _ => codec
    };
}

public sealed record AudioEncodingSettings(
    AudioFormatKind Format,
    // 为空表示沿用源音频参数（不传 -ar / -ac）。
    int? SampleRate,
    int? Channels,
    bool NormalizeLoudness,
    int? TargetBitrateKbps = null,
    int? BitDepth = null,
    string? ChannelLayout = null,
    string? SampleFormat = null,
    int? LoudnessTarget = null,
    double? TruePeak = null,
    int? LoudnessRange = null,
    int? HighPassHz = null,
    bool Limiter = false)
{
    public string Extension => Format switch
    {
        AudioFormatKind.Flac => "flac",
        AudioFormatKind.Mp3 => "mp3",
        AudioFormatKind.Aac => "m4a",
        AudioFormatKind.Alac => "m4a",
        AudioFormatKind.Aiff => "aiff",
        _ => "wav"
    };

    public int EffectiveBitrateKbps => TargetBitrateKbps ?? (Format == AudioFormatKind.Mp3 ? 320 : 192);

    public int EffectiveLoudnessTarget => LoudnessTarget ?? -16;

    public bool IsPcm => Format is AudioFormatKind.Wav or AudioFormatKind.Aiff;
}

public sealed record MediaJobStep(
    MediaStepKind Kind,
    string OutputPath,
    VideoTranscodeSettings? Video = null,
    AudioEncodingSettings? Audio = null,
    TimeSpan? Start = null,
    TimeSpan? End = null,
    MergeRenderSettings? Merge = null)
{
    public TimeSpan? TargetDuration => Start is { } start && End is { } end && end > start
        ? end - start
        : null;

    /// <summary>合并步骤的主输入是视频文件本身，其余输入在 <see cref="MergeRenderSettings"/> 里。</summary>
    public string? MergeVideoPath => Merge?.Job.VideoPath;
}

public sealed record MediaJobPlan(string SourcePath, string OutputDirectory, IReadOnlyList<MediaJobStep> Steps);