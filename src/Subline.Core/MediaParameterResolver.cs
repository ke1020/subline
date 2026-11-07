using System.Globalization;

namespace Subline.Core;

public static class MediaParameterValues
{
    public const string ContainerMp4 = "MP4";
    public const string ContainerMkv = "MKV";
    public const string ContainerMov = "MOV";
    public const string ContainerAvi = "AVI";
    public const string ContainerWebm = "WebM";
    public const string ContainerMxf = "MXF";

    public const string VideoH264Nvenc = "H.264 · NVENC（硬件）";
    public const string VideoH265Nvenc = "H.265 · NVENC（硬件）";
    public const string VideoH264Qsv = "H.264 · QSV（硬件）";
    public const string VideoH265Qsv = "H.265 · QSV（硬件）";
    public const string VideoH264Amf = "H.264 · AMF（硬件）";
    public const string VideoH265Amf = "H.265 · AMF（硬件）";
    public const string VideoH264Videotoolbox = "H.264 · VideoToolbox（硬件）";
    public const string VideoH265Videotoolbox = "H.265 · VideoToolbox（硬件）";
    public const string VideoH264Vaapi = "H.264 · VAAPI（硬件）";
    public const string VideoH265Vaapi = "H.265 · VAAPI（硬件）";
    public const string VideoH264Software = "H.264 · libx264（软件）";
    public const string VideoH265Software = "H.265 · libx265（软件）";
    public const string VideoVp9 = "VP9 · libvpx-vp9（软件）";
    public const string VideoAv1 = "AV1 · libsvtav1（软件）";
    public const string VideoMpeg4 = "MPEG-4（Xvid 兼容）";
    public const string VideoProRes = "ProRes 422";
    public const string VideoProResHq = "ProRes 422 HQ";
    public const string VideoProRes4444 = "ProRes 4444";
    public const string VideoDnxHrSq = "DNxHR SQ";
    public const string VideoDnxHrHq = "DNxHR HQ";
    public const string VideoFfv1 = "FFV1（无损）";

    public const string QualityHigh = "高（CRF 18）";
    public const string QualityBalanced = "均衡（CRF 23）";
    public const string QualitySmall = "小体积（CRF 28）";

    public const string ScaleOriginal = "保持原始";
    public const string Scale4k = "3840×2160";
    public const string Scale1440p = "2560×1440";
    public const string Scale1080 = "1920×1080";
    public const string Scale720 = "1280×720";
    public const string ScalePortrait1080 = "1080×1920（竖屏）";
    public const string ScalePortrait720 = "720×1280（竖屏）";

    public const string FormatWav = "WAV";
    public const string FormatFlac = "FLAC";
    public const string FormatMp3 = "MP3 320k";
    public const string FormatAac = "AAC";
    public const string FormatAlac = "ALAC";
    public const string FormatAiff = "AIFF";

    public const string SampleRate16k = "16000 Hz";
    public const string SampleRate22050 = "22050 Hz";
    public const string SampleRate32k = "32000 Hz";
    public const string SampleRate441k = "44100 Hz";
    public const string SampleRate48k = "48000 Hz";
    public const string SampleRate96k = "96000 Hz";

    public const string Mono = "单声道";
    public const string Stereo = "立体声";

    public const string NormalizeOn = "开启（-16 LUFS）";
    public const string Normalize14 = "开启（-14 LUFS）";
    public const string Normalize23 = "开启（-23 LUFS / EBU R128）";
    public const string Off = "关闭";

    public const string Auto = "auto";

    public const string OpTranscode = "transcode";
    public const string OpExtractSegments = "extractSegments";
    public const string OpExtractAudio = "extractAudio";
    public const string OpAsr = "asr";
    public const string OpTranslate = "translate";
    public const string OpTts = "tts";

    public const string TranslateModeProofread = "proofread";
    public const string TranslateModeProofreadTranslate = "proofreadTranslate";
    public const string TranslateModeTranslateOnly = "translateOnly";

    public const string TtsAlignHybrid = "hybrid";
    public const string TtsAlignSubtitle = "subtitle";
    public const string TtsAlignAudio = "audio";

