namespace Subline.Core;

public enum MediaStepKind
{
    VideoTranscode,
    AudioTranscode,
    ExtractAudio,
    CutSegment
}

public enum VideoEncoderKind
{
    H264Nvenc,
    HevcNvenc,
    H264Software,
    HevcSoftware,
    ProRes422,
    ProRes422Hq,
    ProRes4444,
    DnxHrSq,
    DnxHrHq,
    Ffv1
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
    Copy
}

public enum SubtitleTrackMode
{
    Copy,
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
    SubtitleTrackMode Subtitles = SubtitleTrackMode.Copy)
{
    public bool IsHardware => Encoder is VideoEncoderKind.H264Nvenc or VideoEncoderKind.HevcNvenc;

    public bool IsHevc => Encoder is VideoEncoderKind.HevcNvenc or VideoEncoderKind.HevcSoftware;

    public bool IsProRes => Encoder is VideoEncoderKind.ProRes422 or VideoEncoderKind.ProRes422Hq
        or VideoEncoderKind.ProRes4444;

    public bool IsDnxHr => Encoder is VideoEncoderKind.DnxHrSq or VideoEncoderKind.DnxHrHq;

    public bool SupportsFastStart => ContainerExtension is "mp4" or "mov";

    public bool UseFastStart => FastStart ?? SupportsFastStart;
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
    TimeSpan? End = null)
{
    public TimeSpan? TargetDuration => Start is { } start && End is { } end && end > start
        ? end - start
        : null;
}

public sealed record MediaJobPlan(string SourcePath, string OutputDirectory, IReadOnlyList<MediaJobStep> Steps);