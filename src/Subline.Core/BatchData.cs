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
        Set(video, "vad", "开启");
        Set(video, "maxLine", "中文 22 字");
        Set(video, "proofreadModel", "Qwen2.5-14B-Instruct");
        Set(video, "translateTarget", "English");
        Set(video, "translateModel", "Qwen2.5-14B-Instruct");
        Set(video, "ttsModel", "CosyVoice2-0.5B");
        Set(video, "voice", "女声 · 温柔叙述");
        Set(video, "speed", "100");
        Set(video, "alignMode", "混合模式（音频驱动 + 漂移 ≤15%）");
        Set(video, "bgm", "开启（-12 dB）");
        video.Segments.Add(new SegmentRange("00:00:10", "00:00:42"));
        video.Segments.Add(new SegmentRange("00:02:15", "00:02:58"));

        var audio = new ParameterSet();

        Set(audio, "format", "WAV");
        Set(audio, "sampleRate", "16000 Hz");
        Set(audio, "channels", "单声道");
        Set(audio, "normalize", "开启（-16 LUFS）");
        Set(audio, "asrModel", "SenseVoice-Small");
        Set(audio, "asrLang", "中文");
        Set(audio, "vad", "开启");
        Set(audio, "maxLine", "中文 22 字");
        Set(audio, "audioBitrate", "320");
        Set(audio, "bitDepth", "auto");
        Set(audio, "channelLayout", "keep");
        Set(audio, "sampleFmt", "auto");
        Set(audio, "truePeak", "-1.5");
        Set(audio, "lra", "11");
        Set(audio, "highpass", "off");
        Set(audio, "limiter", "off");
        Set(audio, "proofreadModel", "Qwen2.5-14B-Instruct");
        Set(audio, "translateTarget", "English");
        Set(audio, "translateModel", "Qwen2.5-14B-Instruct");
        Set(audio, "ttsModel", "CosyVoice2-0.5B");
        Set(audio, "voice", "女声 · 温柔叙述");
        Set(audio, "speed", "100");
        Set(audio, "alignMode", "混合模式（音频驱动 + 漂移 ≤15%）");
        Set(audio, "bgm", "开启（-12 dB）");
        audio.Segments.Add(new SegmentRange("00:00:05", "00:00:35"));

        var subtitle = new ParameterSet();

        Set(subtitle, "proofreadModel", "Qwen2.5-14B-Instruct");
        Set(subtitle, "translateTarget", "English");
        Set(subtitle, "translateModel", "Qwen2.5-14B-Instruct");
        Set(subtitle, "ttsModel", "CosyVoice2-0.5B");
        Set(subtitle, "voice", "女声 · 温柔叙述");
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

    public static IReadOnlyList<(BatchFileData File, FileOverrides Overrides)> CreateFiles()
    {
        var list = new List<(BatchFileData, FileOverrides)>
        {
            (new BatchFileData("v1", "旅行vlog_4K.mp4", BatchFileType.Video, "2.10 GB", "00:12:34", "3840×2160 · HEVC"), new FileOverrides()),
            (new BatchFileData("v2", "航拍素材_A001.mp4", BatchFileType.Video, "1.42 GB", "00:08:12", "3840×2160 · H.264"), new FileOverrides()),
            (new BatchFileData("v3", "访谈_主镜头.mov", BatchFileType.Video, "3.80 GB", "00:24:08", "1920×1080 · ProRes"), new FileOverrides()),
            (new BatchFileData("v4", "空镜_延时.mkv", BatchFileType.Video, "860 MB", "00:05:40", "3840×2160 · HEVC"), new FileOverrides()),
            (new BatchFileData("v5", "片头动画.mp4", BatchFileType.Video, "120 MB", "00:00:18", "1920×1080 · H.264"), new FileOverrides()),
            (new BatchFileData("a1", "旅行vlog_4K.wav", BatchFileType.Audio, "141 MB", "00:12:34", "48 kHz · 立体声"), new FileOverrides()),
            (new BatchFileData("a2", "访谈_录音.wav", BatchFileType.Audio, "265 MB", "00:24:08", "48 kHz · 单声道"), new FileOverrides()),
            (new BatchFileData("a3", "BGM_轻音乐.mp3", BatchFileType.Audio, "12 MB", "00:03:20", "44.1 kHz · 立体声"), new FileOverrides()),
            (new BatchFileData("a4", "现场环境音.m4a", BatchFileType.Audio, "48 MB", "00:06:15", "48 kHz · 立体声"), new FileOverrides()),
            (new BatchFileData("s1", "旅行vlog_zh-CN.ass", BatchFileType.Subtitle, "18 KB", "00:12:34", "42 条 · zh-CN"), new FileOverrides()),
            (new BatchFileData("s2", "访谈_中英双语.srt", BatchFileType.Subtitle, "32 KB", "00:24:08", "186 条 · zh/en"), new FileOverrides()),
            (new BatchFileData("s3", "片头字幕.ass", BatchFileType.Subtitle, "4 KB", "00:00:18", "6 条 · zh-CN"), new FileOverrides())
        };

        list[1].Item2.Values["quality"] = "高（CRF 18）";
        list[6].Item2.Values["asrLang"] = "自动检测";
        list[10].Item2.Values["ttsModel"] = "MiniMax speech-02";
        list[10].Item2.Values["translateTarget"] = "日本語";

        return list;
    }

    private static void Set(ParameterSet set, string key, string value) => set.Values[key] = value;
}