    /// <summary>
    /// 把「视频编码」选项值还原成编码器枚举；未知值按可用的软件编码 H.264 处理
    /// （硬件编码不一定存在，兜底不能落在某个显卡上）。
    /// </summary>
    public static VideoEncoderKind ParseEncoder(string? value) => value switch
    {
        VideoH264Nvenc => VideoEncoderKind.H264Nvenc,
        VideoH265Nvenc => VideoEncoderKind.HevcNvenc,
        VideoH264Qsv => VideoEncoderKind.H264Qsv,
        VideoH265Qsv => VideoEncoderKind.HevcQsv,
        VideoH264Amf => VideoEncoderKind.H264Amf,
        VideoH265Amf => VideoEncoderKind.HevcAmf,
        VideoH264Videotoolbox => VideoEncoderKind.H264Videotoolbox,
        VideoH265Videotoolbox => VideoEncoderKind.HevcVideotoolbox,
        VideoH264Vaapi => VideoEncoderKind.H264Vaapi,
        VideoH265Vaapi => VideoEncoderKind.HevcVaapi,
        VideoH264Software => VideoEncoderKind.H264Software,
        VideoH265Software => VideoEncoderKind.HevcSoftware,
        VideoVp9 => VideoEncoderKind.Vp9,
        VideoAv1 => VideoEncoderKind.Av1,
        VideoMpeg4 => VideoEncoderKind.Mpeg4,
        VideoProRes => VideoEncoderKind.ProRes422,
        VideoProResHq => VideoEncoderKind.ProRes422Hq,
        VideoProRes4444 => VideoEncoderKind.ProRes4444,
        VideoDnxHrSq => VideoEncoderKind.DnxHrSq,
        VideoDnxHrHq => VideoEncoderKind.DnxHrHq,
        VideoFfv1 => VideoEncoderKind.Ffv1,
        _ => VideoEncoderKind.H264Software
    };

    /// <summary>编码器枚举转回「视频编码」选项值，供切换硬件 / 软件编码时写回参数。</summary>
    public static string FormatEncoder(VideoEncoderKind encoder) => encoder switch
    {
        VideoEncoderKind.H264Nvenc => VideoH264Nvenc,
        VideoEncoderKind.HevcNvenc => VideoH265Nvenc,
        VideoEncoderKind.H264Qsv => VideoH264Qsv,
        VideoEncoderKind.HevcQsv => VideoH265Qsv,
        VideoEncoderKind.H264Amf => VideoH264Amf,
        VideoEncoderKind.HevcAmf => VideoH265Amf,
        VideoEncoderKind.H264Videotoolbox => VideoH264Videotoolbox,
        VideoEncoderKind.HevcVideotoolbox => VideoH265Videotoolbox,
        VideoEncoderKind.H264Vaapi => VideoH264Vaapi,
        VideoEncoderKind.HevcVaapi => VideoH265Vaapi,
        VideoEncoderKind.HevcSoftware => VideoH265Software,
        VideoEncoderKind.Vp9 => VideoVp9,
        VideoEncoderKind.Av1 => VideoAv1,
        VideoEncoderKind.Mpeg4 => VideoMpeg4,
        VideoEncoderKind.ProRes422 => VideoProRes,
        VideoEncoderKind.ProRes422Hq => VideoProResHq,
        VideoEncoderKind.ProRes4444 => VideoProRes4444,
        VideoEncoderKind.DnxHrSq => VideoDnxHrSq,
        VideoEncoderKind.DnxHrHq => VideoDnxHrHq,
        VideoEncoderKind.Ffv1 => VideoFfv1,
        _ => VideoH264Software
    };

    /// <summary>把「输出格式」选项值还原成容器扩展名；未知值按 mp4 处理。</summary>
    public static string ParseContainerExtension(string? value) => value switch
    {
        ContainerMkv => VideoContainerRules.Mkv,
        ContainerMov => VideoContainerRules.Mov,
        ContainerAvi => VideoContainerRules.Avi,
        ContainerWebm => VideoContainerRules.Webm,
        ContainerMxf => VideoContainerRules.Mxf,
        _ => VideoContainerRules.Mp4
    };

    /// <summary>把「质量」选项值还原成 CRF：高 18 / 均衡 23 / 小体积 28。</summary>
    public static int ParseQualityCrf(string? value) => value switch
    {
        QualityHigh => 18,
        QualitySmall => 28,
        _ => 23
    };
}

public static class MediaParameterResolver
{
    public static bool IsEnabled(ParameterSet group, FileOverrides? overrides, string opKey)
        => overrides is not null && overrides.Ops.TryGetValue(opKey, out var overridden)
            ? overridden
            : group.Ops.GetValueOrDefault(opKey);

