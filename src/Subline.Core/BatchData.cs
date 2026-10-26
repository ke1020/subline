namespace Subline.Core;

public sealed class BatchFileData
{
    public BatchFileData(string id, string name, BatchFileType type, string size, string duration, string info)
    {
        Id = id;
        Name = name;
        Type = type;
        Size = size;
        Duration = duration;
        Info = info;
    }

    public string Id { get; }
    public string Name { get; }
    public BatchFileType Type { get; }
    public string Size { get; }
    public string Duration { get; }
    public string Info { get; }
    public BatchStatus Status { get; init; } = BatchStatus.Pending;
    public double Progress { get; init; }
}

public static class BatchData
{
    public static Dictionary<BatchFileType, ParameterSet> CreateGroupParams()
    {
        var video = new ParameterSet();

        Set(video, "container", "MP4");
        Set(video, "vcodec", "H.264 · NVENC（硬件）");
        Set(video, "quality", "均衡（CRF 23）");
        Set(video, "scale", "保持原始");
        Set(video, "audioFormat", "WAV");
        Set(video, "sampleRate", "16000 Hz");
        Set(video, "channels", "单声道");
        Set(video, "profile", "auto");
        Set(video, "level", "auto");
        Set(video, "pixFmt", "auto");
        Set(video, "rateControl", "crf");
        Set(video, "bitrate", string.Empty);
        Set(video, "maxrate", string.Empty);
        Set(video, "bufsize", string.Empty);
        Set(video, "gop", string.Empty);
        Set(video, "bframes", string.Empty);
        Set(video, "fps", "auto");

        Set(video, "scaleFilter", "lanczos");
        Set(video, "crop", "none");
        Set(video, "colorPrimaries", "auto");
        Set(video, "colorTransfer", "auto");
        Set(video, "colorMatrix", "auto");
        Set(video, "colorRange", "auto");
        Set(video, "videoAudioCodec", "aac");
        Set(video, "videoAudioBitrate", "320");
        Set(video, "videoAudioChannels", "keep");
        Set(video, "subtitleMode", "copy");
        Set(video, "asrModel", "SenseVoice-Small");
        Set(video, "asrLang", "中文");
        Set(video, "asrFormat", SubtitleFormats.SrtValue);
        Set(video, "asrEnhance", "false");
        video.Segments.Add(new SegmentRange("00:00:10", "00:00:42"));
        video.Segments.Add(new SegmentRange("00:02:15", "00:02:58"));

        var audio = new ParameterSet();

        Set(audio, "format", "WAV");
        // 默认沿用源参数，只做容器/编码转换。
        Set(audio, "sampleRate", MediaParameterValues.Auto);
        Set(audio, "channels", "keep");
        Set(audio, "normalize", MediaParameterValues.Off);
        Set(audio, "asrModel", "SenseVoice-Small");
        Set(audio, "asrLang", "中文");
        Set(audio, "asrFormat", SubtitleFormats.SrtValue);
        Set(audio, "asrEnhance", "false");

        Set(audio, "audioBitrate", "320");
        Set(audio, "bitDepth", "auto");
        Set(audio, "channelLayout", "keep");
        Set(audio, "sampleFmt", "auto");
        Set(audio, "truePeak", "-1.5");
        Set(audio, "lra", "11");
        Set(audio, "highpass", "off");
        Set(audio, "limiter", "off");
        audio.Segments.Add(new SegmentRange("00:00:05", "00:00:35"));

        var subtitle = new ParameterSet();

        Set(subtitle, "translateMode", MediaParameterValues.TranslateModeProofread);
        Set(subtitle, "translateTarget", "English");
        Set(subtitle, "speed", "100");
        Set(subtitle, "alignMode", "混合模式（音频驱动 + 漂移 ≤15%）");
        Set(subtitle, "bgm", "开启（-12 dB）");

        return new Dictionary<BatchFileType, ParameterSet>
        {
            [BatchFileType.Video] = video,
            [BatchFileType.Audio] = audio,
            [BatchFileType.Subtitle] = subtitle
        };
    }

    private static void Set(ParameterSet set, string key, string value) => set.Values[key] = value;
}