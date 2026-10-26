using System.Globalization;
using Subline.Core;

namespace Subline.Media;

public enum FfmpegPlanKind
{
    Remux,
    ExtractAudio,
    BurnInSubtitles
}

public sealed record FfmpegPlan(
    FfmpegPlanKind Kind,
    string InputPath,
    string OutputPath,
    string? SubtitlePath = null,
    string AudioFormat = "wav",
    int SampleRate = 16000,
    int Channels = 1);

public static class FFmpegArgumentBuilder
{
    private static readonly string[] CommonPrefix =
    {
        "-hide_banner", "-nostdin", "-y", "-loglevel", "error", "-progress", "pipe:1", "-nostats"
    };

    public static IReadOnlyList<string> Build(FfmpegPlan plan)
    {
        var args = new List<string>(CommonPrefix);
        args.Add("-i");
        args.Add(plan.InputPath);

        switch (plan.Kind)
        {
            case FfmpegPlanKind.Remux:
                args.Add("-c");
                args.Add("copy");
                break;

            case FfmpegPlanKind.ExtractAudio:
                args.Add("-vn");
                args.Add("-ac");
                args.Add(plan.Channels.ToString(CultureInfo.InvariantCulture));
                args.Add("-ar");
                args.Add(plan.SampleRate.ToString(CultureInfo.InvariantCulture));
                args.Add("-c:a");
                args.Add(AudioCodecName(plan.AudioFormat));
                break;

            case FfmpegPlanKind.BurnInSubtitles:
                args.Add("-vf");
                args.Add($"subtitles={EscapeFilterPath(plan.SubtitlePath ?? throw new ArgumentException("烧录字幕需要字幕文件路径", nameof(plan)))}");
                args.Add("-c:v");
                args.Add("libx264");
                args.Add("-crf");
                args.Add("23");
                args.Add("-c:a");
                args.Add("copy");
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(plan), plan.Kind, "未支持的处理方式");
        }