    public static string Value(ParameterSet group, FileOverrides? overrides, string key)
    {
        if (overrides is not null && overrides.Values.TryGetValue(key, out var overridden))
        {
            return overridden;
        }

        return group.Values.GetValueOrDefault(key, string.Empty);
    }

    public static IReadOnlyList<SegmentRange> Segments(ParameterSet group, FileOverrides? overrides)
        => overrides?.Segments ?? group.Segments;

    public static AsrSettings ResolveAsr(ParameterSet group, FileOverrides? overrides)
    {
        var modelId = Value(group, overrides, "asrModel");
        var punctuationValue = Value(group, overrides, "punctWrite");
        var writePunctuation = string.IsNullOrWhiteSpace(punctuationValue)
            ? AsrModelCatalog.DefaultPunctuationWriteToText(modelId)
            : string.Equals(punctuationValue, "true", StringComparison.OrdinalIgnoreCase);

        return new AsrSettings(
            modelId,
            AsrModelCatalog.ResolveLanguage(modelId, Value(group, overrides, "asrLang")),
            UseVad: true,
            MaxCharsPerLine: AsrModelCatalog.AutoMaxCharsPerLine,
            PunctuationWriteToText: writePunctuation,
            EnhanceSpeech: string.Equals(Value(group, overrides, "asrEnhance"), "true",
                StringComparison.OrdinalIgnoreCase),
            Format: SubtitleFormats.Parse(Value(group, overrides, "asrFormat")));
    }

    public static TranslateSettings ResolveTranslate(ParameterSet group, FileOverrides? overrides)
    {
        var mode = Value(group, overrides, "translateMode") switch
        {
            MediaParameterValues.TranslateModeProofreadTranslate => TranslateMode.ProofreadTranslate,
            MediaParameterValues.TranslateModeTranslateOnly => TranslateMode.TranslateOnly,
            _ => TranslateMode.Proofread
        };

        var target = Value(group, overrides, "translateTarget");

        return new TranslateSettings(
            mode,
            string.IsNullOrWhiteSpace(target) ? "English" : target.Trim(),
            Value(group, overrides, "translatePrompt"),
            Value(group, overrides, "translateModel"));
    }

    public static TtsSettings ResolveTts(ParameterSet group, FileOverrides? overrides)
    {
        var alignMode = Value(group, overrides, "alignMode") switch
        {
            MediaParameterValues.TtsAlignSubtitle => TtsAlignMode.Subtitle,
            MediaParameterValues.TtsAlignAudio => TtsAlignMode.Audio,
            _ => TtsAlignMode.Hybrid
        };

        var speed = int.TryParse(Value(group, overrides, "speed"), NumberStyles.Integer,
            CultureInfo.InvariantCulture, out var parsed)
            ? Math.Clamp(parsed, 50, 150)
            : 100;

        return new TtsSettings(speed, alignMode);
    }

