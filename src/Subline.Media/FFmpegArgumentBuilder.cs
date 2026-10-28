using System.Globalization;
using System.Text;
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

        // -vaapi_device 是全局选项，必须出现在第一个 -i 之前。
        var vaapiUpload = NeedsVaapiUpload(step);
        if (vaapiUpload)
        {
            var device = VaapiDevices.Find()
                ?? throw new VideoEncoderUnavailableException(VaapiEncoderOf(step) ?? VideoEncoderKind.H264Vaapi,
                    "vaapi（找不到 /dev/dri 渲染节点）");

            args.Add("-vaapi_device");
            args.Add(device);
        }

        args.Add("-i");
        args.Add(inputPath);

        // 内嵌 / 烧录用到的外挂字幕作为第二个输入；必须紧跟第一个 -i，避免被当作输入选项。
        if (step.Video is { NeedsSubtitleInput: true } subtitleVideo)
        {
            args.Add("-i");
            args.Add(subtitleVideo.SubtitlePath!);
        }

        switch (step.Kind)
        {
            case MediaStepKind.VideoTranscode:
                AppendVideoTranscode(args, step.Video ?? throw Missing(nameof(step.Video)), availableEncoders,
                    vaapiUpload);
                break;

            case MediaStepKind.AudioTranscode:
            case MediaStepKind.ExtractAudio:
                args.Add("-vn");
                AppendAudioEncoding(args, step.Audio ?? throw Missing(nameof(step.Audio)));
                break;

            case MediaStepKind.Merge:
                AppendMerge(args, step, availableEncoders, vaapiUpload);
                break;

            case MediaStepKind.CutSegment:
                if (step.Video is not null)
                {
                    AppendVideoTranscode(args, step.Video, availableEncoders, vaapiUpload);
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
        IReadOnlySet<string>? availableEncoders, bool vaapiUpload = false)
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
        AppendFilters(args, video, vaapiUpload);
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

    /// <summary>
    /// 音视频合并：多输入 + filter_complex。
    /// 视频滤镜顺序固定为「烧录字幕 → 文字水印 → Logo 叠加」，音频在「保留 / 替换 / 混音」间三选一。
    /// </summary>
    private static void AppendMerge(List<string> args, MediaJobStep step, IReadOnlySet<string>? availableEncoders,
        bool vaapiUpload = false)
    {
        var render = step.Merge ?? throw new ArgumentException("合并步骤缺少参数", nameof(step));
        var job = render.Job;
        var watermark = job.Watermark;

        // 额外输入：附加音轨（循环模式可无限补长）→ Logo → 外挂字幕。
        var audioIndex = -1;
        if (job.HasAudioTrack)
        {
            if (job.LoopAudio)
            {
                args.Add("-stream_loop");
                args.Add("-1");
            }

            args.Add("-i");
            args.Add(job.AudioPath!);
            audioIndex = 1;
        }

        var logoIndex = -1;
        if (watermark.HasLogo)
        {
            args.Add("-i");
            args.Add(watermark.LogoPath!);
            logoIndex = audioIndex >= 0 ? audioIndex + 1 : 1;
        }

        var subtitleIndex = -1;
        if (job.EmbedsSubtitles)
        {
            args.Add("-i");
            args.Add(job.SubtitlePath!);
            subtitleIndex = logoIndex >= 0 ? logoIndex + 1 : audioIndex >= 0 ? audioIndex + 1 : 1;
        }

        var video = MergeVideoSettings(job, render);

        // 没有画面叠加时直接 copy 视频流：换/混音轨是最常见的用法，没必要整片重编码。
        // copy 时也不要解析编码器——硬件不可用的机器照样能换音轨。
        var reencode = job.NeedsFilters;
        var encoder = reencode ? ResolveEncoder(job.Encoder, availableEncoders) : "copy";
        var x265Params = new List<string>();

        args.Add("-c:v");
        args.Add(encoder);

        if (reencode)
        {
            AppendRateControl(args, encoder, video, x265Params);
            AppendProfile(args, encoder, video, x265Params);
            AppendPixelFormat(args, encoder, video);
            AppendColorTags(args, encoder, video, x265Params);
            AppendTiming(args, video);
        }

        // 视频滤镜链：烧录字幕 → 文字水印 → Logo（Logo 需要独立输入，因此走 filter_complex）。
        // 尺寸缺失时统一按 1080p 兜底：预览侧用的是同一套兜底，两边不会出现「预览 15% 宽、成片 16px 边距」。
        var frameWidth = render.VideoWidth > 0 ? render.VideoWidth : WatermarkGeometry.FallbackWidth;
        var frameHeight = render.VideoHeight > 0 ? render.VideoHeight : WatermarkGeometry.FallbackHeight;

        var filters = new List<string>();
        if (job.BurnsSubtitles)
        {
            // 与转码页共用同一个烧录滤镜：否则合并页的字幕不吃样式，两边外观对不上。
            filters.Add(BuildSubtitleFilter(job.SubtitlePath!, job.SubtitleStyle));
        }

        var textFile = ResolveFontFile();
        if (watermark.HasText && textFile is null)
        {
            // 以前是静默跳过：成片没有水印，用户还以为是参数没生效。现在明确失败并说明原因。
            throw new WatermarkFontUnavailableException();
        }

        if (watermark.HasText && textFile is not null)
        {
            filters.Add(BuildDrawText(watermark, textFile,
                WatermarkGeometry.HorizontalMarginPixels(frameWidth, watermark.TextMarginHorizontalPercent),
                WatermarkGeometry.VerticalMarginPixels(frameHeight, watermark.TextMarginVerticalPercent),
                WatermarkGeometry.TextPixels(frameHeight, watermark.TextSize)));
        }

        var graph = new List<string>();
        string videoOut;
        if (logoIndex < 0)
        {
            if (filters.Count > 0)
            {
                graph.Add($"[0:v]{string.Join(',', filters)}[v]");
                videoOut = "[v]";
            }
            else
            {
                videoOut = "0:v";
            }
        }
        else
        {
            var logoWidth = WatermarkGeometry.LogoWidthPixels(frameWidth, watermark.LogoScalePercent);
            var scale = $"scale={logoWidth}:-1";
            var alpha = (watermark.LogoOpacityPercent / 100d).ToString("0.##", CultureInfo.InvariantCulture);
            graph.Add($"[{logoIndex}:v]format=rgba,{scale},colorchannelmixer=aa={alpha}[wm]");

            if (filters.Count > 0)
            {
                graph.Add($"[0:v]{string.Join(',', filters)}[base]");
            }

            var (x, y) = OverlayExpressions(watermark.LogoCorner,
                WatermarkGeometry.HorizontalMarginPixels(frameWidth, watermark.LogoMarginHorizontalPercent),
                WatermarkGeometry.VerticalMarginPixels(frameHeight, watermark.LogoMarginVerticalPercent));
            graph.Add($"{(filters.Count > 0 ? "[base]" : "[0:v]")}[wm]overlay={x}:{y}:format=auto[v]");
            videoOut = "[v]";
        }

        // 音频：混音需要进滤镜图，替换/保留用 -map。
        string? audioOut = null;
        if (job.HasAudioTrack && job.AudioMode == MergeAudioMode.Mix)
        {
            var sourceWeight = (job.SourceVolumePercent / 100d).ToString("0.##", CultureInfo.InvariantCulture);
            var addedWeight = (job.AddedVolumePercent / 100d).ToString("0.##", CultureInfo.InvariantCulture);
            graph.Add($"[0:a]volume={sourceWeight}[main]");
            graph.Add($"[{audioIndex}:a]volume={addedWeight}[add]");
            graph.Add("[main][add]amix=inputs=2:duration=first:dropout_transition=0[a]");
            audioOut = "[a]";
        }

        if (vaapiUpload)
        {
            var source = videoOut == "0:v" ? "[0:v]" : videoOut;
            graph.Add($"{source}{VaapiUploadFilter(video)}[hw]");
            videoOut = "[hw]";
        }

        if (graph.Count > 0)
        {
            args.Add("-filter_complex");
            args.Add(string.Join(';', graph));
        }

        args.Add("-map");
        args.Add(videoOut);

        if (audioOut is not null)
        {
            args.Add("-map");
            args.Add(audioOut);
        }
        else if (job.HasAudioTrack && job.AudioMode == MergeAudioMode.Replace)
        {
            args.Add("-map");
            args.Add($"{audioIndex}:a:0");
        }
        else
        {
            args.Add("-map");
            args.Add("0:a?");
        }

        if (subtitleIndex >= 0)
        {
            args.Add("-map");
            args.Add($"{subtitleIndex}:s:0");
            args.Add("-c:s");
            args.Add(video.SupportsSubtitleTracks
                ? video.ContainerExtension switch
                {
                    "mkv" => "copy",
                    "webm" => "webvtt",
                    _ => "mov_text"
                }
                : "copy");
        }

        AppendMergeAudioCodec(args, job);

        if (video.UseFastStart && video.SupportsFastStart)
        {
            args.Add("-movflags");
            args.Add("+faststart");
        }

        if (job.LoopAudio)
        {
            // 循环音轨是无限输入，必须由视频长度收尾。
            args.Add("-shortest");
        }

        if (reencode && encoder is "libx265" or "hevc_nvenc" && x265Params.Count > 0)
        {
            args.Add("-x265-params");
            args.Add(string.Join(':', x265Params));
        }
    }

    /// <summary>
    /// 合并步骤复用转码的参数模型：把界面参数与源视频色彩信息包成一份 <see cref="VideoTranscodeSettings"/>。
    /// 色彩三项必须带上，否则 HDR 源重编码后没有标签，播放器按 BT.709 解释就会发灰；
    /// 10bit 只在软件编码器上强制保位深（硬件编码器的 10bit 输入格式各家不一，硬塞会直接失败）。
    /// </summary>
    private static VideoTranscodeSettings MergeVideoSettings(MergeJob job, MergeRenderSettings render)
    {
        var softwareTenBit = render.BitDepth is >= 10 && job.Encoder is VideoEncoderKind.HevcSoftware or VideoEncoderKind.Av1
            or VideoEncoderKind.Vp9;

        return new VideoTranscodeSettings(
            job.ContainerExtension,
            job.Encoder,
            job.QualityCrf,
            null,
            null,
            PixelFormat: softwareTenBit ? "yuv420p10le" : null,
            ColorPrimaries: render.ColorPrimaries,
            ColorTransfer: render.ColorTransfer,
            ColorMatrix: render.ColorMatrix);
    }

    private static void AppendMergeAudioCodec(List<string> args, MergeJob job)
    {
        if (!job.HasAudioTrack || job.AudioMode == MergeAudioMode.Keep)
        {
            args.Add("-c:a");
            args.Add("copy");
            return;
        }

        var codec = DefaultAudioCodec(job.ContainerExtension);
        args.Add("-c:a");
        args.Add(codec);
        args.Add("-b:a");
        args.Add(codec == "libopus" ? "128k" : "192k");
    }

    /// <summary>drawtext 滤镜：用 fontfile + 转义后的 text，位置按九宫格换算（水平 / 垂直边距可不同）。</summary>
    private static string BuildDrawText(WatermarkSettings watermark, string fontFile,
        int horizontalMargin, int verticalMargin, int fontSize)
    {
        var color = ToFfmpegColor(watermark.TextColor, watermark.TextOpacityPercent);
        var text = EscapeDrawText(watermark.Text!.Trim());
        var (x, y) = OverlayExpressions(watermark.TextCorner, horizontalMargin, verticalMargin,
            textWidth: "tw", textHeight: "th");

        var builder = new StringBuilder();
        builder.Append("drawtext=");
        builder.Append($"fontfile={EscapeFilterPath(fontFile)}:");
        builder.Append($"text='{text}':");
        builder.Append($"fontsize={fontSize}:");
        builder.Append($"fontcolor={color}:");
        builder.Append($"x={x}:y={y}");

        if (watermark.TextBoxed)
        {
            var boxAlpha = (Math.Clamp(watermark.TextBoxOpacityPercent, 0, 100) / 100d)
                .ToString("0.##", CultureInfo.InvariantCulture);
            builder.Append($":box=1:boxcolor=black@{boxAlpha}:boxborderw={watermark.TextBoxPadding}");
        }

        return builder.ToString();
    }

    private static (string X, string Y) OverlayExpressions(OverlayCorner corner, int horizontal, int vertical,
        string textWidth = "w", string textHeight = "h") => corner switch
    {
        OverlayCorner.TopLeft => ($"{horizontal}", $"{vertical}"),
        OverlayCorner.TopCenter => ($"(W-{textWidth})/2", $"{vertical}"),
        OverlayCorner.TopRight => ($"W-{textWidth}-{horizontal}", $"{vertical}"),
        OverlayCorner.MiddleLeft => ($"{horizontal}", $"(H-{textHeight})/2"),
        OverlayCorner.Center => ($"(W-{textWidth})/2", $"(H-{textHeight})/2"),
        OverlayCorner.MiddleRight => ($"W-{textWidth}-{horizontal}", $"(H-{textHeight})/2"),
        OverlayCorner.BottomLeft => ($"{horizontal}", $"H-{textHeight}-{vertical}"),
        OverlayCorner.BottomCenter => ($"(W-{textWidth})/2", $"H-{textHeight}-{vertical}"),
        _ => ($"W-{textWidth}-{horizontal}", $"H-{textHeight}-{vertical}")
    };

    /// <summary>#RRGGBB → 0xRRGGBB@alpha（ffmpeg 的颜色写法）。</summary>
    private static string ToFfmpegColor(string hex, int opacityPercent)
    {
        var value = string.IsNullOrWhiteSpace(hex) ? "#FFFFFF" : hex.Trim();
        if (value.StartsWith('#'))
        {
            value = value[1..];
        }

        if (value.Length != 6)
        {
            value = "FFFFFF";
        }

        var alpha = (Math.Clamp(opacityPercent, 0, 100) / 100d).ToString("0.##", CultureInfo.InvariantCulture);
        return $"0x{value}@{alpha}";
    }

    /// <summary>drawtext 的 text 值需要转义逗号、冒号、单引号、百分号等滤镜元字符。</summary>
    private static string EscapeDrawText(string text)
    {
        var builder = new StringBuilder(text.Length + 8);
        foreach (var ch in text.Replace("\r", " ").Replace("\n", " "))
        {
            if (ch is '\\' or '\'' or ':' or ',' or '%' or '[' or ']' or ';')
            {
                builder.Append('\\');
            }

            builder.Append(ch);
        }

        return builder.ToString();
    }

    /// <summary>
    /// 文字水印需要字体文件：按平台给出候选，<b>CJK 字体必须排在前面</b>——
    /// Linux 上把 DejaVuSans 放首位会让中文水印整行变方框。全部缺失时返回 null，由调用方报错。
    /// </summary>
    public static string? ResolveFontFile()
    {
        var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);

        string[] candidates = OperatingSystem.IsWindows()
            ? new[]
            {
                Path.Combine(fonts, "msyh.ttc"),
                Path.Combine(fonts, "msyhbd.ttc"),
                Path.Combine(fonts, "simhei.ttf"),
                Path.Combine(fonts, "simsun.ttc"),
                Path.Combine(fonts, "arial.ttf")
            }
            : OperatingSystem.IsMacOS()
                ? new[]
                {
                    "/System/Library/Fonts/PingFang.ttc",
                    "/System/Library/Fonts/Hiragino Sans GB.ttc",
                    "/System/Library/Fonts/STHeiti Light.ttc",
                    "/System/Library/Fonts/Supplemental/Arial Unicode.ttf",
                    "/System/Library/Fonts/Supplemental/Arial.ttf"
                }
                : new[]
                {
                    // 常见发行版的 Noto CJK 命名各不相同，路径多给几条。
                    "/usr/share/fonts/opentype/noto/NotoSansCJK-Regular.ttc",
                    "/usr/share/fonts/opentype/noto/NotoSansCJKsc-Regular.otf",
                    "/usr/share/fonts/truetype/noto/NotoSansCJK-Regular.ttc",
                    "/usr/share/fonts/noto-cjk/NotoSansCJK-Regular.ttc",
                    "/usr/share/fonts/google-noto-cjk/NotoSansCJK-Regular.ttc",
                    "/usr/share/fonts/truetype/wqy/wqy-zenhei.ttc",
                    "/usr/share/fonts/wenquanyi/wqy-zenhei/wqy-zenhei.ttc",
                    "/usr/share/fonts/truetype/wqy/wqy-microhei.ttc",
                    // 兜底：只有拉丁字形，中文会变方框，但至少水印不丢。
                    "/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf"
                };

        return candidates.FirstOrDefault(File.Exists);
    }

    private static void AppendRateControl(List<string> args, string encoder, VideoTranscodeSettings video,
        List<string> x265Params)
    {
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

        // 硬件编码器各家的码控参数互不通用（nvenc 是 -cq、qsv 是 -global_quality、
        // amf 是 -qp_i、videotoolbox 是 -q:v、vaapi 是 -qp），整套单独分发。
        if (IsHardwareEncoder(encoder))
        {
            AppendHardwareRateControl(args, encoder, video);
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
        }

        if (video.RateControl is VideoRateControl.Vbr or VideoRateControl.Cbr
            && (video.TargetBitrateKbps is not null || video.MaxBitrateKbps is not null))
        {
            var (_, max, buffer) = BitrateWindow(video);
            AppendBitrateWindow(args, video);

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

        args.Add("-crf");
        args.Add(video.QualityCrf.ToString(CultureInfo.InvariantCulture));
        args.Add("-preset");
        args.Add("medium");
    }

    /// <summary>
    /// 五家硬件编码器的码控参数各写各的：nvenc 用 <c>-cq</c>、qsv 用 <c>-global_quality</c>、
    /// amf 用 <c>-qp_i/-qp_p</c>、videotoolbox 用 1-100 的 <c>-q:v</c>、vaapi 用 <c>-qp</c>。
    /// 不能拿 x264 的 <c>-crf</c> 套过来，ffmpeg 会直接报未知参数。
    /// </summary>
    private static void AppendHardwareRateControl(List<string> args, string encoder, VideoTranscodeSettings video)
    {
        var quality = video.QualityCrf.ToString(CultureInfo.InvariantCulture);
        var lossless = video.RateControl == VideoRateControl.Lossless;
        var useBitrate = video.RateControl is VideoRateControl.Vbr or VideoRateControl.Cbr
            && (video.TargetBitrateKbps is not null || video.MaxBitrateKbps is not null);

        switch (encoder)
        {
            case "h264_nvenc":
            case "hevc_nvenc":
                if (lossless)
                {
                    args.AddRange(new[] { "-rc", "constqp", "-qp", "0" });
                    return;
                }

                if (useBitrate)
                {
                    AppendBitrateWindow(args, video);
                    args.AddRange(new[] { "-rc", video.RateControl == VideoRateControl.Cbr ? "cbr" : "vbr" });
                    return;
                }

                args.AddRange(new[] { "-rc", "vbr", "-cq", quality, "-b:v", "0", "-preset", "p5" });
                return;

            case "h264_qsv":
            case "hevc_qsv":
                // QSV 的 ICQ 模式：-global_quality 0-51，数值越小质量越高，与 CRF 同向。
                if (useBitrate)
                {
                    AppendBitrateWindow(args, video);
                    return;
                }

                args.AddRange(new[]
                {
                    "-global_quality", lossless ? "1" : quality, "-preset", "veryfast"
                });
                return;

            case "h264_amf":
            case "hevc_amf":
                args.AddRange(new[] { "-quality", "balanced" });

                if (lossless)
                {
                    args.AddRange(new[] { "-rc", "cqp", "-qp_i", "0", "-qp_p", "0", "-qp_b", "0" });
                    return;
                }

                if (useBitrate)
                {
                    AppendBitrateWindow(args, video);
                    args.AddRange(new[] { "-rc", video.RateControl == VideoRateControl.Cbr ? "cbr" : "vbr_peak" });
                    return;
                }

                args.AddRange(new[] { "-rc", "cqp", "-qp_i", quality, "-qp_p", quality, "-qp_b", quality });
                return;

            case "h264_videotoolbox":
            case "hevc_videotoolbox":
                if (useBitrate)
                {
                    AppendBitrateWindow(args, video);
                    return;
                }

                // VideoToolbox 只认 1-100 的质量刻度（越大越好），按 CRF 反算。
                args.AddRange(new[] { "-q:v", VideoToolboxQuality(video.QualityCrf) });
                return;

            case "h264_vaapi":
            case "hevc_vaapi":
                if (useBitrate)
                {
                    args.AddRange(new[] { "-rc_mode", video.RateControl == VideoRateControl.Cbr ? "CBR" : "VBR" });
                    AppendBitrateWindow(args, video);
                    return;
                }

                args.AddRange(new[] { "-qp", lossless ? "0" : quality });
                return;

            default:
                args.AddRange(new[] { "-crf", quality });
                return;
        }
    }

    /// <summary>CRF（0-51，越小越好）换算成 VideoToolbox 的 1-100 质量刻度（越大越好）。</summary>
    private static string VideoToolboxQuality(int crf)
        => Math.Clamp(100 - crf * 2, 1, 100).ToString(CultureInfo.InvariantCulture);

    private static bool IsHardwareEncoder(string encoder) => encoder is "h264_nvenc" or "hevc_nvenc"
        or "h264_qsv" or "hevc_qsv" or "h264_amf" or "hevc_amf"
        or "h264_videotoolbox" or "hevc_videotoolbox" or "h264_vaapi" or "hevc_vaapi";

    private static bool IsVaapiEncoder(string encoder) => encoder is "h264_vaapi" or "hevc_vaapi";

    /// <summary>
    /// VAAPI 编码器只吃显存帧：需要 <c>-vaapi_device</c> 与滤镜链末尾的 <c>format=nv12,hwupload</c>。
    /// </summary>
    private static bool NeedsVaapiUpload(MediaJobStep step) => VaapiEncoderOf(step) is not null;

    private static VideoEncoderKind? VaapiEncoderOf(MediaJobStep step)
    {
        if (step.Video is { } video && IsVaapiEncoder(ResolveEncoderNameOrEmpty(video.Encoder)))
        {
            return video.Encoder;
        }

        if (step.Merge is { Job: var job } && job.NeedsFilters
            && IsVaapiEncoder(ResolveEncoderNameOrEmpty(job.Encoder)))
        {
            return job.Encoder;
        }

        return null;
    }

    private static string ResolveEncoderNameOrEmpty(VideoEncoderKind encoder)
        => VideoEncoders.HardwareName(encoder) ?? string.Empty;

    /// <summary>VP9 / AV1 / MPEG-4 的码率控制：这三者的质量刻度与 x264 的 CRF 不一样，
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
        // VAAPI 的输入已经是上传到显存的帧，再写 -pix_fmt 会和 hwupload 打架。
        if (IsVaapiEncoder(encoder))
        {
            return;
        }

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

    private static void AppendFilters(List<string> args, VideoTranscodeSettings video, bool vaapiUpload = false)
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

        // 烧录放在缩放之后：字幕按最终分辨率渲染，字号与首选项一致。
        if (video.Subtitles == SubtitleTrackMode.Burn && video.SubtitlePath is { Length: > 0 } subtitlePath)
        {
            filters.Add(BuildSubtitleFilter(subtitlePath, video.SubtitleBurnStyle));
        }

        if (vaapiUpload)
        {
            filters.Add(VaapiUploadFilter(video));
        }

        if (filters.Count > 0)
        {
            args.Add("-vf");
            args.Add(string.Join(',', filters));
        }
    }

    /// <summary>VAAPI 编码前把软帧传进显存；10bit 源用 p010，其余用 nv12。</summary>
    private static string VaapiUploadFilter(VideoTranscodeSettings video)
    {
        var format = video.PixelFormat is { } pixelFormat && pixelFormat.Contains("10", StringComparison.Ordinal)
            ? "p010"
            : "nv12";

        return $"format={format},hwupload";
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
        switch (video.Subtitles)
        {
            // 字幕已经烧进画面，源字幕轨不再需要。
            case SubtitleTrackMode.Burn:
                args.Add("-sn");
                return;

            // 外挂字幕内嵌：显式挑选视频 / 音频 / 新字幕轨，否则第二个输入的字幕不会被输出。
            case SubtitleTrackMode.Embed when video.NeedsSubtitleInput:
                args.Add("-map");
                args.Add("0:V?");
                args.Add("-map");
                args.Add("0:a?");
                args.Add("-map");
                args.Add("1:s:0");
                args.Add("-c:s");
                args.Add(SubtitleCodecName(video.ContainerExtension));
                return;
        }

        // AVI / MXF 没有通用的文本字幕轨，WebM 只接受 WebVTT。
        if (video.Subtitles == SubtitleTrackMode.Remove || !video.SupportsSubtitleTracks)
        {
            args.Add("-sn");
            return;
        }

        args.Add("-c:s");
        args.Add(SubtitleCodecName(video.ContainerExtension));
    }

    /// <summary>文本字幕轨编码：MKV 直接复制、WebM 用 WebVTT、其余容器用 mov_text。</summary>
    private static string SubtitleCodecName(string containerExtension) => containerExtension switch
    {
        "mkv" => "copy",
        "webm" => "webvtt",
        _ => "mov_text"
    };

    /// <summary>
    /// ffmpeg 给 SRT/VTT 这类「无样式字幕」用的内置 ASS 表头把画布定为 384×288
    /// （libavcodec 的 <c>ASS_DEFAULT_PLAYRESY</c>）。force_style 的 FontSize / MarginV
    /// 都是这个 288 画布上的像素，而我们的样式数值按 1080p 书写——
    /// 不折算的话，同一份样式烧录 SRT 会比烧录 ASS 大 3.75 倍。
    /// </summary>
    private const double LibassDefaultPlayResY = 288;

    /// <summary>烧录字幕滤镜：路径走 <see cref="EscapeFilterPath"/>，样式取首选项的字幕样式。</summary>
    private static string BuildSubtitleFilter(string path, SubtitleStyle? style)
    {
        var filter = $"subtitles={EscapeFilterPath(Path.GetFullPath(path))}";
        if (style is null)
        {
            return filter;
        }

        // ASS/SSA 源自带 PlayRes，样式数值按原意下发；SRT/VTT 需要先折到 libass 的 288 画布。
        var scale = IsStyledSubtitleSource(path)
            ? 1d
            : LibassDefaultPlayResY / SubtitleStyle.ReferenceHeight;

        // force_style 自带逗号与 &H 颜色，用单引号包裹，内部单引号再转义。
        var forceStyle = style.ToForceStyle(scale).Replace("'", "\\'");
        return $"{filter}:force_style='{forceStyle}'";
    }

    /// <summary>该字幕文件是否自带样式（ASS/SSA）。</summary>
    private static bool IsStyledSubtitleSource(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".ass" or ".ssa" => true,
        _ => false
    };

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

        // 硬件编码器不做静默降级：ffmpeg 里没有这一项就直接报错，由界面提示用户改选。
        if (VideoEncoders.HardwareName(encoder) is { } hardwareName && !Has(available, hardwareName))
        {
            throw new VideoEncoderUnavailableException(encoder, hardwareName);
        }

        return encoder switch
        {
            VideoEncoderKind.HevcNvenc => "hevc_nvenc",
            VideoEncoderKind.H264Nvenc => "h264_nvenc",
            VideoEncoderKind.H264Qsv => "h264_qsv",
            VideoEncoderKind.HevcQsv => "hevc_qsv",
            VideoEncoderKind.H264Amf => "h264_amf",
            VideoEncoderKind.HevcAmf => "hevc_amf",
            VideoEncoderKind.H264Videotoolbox => "h264_videotoolbox",
            VideoEncoderKind.HevcVideotoolbox => "hevc_videotoolbox",
            VideoEncoderKind.H264Vaapi => "h264_vaapi",
            VideoEncoderKind.HevcVaapi => "hevc_vaapi",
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

/// <summary>
/// 计划里要求的硬件编码器在这台机器上用不了（ffmpeg 没编译、或显卡 / 驱动 / 渲染节点不满足）。
/// 上层据此提示用户改选软件编码，而不是偷偷换成 <c>libx264</c> 让用户以为硬件生效了。
/// </summary>
public sealed class VideoEncoderUnavailableException : Exception
{
    public VideoEncoderUnavailableException(VideoEncoderKind encoder, string ffmpegName)
        : base($"当前环境不支持 {ffmpegName} 硬件编码")
    {
        Encoder = encoder;
        FfmpegName = ffmpegName;
    }

    public VideoEncoderKind Encoder { get; }

    public string FfmpegName { get; }
}

/// <summary>
/// 计划里有文字水印，但系统里一个可用的字体文件都没找到。
/// 以前这种情况会静默跳过 drawtext（成片没水印、用户以为参数没生效），现在必须明确报出来。
/// </summary>
public sealed class WatermarkFontUnavailableException : Exception
{
    public WatermarkFontUnavailableException()
        : base("未找到可用于文字水印的字体文件")
    {
    }
}