        args.Add(plan.OutputPath);
        return args;
    }

    public static IReadOnlyList<string> Build(MediaJobStep step, string inputPath,
        IReadOnlySet<string>? availableEncoders = null)
    {
        var args = new List<string>(CommonPrefix);

        if (step.Kind == MediaStepKind.CutSegment)
        {
            RequireSegment(step);
            args.Add("-ss");
            args.Add(FormatTime(step.Start!.Value));
            args.Add("-t");
            args.Add(FormatTime(step.End!.Value - step.Start.Value));
        }

        args.Add("-i");
        args.Add(inputPath);

        switch (step.Kind)
        {
            case MediaStepKind.VideoTranscode:
                AppendVideoTranscode(args, step.Video ?? throw Missing(nameof(step.Video)), availableEncoders);
                break;

            case MediaStepKind.AudioTranscode:
            case MediaStepKind.ExtractAudio:
                args.Add("-vn");
                AppendAudioEncoding(args, step.Audio ?? throw Missing(nameof(step.Audio)));
                break;

            case MediaStepKind.CutSegment:
                if (step.Video is not null)
                {
                    AppendVideoTranscode(args, step.Video, availableEncoders);
                }
                else if (step.Audio is not null)
                {
                    args.Add("-vn");
                    AppendAudioEncoding(args, step.Audio);
                }
                else
                {
                    args.Add("-c");
                    args.Add("copy");
                    args.Add("-avoid_negative_ts");
                    args.Add("make_zero");
                }

                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(step), step.Kind, "未支持的处理方式");
        }

        args.Add(step.OutputPath);
        return args;
    }

    private static void AppendVideoTranscode(List<string> args, VideoTranscodeSettings video,
        IReadOnlySet<string>? availableEncoders)
    {
        var encoder = ResolveEncoder(video.Encoder, availableEncoders);
        var hevc = encoder is "libx265" or "hevc_nvenc";
        var x265Params = new List<string>();

        args.Add("-c:v");
        args.Add(encoder);

        AppendRateControl(args, encoder, video, x265Params);
        AppendProfile(args, encoder, video, x265Params);
        AppendPixelFormat(args, encoder, video);
        AppendTiming(args, video);
        AppendFilters(args, video);
        AppendColorTags(args, encoder, video, x265Params);
        AppendVideoAudio(args, video);
        AppendSubtitleTracks(args, video);

        if (video.UseFastStart && video.SupportsFastStart)
        {
            args.Add("-movflags");
            args.Add("+faststart");
        }

        if (hevc && x265Params.Count > 0)
        {
            args.Add("-x265-params");
            args.Add(string.Join(':', x265Params));
        }
    }

    private static void AppendRateControl(List<string> args, string encoder, VideoTranscodeSettings video,
        List<string> x265Params)
    {
        var hardware = encoder is "h264_nvenc" or "hevc_nvenc";
        var software265 = encoder == "libx265";
        var software264 = encoder == "libx264";
        var vp9 = encoder is "libvpx-vp9" or "libvpx";
        var av1 = encoder is "libsvtav1" or "libaom-av1";

        // VP9 / AV1 / MPEG-4 的量化与速度参数跟 x264 完全不同，单独走一套。
        if (vp9 || av1 || encoder == "mpeg4")
        {
            AppendOpenCodecRateControl(args, encoder, video, vp9, encoder == "mpeg4");
            return;
        }

        if (video.IsProRes || video.IsDnxHr || encoder == "ffv1")
        {
            if (encoder == "ffv1")
            {
                args.Add("-level");
                args.Add("3");
                args.Add("-g");
                args.Add("1");
            }

            return;
        }

        if (video.RateControl == VideoRateControl.Lossless)
        {
            if (software264)
            {
                args.Add("-qp");
                args.Add("0");
                return;
            }

            if (software265)
            {
                x265Params.Add("lossless=1");
                return;
            }

            if (hardware)
            {
                args.Add("-rc");
                args.Add("constqp");
                args.Add("-qp");
                args.Add("0");
                return;
            }
        }

        if (video.RateControl is VideoRateControl.Vbr or VideoRateControl.Cbr
            && (video.TargetBitrateKbps is not null || video.MaxBitrateKbps is not null))
        {
            var (_, max, buffer) = BitrateWindow(video);
            AppendBitrateWindow(args, video);

            if (hardware)
            {
                args.Add("-rc");
                args.Add(video.RateControl == VideoRateControl.Cbr ? "cbr" : "vbr");
            }

            if (software264)
            {
                args.Add("-preset");
                args.Add("medium");
                if (video.RateControl == VideoRateControl.Cbr)
                {
                    args.Add("-x264-params");
                    args.Add("nal-hrd=cbr");
                }
            }
            else if (software265)
            {
                args.Add("-preset");
                args.Add("medium");
                if (video.RateControl == VideoRateControl.Cbr)
                {
                    x265Params.Add("vbv-maxrate=" + max);
                    x265Params.Add("vbv-bufsize=" + buffer);
                }
            }

            return;
        }

        if (hardware)
        {
            args.Add("-rc");
            args.Add("vbr");
            args.Add("-cq");
            args.Add(video.QualityCrf.ToString(CultureInfo.InvariantCulture));
            args.Add("-b:v");
            args.Add("0");
            args.Add("-preset");
            args.Add("p5");
            return;
        }

        args.Add("-crf");
        args.Add(video.QualityCrf.ToString(CultureInfo.InvariantCulture));
        args.Add("-preset");
        args.Add("medium");
    }

    /// <summary>
    /// VP9 / AV1 / MPEG-4 的码率控制：这三者的质量刻度与 x264 的 CRF 不一样，
    /// 需要把界面上的「高/均衡/小体积」换算成各自的量化参数。
    /// </summary>
    private static void AppendOpenCodecRateControl(List<string> args, string encoder,
        VideoTranscodeSettings video, bool vp9, bool mpeg4)
    {
        var hasBitrate = video.TargetBitrateKbps is not null || video.MaxBitrateKbps is not null;

        if (mpeg4)
        {
            if (hasBitrate)
            {
                AppendBitrateWindow(args, video);
            }
            else
            {
                // x264 的 CRF 18 / 23 / 28 大致对应 MPEG-4 的 qscale 3 / 4 / 5。
                var qscale = Math.Clamp((int)Math.Round(video.QualityCrf / 6d), 1, 31);
                args.Add("-qscale:v");
                args.Add(qscale.ToString(CultureInfo.InvariantCulture));
            }

            return;
        }

        if (video.RateControl == VideoRateControl.Lossless)
        {
            if (vp9)
            {
                args.Add("-lossless");
                args.Add("1");
            }
            else
            {
                args.Add("-crf");
                args.Add("0");
                args.Add("-b:v");
                args.Add("0");
            }

            AppendOpenCodecSpeed(args, encoder, vp9);
            return;
        }

        if (video.RateControl is VideoRateControl.Vbr or VideoRateControl.Cbr && hasBitrate)
        {
            AppendBitrateWindow(args, video);
            AppendOpenCodecSpeed(args, encoder, vp9);
            return;
        }

        // CRF 模式：VP9 / AV1 是 0–63 量程，x264 的 18 / 23 / 28 约等于 27 / 32 / 37。
        args.Add("-crf");
        args.Add(Math.Clamp(video.QualityCrf + 9, 0, 63).ToString(CultureInfo.InvariantCulture));
        args.Add("-b:v");
        args.Add("0");
        AppendOpenCodecSpeed(args, encoder, vp9);
    }

    /// <summary>VP9 / AV1 的速度档位：软件编码很慢，默认给一个偏快的平衡档。</summary>
    private static void AppendOpenCodecSpeed(List<string> args, string encoder, bool vp9)
    {
        if (vp9)
        {
            args.Add("-row-mt");
            args.Add("1");
            args.Add("-deadline");
            args.Add("good");
            args.Add("-cpu-used");
            args.Add("2");
            return;
        }

        if (encoder == "libsvtav1")
        {
            args.Add("-preset");
            args.Add("8");
            return;
        }

        if (encoder == "libaom-av1")
        {
            args.Add("-cpu-used");
            args.Add("6");
            args.Add("-row-mt");
            args.Add("1");
        }
    }

    private static (int Target, int Max, int Buffer) BitrateWindow(VideoTranscodeSettings video)
    {
        var target = video.TargetBitrateKbps ?? video.MaxBitrateKbps!.Value;
        var max = video.RateControl == VideoRateControl.Cbr
            ? target
            : video.MaxBitrateKbps ?? (int)Math.Round(target * 1.5);
        var buffer = video.BufferSizeKbps ?? max * 2;
        return (target, max, buffer);
    }

    private static void AppendBitrateWindow(List<string> args, VideoTranscodeSettings video)
    {
        var (target, max, buffer) = BitrateWindow(video);

        args.Add("-b:v");
        args.Add($"{target}k");

        if (video.RateControl == VideoRateControl.Cbr)
        {
            args.Add("-minrate");
            args.Add($"{target}k");
        }

        args.Add("-maxrate");
        args.Add($"{max}k");
        args.Add("-bufsize");
        args.Add($"{buffer}k");
    }

    private static void AppendProfile(List<string> args, string encoder, VideoTranscodeSettings video,
        List<string> x265Params)
    {
        // VP9 / AV1 / MPEG-4 不使用 x264/x265 那套 profile / level 取值。
        if (encoder is "libvpx-vp9" or "libvpx" or "libsvtav1" or "libaom-av1" or "mpeg4")
        {
            return;
        }

        if (video.IsProRes)
        {
            args.Add("-profile:v");
            args.Add(video.Encoder switch
            {
                VideoEncoderKind.ProRes422Hq => "3",
                VideoEncoderKind.ProRes4444 => "4",
                _ => "2"
            });
            args.Add("-vendor");
            args.Add("apl0");
            return;
        }

        if (video.IsDnxHr)
        {
            args.Add("-profile:v");
            args.Add(video.Encoder == VideoEncoderKind.DnxHrHq ? "dnxhr_hq" : "dnxhr_sq");
            return;
        }

        if (video.Encoder == VideoEncoderKind.Ffv1)
        {
            return;
        }

        if (video.Profile is { Length: > 0 } profile)
        {
            args.Add("-profile:v");
            args.Add(profile);
        }

        if (video.Level is { Length: > 0 } level)
        {
            if (encoder == "libx265")
            {
                x265Params.Add("level-idc=" + level);
            }
            else
            {
                args.Add("-level");
                args.Add(level);
            }
        }
    }

    private static void AppendPixelFormat(List<string> args, string encoder, VideoTranscodeSettings video)
    {
        var pixelFormat = video.PixelFormat;

        if (video.IsProRes)
        {
            pixelFormat = video.Encoder == VideoEncoderKind.ProRes4444 ? "yuva444p10le" : "yuv422p10le";
        }
        else if (video.IsDnxHr)
        {
            pixelFormat = "yuv422p";
        }
        else if (encoder == "ffv1" && pixelFormat is null)
        {
            return;
        }
        else if (pixelFormat is null && encoder is "libx264" or "libx265" or "libvpx-vp9" or "libvpx"
                     or "libsvtav1" or "libaom-av1" or "mpeg4")
        {
            // 这些编码器 + 常见播放器的最稳组合是 8bit 4:2:0。
            pixelFormat = "yuv420p";
        }

        if (pixelFormat is { Length: > 0 })
        {
            args.Add("-pix_fmt");
            args.Add(pixelFormat);
        }
    }

    private static void AppendTiming(List<string> args, VideoTranscodeSettings video)
    {
        if (video.GopSize is { } gop)
        {
            args.Add("-g");
            args.Add(gop.ToString(CultureInfo.InvariantCulture));
        }

        if (video.BFrameCount is { } bframes)
        {
            args.Add("-bf");
            args.Add(bframes.ToString(CultureInfo.InvariantCulture));
        }

        if (video.FrameRate is { } fps)
        {
            args.Add("-r");
            args.Add(fps.ToString("0.###", CultureInfo.InvariantCulture));
        }
    }

    private static void AppendFilters(List<string> args, VideoTranscodeSettings video)
    {
        var filters = new List<string>();
        var flags = video.ScaleFilter ?? "lanczos";

        if (video.CropFilter is { Length: > 0 } crop)
        {
            filters.Add(crop);
        }

        if (video.TargetWidth is { } width && video.TargetHeight is { } height)
        {
            filters.Add($"scale={width}:{height}:flags={flags}:force_original_aspect_ratio=decrease");
            filters.Add($"pad={width}:{height}:(ow-iw)/2:(oh-ih)/2");
        }
        else if (video.TargetHeight is { } onlyHeight)
        {
            filters.Add($"scale=-2:{onlyHeight}:flags={flags}");
        }

        if (filters.Count > 0)
        {
            args.Add("-vf");
            args.Add(string.Join(',', filters));
        }
    }

    private static void AppendColorTags(List<string> args, string encoder, VideoTranscodeSettings video,
        List<string> x265Params)
    {
        if (video.ColorPrimaries is { Length: > 0 } primaries)
        {
            args.Add("-color_primaries");
            args.Add(primaries);
        }

        if (video.ColorTransfer is { Length: > 0 } transfer)
        {
            args.Add("-color_trc");
            args.Add(transfer);
        }

        if (video.ColorMatrix is { Length: > 0 } matrix)
        {
            args.Add("-colorspace");
            args.Add(matrix);
        }

        if (video.ColorRange is { Length: > 0 } range)
        {
            args.Add("-color_range");
            args.Add(range);
        }

        if (encoder == "libx265" && (video.ColorTransfer is "smpte2084" or "arib-std-b67"))
        {
            x265Params.Add("hdr-opt=1");
            x265Params.Add("repeat-headers=1");
        }
    }

    private static void AppendVideoAudio(List<string> args, VideoTranscodeSettings video)
    {
        var audio = video.VideoAudio;
        if (audio is null)
        {
            return;
        }

        if (audio.IsCopy)
        {
            args.Add("-c:a");
            args.Add("copy");
            if (audio.Channels > 0)
            {
                args.Add("-ac");
                args.Add(audio.Channels.ToString(CultureInfo.InvariantCulture));
            }

            return;
        }

        var codec = audio.Codec switch
        {
            VideoAudioCodec.Ac3 => "ac3",
            VideoAudioCodec.Pcm16 => "pcm_s16le",
            VideoAudioCodec.Pcm24 => "pcm_s24le",
            VideoAudioCodec.Opus => "libopus",
            VideoAudioCodec.Mp3 => "libmp3lame",
            _ => DefaultAudioCodec(video.ContainerExtension)
        };

        args.Add("-c:a");
        args.Add(codec);

        if (codec is "aac" or "ac3" or "libopus" or "libmp3lame")
        {
            args.Add("-b:a");
            args.Add($"{audio.BitrateKbps}k");
        }

        if (audio.Channels > 0)
        {
            args.Add("-ac");
            args.Add(audio.Channels.ToString(CultureInfo.InvariantCulture));
        }
    }

    private static void AppendSubtitleTracks(List<string> args, VideoTranscodeSettings video)
    {
        // AVI / MXF 没有通用的文本字幕轨，WebM 只接受 WebVTT。
        if (video.Subtitles == SubtitleTrackMode.Remove || !video.SupportsSubtitleTracks)
        {
            args.Add("-sn");
            return;
        }

        args.Add("-c:s");
        args.Add(video.ContainerExtension switch
        {
            "mkv" => "copy",
            "webm" => "webvtt",
            _ => "mov_text"
        });
    }

    private static string DefaultAudioCodec(string extension) => extension switch
    {
        "mxf" => "pcm_s24le",
        "webm" => "libopus",
        "avi" => "libmp3lame",
        _ => "aac"
    };

    private static void AppendAudioEncoding(List<string> args, AudioEncodingSettings audio)
    {
        // 采样率/声道为空表示沿用源音频参数，不下发 -ar / -ac。
        if (audio.Channels is int channels)
        {
            args.Add("-ac");
            args.Add(channels.ToString(CultureInfo.InvariantCulture));
        }

        if (audio.SampleRate is int sampleRate)
        {
            args.Add("-ar");
            args.Add(sampleRate.ToString(CultureInfo.InvariantCulture));
        }

        if (audio.ChannelLayout is { Length: > 0 } layout)
        {
            args.Add("-ch_layout");
            args.Add(layout);
        }

        var depth = audio.BitDepth ?? 16;

        switch (audio.Format)
        {
            case AudioFormatKind.Flac:
                args.Add("-c:a");
                args.Add("flac");

                break;

            case AudioFormatKind.Mp3:
                args.Add("-c:a");
                args.Add("libmp3lame");
                args.Add("-b:a");
                args.Add($"{audio.EffectiveBitrateKbps}k");
                break;

            case AudioFormatKind.Aac:
                args.Add("-c:a");
                args.Add("aac");
                args.Add("-b:a");
                args.Add($"{audio.EffectiveBitrateKbps}k");
                args.Add("-movflags");
                args.Add("+faststart");
                break;

            case AudioFormatKind.Alac:
                args.Add("-c:a");
                args.Add("alac");
                break;

            case AudioFormatKind.Aiff:
                args.Add("-c:a");
                args.Add(depth >= 24 ? "pcm_s24be" : "pcm_s16be");
                break;

            default:
                args.Add("-c:a");
                args.Add(depth >= 32 ? "pcm_s32le" : depth >= 24 ? "pcm_s24le" : "pcm_s16le");
                break;
        }

        var sampleFormat = audio.SampleFormat
            ?? (audio.Format == AudioFormatKind.Flac ? (depth >= 24 ? "s32" : "s16") : null);

        if (sampleFormat is { Length: > 0 })
        {
            args.Add("-sample_fmt");
            args.Add(sampleFormat);
        }

        var filters = new List<string>();

        if (audio.NormalizeLoudness)
        {
            var target = audio.EffectiveLoudnessTarget.ToString(CultureInfo.InvariantCulture);
            var peak = (audio.TruePeak ?? -1.5).ToString("0.0", CultureInfo.InvariantCulture);
            var lra = (audio.LoudnessRange ?? 11).ToString(CultureInfo.InvariantCulture);
            filters.Add($"loudnorm=I={target}:TP={peak}:LRA={lra}");
        }

        if (audio.HighPassHz is { } highPass)
        {
            filters.Add($"highpass=f={highPass}");
        }

        if (audio.Limiter)
        {
            filters.Add("alimiter=limit=0.98");
        }

        if (filters.Count > 0)
        {
            args.Add("-af");
            args.Add(string.Join(',', filters));
        }
    }

    private static string ResolveEncoder(VideoEncoderKind encoder, IReadOnlySet<string>? available)
    {
        static bool Has(IReadOnlySet<string>? set, string name) => set is null || set.Contains(name);

        return encoder switch
        {
            VideoEncoderKind.HevcNvenc => Has(available, "hevc_nvenc") ? "hevc_nvenc" : "libx265",
            VideoEncoderKind.H264Nvenc => Has(available, "h264_nvenc") ? "h264_nvenc" : "libx264",
            VideoEncoderKind.HevcSoftware => "libx265",
            VideoEncoderKind.H264Software => "libx264",
            VideoEncoderKind.Vp9 => Has(available, "libvpx-vp9") ? "libvpx-vp9" : "libvpx",
            VideoEncoderKind.Av1 => Has(available, "libsvtav1") ? "libsvtav1"
                : Has(available, "libaom-av1") ? "libaom-av1" : "libsvtav1",
            VideoEncoderKind.Mpeg4 => "mpeg4",
            VideoEncoderKind.ProRes422 or VideoEncoderKind.ProRes422Hq
                or VideoEncoderKind.ProRes4444 => "prores_ks",
            VideoEncoderKind.DnxHrSq or VideoEncoderKind.DnxHrHq => "dnxhd",
            VideoEncoderKind.Ffv1 => "ffv1",
            _ => "libx264"
        };
    }

    public static IReadOnlyList<string> BuildProbe(string inputPath) => new[]
    {
        "-hide_banner", "-v", "error", "-print_format", "json", "-show_format", "-show_streams", inputPath
    };

    public static IReadOnlyList<string> BuildEncoderList() => new[]
    {
        "-hide_banner", "-v", "error", "-encoders"
    };

    public static string EscapeFilterPath(string path)
    {
        var normalized = path.Replace('\\', '/');
        normalized = normalized.Replace(":", "\\:");
        normalized = normalized.Replace("'", "\\'");
        normalized = normalized.Replace("[", "\\[");
        normalized = normalized.Replace("]", "\\]");
        return $"'{normalized}'";
    }

    private static string FormatTime(TimeSpan value)
        => value.ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);

    private static void RequireSegment(MediaJobStep step)
    {
        if (step.Start is null || step.End is null || step.End <= step.Start)
        {
            throw new ArgumentException("截取片段需要有效的起止时间", nameof(step));
        }
    }

    private static ArgumentException Missing(string name)
        => new($"步骤缺少必要参数：{name}", name);

    private static string AudioCodecName(string format) => format.ToLowerInvariant() switch
    {
        "wav" => "pcm_s16le",
        "flac" => "flac",
        "mp3" => "libmp3lame",
        "m4a" => "aac",
        "aac" => "aac",
        _ => "pcm_s16le"
    };
}