    public static VideoTranscodeSettings ResolveVideo(ParameterSet group, FileOverrides? overrides)
    {
        var encoder = MediaParameterValues.ParseEncoder(Value(group, overrides, "vcodec"));

        // 收敛非法组合（如 WebM + H.264、MOV + VP9），保证扩展名与编码器始终匹配。
        var (extension, resolvedEncoder) = VideoContainerRules.Normalize(
            MediaParameterValues.ParseContainerExtension(Value(group, overrides, "container")), encoder);
        encoder = resolvedEncoder;

        var crf = MediaParameterValues.ParseQualityCrf(Value(group, overrides, "quality"));

        var (width, height) = Value(group, overrides, "scale") switch
        {
            MediaParameterValues.Scale4k => (3840, 2160),
            MediaParameterValues.Scale1440p => (2560, 1440),
            MediaParameterValues.Scale1080 => (1920, 1080),
            MediaParameterValues.Scale720 => (1280, 720),
            MediaParameterValues.ScalePortrait1080 => (1080, 1920),
            MediaParameterValues.ScalePortrait720 => (720, 1280),
            _ => ((int?)null, (int?)null)
        };

        var rateControl = Value(group, overrides, "rateControl") switch
        {
            "vbr" => VideoRateControl.Vbr,
            "cbr" => VideoRateControl.Cbr,
            "lossless" => VideoRateControl.Lossless,
            _ => VideoRateControl.Crf
        };

        var pixelFormat = NonAuto(Value(group, overrides, "pixFmt"));
        var profile = NonAuto(Value(group, overrides, "profile"));
        var level = NonAuto(Value(group, overrides, "level"));

        if (profile is "high10" && pixelFormat is null)
        {
            pixelFormat = "yuv420p10le";
        }
        else if (profile is "high422" && pixelFormat is null)
        {
            pixelFormat = "yuv422p10le";
        }
        else if (profile is "high444" && pixelFormat is null)
        {
            pixelFormat = "yuv444p10le";
        }
        else if (profile is "main10" or "main422-10" && pixelFormat is null)
        {
            pixelFormat = "yuv420p10le";
        }

        var gopSize = ParsePositiveInt(Value(group, overrides, "gop"));
        var bFrames = ParseInt(Value(group, overrides, "bframes"));
        var frameRate = ParseDouble(Value(group, overrides, "fps"));
        var scaleFilter = Value(group, overrides, "scaleFilter") is { Length: > 0 } filter and not "off"
            ? filter
            : null;
        var cropFilter = CropPreset(Value(group, overrides, "crop"));

        var videoAudioCodec = Value(group, overrides, "videoAudioCodec") switch
        {
            "ac3" => VideoAudioCodec.Ac3,
            "pcm16" => VideoAudioCodec.Pcm16,
            "pcm24" => VideoAudioCodec.Pcm24,
            "opus" => VideoAudioCodec.Opus,
            "mp3" => VideoAudioCodec.Mp3,
            "copy" => VideoAudioCodec.Copy,
            _ => VideoAudioCodec.Aac
        };

        // 音轨同样按容器收敛：WebM 必须 Opus，AVI 默认 MP3，MXF 固定 PCM。
        videoAudioCodec = VideoContainerRules.NormalizeAudio(extension, videoAudioCodec);

        var videoAudioBitrate = ParsePositiveInt(Value(group, overrides, "videoAudioBitrate")) ?? 320;
        var videoAudioChannels = ParsePositiveInt(Value(group, overrides, "videoAudioChannels")) ?? 0;

        var fastStart = Value(group, overrides, "faststart") switch
        {
            "on" => true,
            "off" => false,
            _ => (bool?)null
        };

        var subtitles = Value(group, overrides, "subtitleMode") switch
        {
            "embed" => SubtitleTrackMode.Embed,
            "burn" => SubtitleTrackMode.Burn,
            "remove" => SubtitleTrackMode.Remove,
            _ => SubtitleTrackMode.Copy
        };

        var subtitleFile = Value(group, overrides, "subtitleFile");

        return new VideoTranscodeSettings(
            extension,
            encoder,
            crf,
            width,
            height,
            rateControl,
            ParseBitrateKbps(Value(group, overrides, "bitrate")),
            ParseBitrateKbps(Value(group, overrides, "maxrate")),
            ParseBitrateKbps(Value(group, overrides, "bufsize")),
            profile,
            level,
            pixelFormat,
            gopSize,
            bFrames,
            frameRate,
            scaleFilter,
            cropFilter,
            NonAuto(Value(group, overrides, "colorPrimaries")),
            NonAuto(Value(group, overrides, "colorTransfer")),
            NonAuto(Value(group, overrides, "colorMatrix")),
            NonAuto(Value(group, overrides, "colorRange")),
            fastStart,
            new VideoAudioSettings(videoAudioCodec, videoAudioBitrate, videoAudioChannels),
            subtitles,
            string.IsNullOrWhiteSpace(subtitleFile) ? null : subtitleFile.Trim());
    }

