namespace Subline.Core;

/// <summary>
/// 「视频编码」下拉与本机探测结果的交集：选项过滤、默认落点、标签键都集中在这里。
/// 转码参数区与合并页共用同一套判断，避免两边各写一遍 <c>is H264Nvenc or ...</c> 而漏掉新增平台，
/// 也避免一边筛掉了选项、另一边还留着点不到却跑不起来的硬件编码。
/// </summary>
public static class VideoEncoderChoices
{
    /// <summary>
    /// 该编码器是否可以出现在界面上：软件编码永远可用；硬件编码必须在探测结果里。
    /// <paramref name="supported"/> 为 <c>null</c> 表示探测还没跑完，先按全量显示，结果回来后再收敛。
    /// </summary>
    public static bool IsAvailable(VideoEncoderKind encoder, IReadOnlySet<VideoEncoderKind>? supported)
        => !VideoEncoders.IsHardware(encoder) || (supported?.Contains(encoder) ?? true);

    /// <summary>按探测结果过滤下拉选项；探测没完成或过滤后为空时原样返回，宁可多给也不能给空列表。</summary>
    public static IReadOnlyList<ParamOption> Filter(IReadOnlyList<ParamOption> options,
        IReadOnlySet<VideoEncoderKind>? supported)
    {
        if (supported is null || options.Count == 0)
        {
            return options;
        }

        var filtered = options
            .Where(option => IsAvailable(MediaParameterValues.ParseEncoder(option.Value), supported))
            .ToArray();

        return filtered.Length == 0 ? options : filtered;
    }

    /// <summary>本机最优的 H.264 硬件编码；一个都没有就回到 libx264（兼容性与编码速度最稳）。</summary>
    public static VideoEncoderKind Preferred(IReadOnlySet<VideoEncoderKind>? supported)
    {
        if (supported is not null)
        {
            foreach (var candidate in VideoEncoders.PlatformCandidates())
            {
                if (VideoEncoders.IsH264(candidate) && supported.Contains(candidate))
                {
                    return candidate;
                }
            }
        }

        return VideoEncoderKind.H264Software;
    }

    /// <summary>编码器在 <paramref name="options"/> 里的下标；找不到时落回 <see cref="Preferred"/>，再找不到就用 0。</summary>
    public static int IndexOf(IReadOnlyList<ParamOption> options, VideoEncoderKind encoder)
    {
        for (var index = 0; index < options.Count; index++)
        {
            if (MediaParameterValues.ParseEncoder(options[index].Value) == encoder)
            {
                return index;
            }
        }

        return 0;
    }

    /// <summary>编码器对应的选项文案键（<c>Opt.*</c>），用于「已改用 XX」这类提示。</summary>
    public static string LabelKey(VideoEncoderKind encoder) => encoder switch
    {
        VideoEncoderKind.HevcNvenc => "Opt.H265Nvenc",
        VideoEncoderKind.H264Nvenc => "Opt.H264Nvenc",
        VideoEncoderKind.H264Qsv => "Opt.H264Qsv",
        VideoEncoderKind.HevcQsv => "Opt.H265Qsv",
        VideoEncoderKind.H264Amf => "Opt.H264Amf",
        VideoEncoderKind.HevcAmf => "Opt.H265Amf",
        VideoEncoderKind.H264Videotoolbox => "Opt.H264Videotoolbox",
        VideoEncoderKind.HevcVideotoolbox => "Opt.H265Videotoolbox",
        VideoEncoderKind.H264Vaapi => "Opt.H264Vaapi",
        VideoEncoderKind.HevcVaapi => "Opt.H265Vaapi",
        VideoEncoderKind.Vp9 => "Opt.Vp9",
        VideoEncoderKind.Av1 => "Opt.Av1",
        VideoEncoderKind.Mpeg4 => "Opt.Mpeg4",
        VideoEncoderKind.ProRes422 => "Opt.ProRes422",
        VideoEncoderKind.ProRes422Hq => "Opt.ProRes422Hq",
        VideoEncoderKind.ProRes4444 => "Opt.ProRes4444",
        VideoEncoderKind.DnxHrSq => "Opt.DnxHrSq",
        VideoEncoderKind.DnxHrHq => "Opt.DnxHrHq",
        VideoEncoderKind.Ffv1 => "Opt.Ffv1",
        VideoEncoderKind.HevcSoftware => "Opt.H265Libx265",
        _ => "Opt.H264Libx264"
    };
}