    public static AudioEncodingSettings ResolveAudio(ParameterSet group, FileOverrides? overrides, bool isVideo)
    {
        var formatKey = isVideo ? "audioFormat" : "format";
        var format = Value(group, overrides, formatKey) switch
        {
            MediaParameterValues.FormatFlac => AudioFormatKind.Flac,
            MediaParameterValues.FormatMp3 => AudioFormatKind.Mp3,
            MediaParameterValues.FormatAac => AudioFormatKind.Aac,
            MediaParameterValues.FormatAlac => AudioFormatKind.Alac,
            MediaParameterValues.FormatAiff => AudioFormatKind.Aiff,
            _ => AudioFormatKind.Wav
        };

        // auto = 沿用源采样率（不传 -ar）；旧数据缺省时保持原来的 16 kHz 行为。
        var sampleRateText = Value(group, overrides, "sampleRate");
        int? sampleRate = sampleRateText switch
        {
            MediaParameterValues.SampleRate22050 => 22050,
            MediaParameterValues.SampleRate32k => 32000,
            MediaParameterValues.SampleRate441k => 44100,
            MediaParameterValues.SampleRate48k => 48000,
            MediaParameterValues.SampleRate96k => 96000,
            MediaParameterValues.Auto => null,
            _ => 16000
        };

        var normalized = Value(group, overrides, "normalize");
        var normalize = !isVideo && normalized.StartsWith("开启", StringComparison.Ordinal);
        var loudnessTarget = normalized switch
        {
            MediaParameterValues.Normalize14 => -14,
            MediaParameterValues.Normalize23 => -23,
            _ => -16
        };

        var layout = Value(group, overrides, "channelLayout") is { } value and not "keep" and not ""
            ? value
            : null;

        // keep = 沿用源声道数（不传 -ac）。
        int? channels = layout switch
        {
            "mono" => 1,
            "stereo" => 2,
            "5.1" => 6,
            "7.1" => 8,
            _ => Value(group, overrides, "channels") switch
            {
                "keep" => null,
                MediaParameterValues.Stereo => 2,
                MediaParameterValues.Mono => 1,
                // 旧数据缺少该键时保持原来的单声道行为。
                "" => 1,
                _ => null
            }
        };

        var bitDepth = ParsePositiveInt(Value(group, overrides, "bitDepth"));
        var sampleFormat = NonAuto(Value(group, overrides, "sampleFmt"));
        var truePeak = ParseSignedDouble(Value(group, overrides, "truePeak"));
        var lra = ParsePositiveInt(Value(group, overrides, "lra"));
        var highPass = ParsePositiveInt(Value(group, overrides, "highpass"));
        var limiter = Value(group, overrides, "limiter") == "on";

        return new AudioEncodingSettings(
            format,
            sampleRate,
            channels,
            normalize,
            ParsePositiveInt(Value(group, overrides, "audioBitrate")),
            bitDepth,
            layout,
            sampleFormat,
            loudnessTarget,
            truePeak,
            lra,
            highPass,
            limiter);
    }

    public static bool TryParseTimecode(string? text, out TimeSpan value)
    {
        value = TimeSpan.Zero;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();

        var parts = trimmed.Split(':');
        if (parts.Length is 2 or 3 && TryParseParts(parts, out var fromParts))
        {
            value = fromParts;
            return fromParts >= TimeSpan.Zero;
        }

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds >= 0)
        {
            value = TimeSpan.FromSeconds(seconds);
            return true;
        }

        if (TimeSpan.TryParse(trimmed, CultureInfo.InvariantCulture, out var parsed))
        {
            value = parsed;
            return parsed >= TimeSpan.Zero;
        }

        return false;
    }

    private static string? NonAuto(string? value)
        => string.IsNullOrWhiteSpace(value) || value == MediaParameterValues.Auto ? null : value;

    private static string? CropPreset(string? value) => value switch
    {
        "9:16" => "crop=ih*9/16:ih",
        "1:1" => "crop=min(iw\\,ih):min(iw\\,ih)",
        "4:5" => "crop=min(iw\\,ih*4/5):min(ih\\,iw*5/4)",
        "21:9" => "crop=min(iw\\,ih*21/9):min(ih\\,iw*9/21)",
        _ => null
    };

    private static int? ParsePositiveInt(string? text)
    {
        var value = ParseInt(text);
        return value is > 0 ? value : null;
    }

    private static int? ParseInt(string? text)
        => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : null;

    private static double? ParseDouble(string? text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) && value > 0
            ? value
            : null;

    private static double? ParseSignedDouble(string? text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;

    public static int? ParseBitrateKbps(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var trimmed = text.Trim();
        var multiplier = 1d;

        if (trimmed.EndsWith('M') || trimmed.EndsWith('m'))
        {
            multiplier = 1000;
            trimmed = trimmed[..^1];
        }
        else if (trimmed.EndsWith('K') || trimmed.EndsWith('k'))
        {
            trimmed = trimmed[..^1];
        }

        if (!double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) || value <= 0)
        {
            return null;
        }

        return (int)Math.Round(value * multiplier);
    }

    private static bool TryParseParts(string[] parts, out TimeSpan value)
    {
        value = TimeSpan.Zero;

        var hours = 0;
        var minutes = 0;
        if (parts.Length == 3)
        {
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out hours) ||
                !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes))
            {
                return false;
            }
        }
        else if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out minutes))
        {
            return false;
        }

        if (!double.TryParse(parts[^1], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
        {
            return false;
        }

        value = TimeSpan.FromSeconds(hours * 3600d + minutes * 60d + seconds);
        return true;
    }
}