namespace Subline.Core;

public enum ParamFieldKind
{
    Select,
    Range,
    Segments,
    Toggle,
    Note
}

public sealed class ParamOption
{
    public ParamOption(string value, string labelKey)
    {
        Value = value;
        LabelKey = labelKey;
    }

    public string Value { get; }
    public string LabelKey { get; }
}

public sealed class ParamFieldDef
{
    public ParamFieldDef(string key, string labelKey, ParamFieldKind kind,
        IReadOnlyList<ParamOption>? options = null, double minimum = 0, double maximum = 0)
    {
        Key = key;
        LabelKey = labelKey;
        Kind = kind;
        Options = options ?? Array.Empty<ParamOption>();
        Minimum = minimum;
        Maximum = maximum;
    }

    public string Key { get; }
    public string LabelKey { get; }
    public ParamFieldKind Kind { get; }
    public IReadOnlyList<ParamOption> Options { get; }
    public double Minimum { get; }
    public double Maximum { get; }
}

public sealed class ParamSectionDef
{
    public ParamSectionDef(string opKey, string labelKey, params ParamFieldDef[] fields)
        : this(opKey, labelKey, false, fields)
    {
    }

    public ParamSectionDef(string opKey, string labelKey, bool isAdvanced, params ParamFieldDef[] fields)
    {
        OpKey = opKey;
        LabelKey = labelKey;
        IsAdvanced = isAdvanced;
        Fields = fields;
    }

    public string OpKey { get; }
    public string LabelKey { get; }
    public bool IsAdvanced { get; }
    public IReadOnlyList<ParamFieldDef> Fields { get; }
}

public static class ParamSchema
{
    public static IReadOnlyList<ParamSectionDef> For(BatchFileType type) => type switch
    {
        BatchFileType.Video => Video,
        BatchFileType.Audio => Audio,
        _ => Subtitle
    };

    public static IReadOnlyList<string> ExecutionOrder(BatchFileType type) => type switch
    {
        BatchFileType.Video => VideoExecution,
        BatchFileType.Audio => AudioExecution,
        _ => SubtitleExecution
    };

    private static readonly string[] VideoExecution =
    {
        "extractAudio", "asr", "translate", "tts", "transcode", "extractSegments"
    };

    private static readonly string[] AudioExecution =
    {
        "asr", "translate", "tts", "transcode", "extractSegments"
    };

    private static readonly string[] SubtitleExecution =
    {
        "proofread", "translate", "tts"
    };

    private static readonly ParamSectionDef ExtractAudioSection = new("extractAudio", "Param.ExtractAudio",
        Select("audioFormat", "Param.AudioFormat",
            ("WAV", "WAV"), ("FLAC", "FLAC"), ("MP3 320k", "MP3 320k"),
            ("AAC", "AAC"), ("ALAC", "Opt.Alac"), ("AIFF", "Opt.Aiff")),
        Select("sampleRate", "Param.SampleRate",
            ("16000 Hz", "16000 Hz"), ("22050 Hz", "22050 Hz"), ("32000 Hz", "32000 Hz"),
            ("44100 Hz", "44100 Hz"), ("48000 Hz", "48000 Hz"), ("96000 Hz", "96000 Hz")),
        Select("channels", "Param.Channels",
            ("单声道", "Opt.Mono"), ("立体声", "Opt.Stereo")));

    private static readonly ParamSectionDef AsrSection = new("asr", "Param.Asr",
        Select("asrModel", "Param.AsrModel",
            ("Faster-Whisper large-v3", "Faster-Whisper large-v3"),
            ("Whisper large-v3", "Whisper large-v3"),
            ("SenseVoice-Small", "SenseVoice-Small"),
            ("Paraformer-zh", "Paraformer-zh"),
            ("阿里云 · 智能语音", "Opt.AliyunAsr")),
        Select("asrLang", "Param.Language",
            ("中文", "Opt.Chinese"), ("英文", "Opt.English"), ("自动检测", "Opt.AutoDetect")),
        Toggle("proofread", "Param.SmartProofread"));

    private static readonly ParamSectionDef ProofreadSection = new("proofread", "Param.SmartProofread",
        Select("proofreadModel", "Param.ProofreadModel",
            (MediaParameterValues.ProofreadOff, "Opt.Disabled"),
            ("Qwen2.5-14B-Instruct", "Qwen2.5-14B-Instruct"),
            ("Qwen2.5-7B-Instruct", "Qwen2.5-7B-Instruct"),
            ("DeepSeek-V3", "DeepSeek-V3"),
            ("GPT-4o mini", "GPT-4o mini")));

    private static readonly ParamSectionDef TranslateSection = new("translate", "Param.Translate",
        Select("translateTarget", "Param.TargetLanguage",
            ("English", "English"), ("日本語", "日本語"), ("한국어", "한국어"),
            ("Español", "Español"), ("Français", "Français")),
        Select("translateModel", "Param.TranslateModel",
            ("Qwen2.5-14B-Instruct", "Qwen2.5-14B-Instruct"),
            ("DeepSeek-V3", "DeepSeek-V3"),
            ("GPT-4o mini", "GPT-4o mini")));

    private static readonly ParamSectionDef TtsSection = new("tts", "Param.Tts",
        Select("ttsModel", "Param.TtsModel",
            ("CosyVoice2-0.5B", "CosyVoice2-0.5B"),
            ("GPT-SoVITS", "GPT-SoVITS"),
            ("MiniMax speech-02", "MiniMax speech-02"),
            ("Azure Neural TTS", "Azure Neural TTS")),
        Select("voice", "Param.Voice",
            ("女声 · 温柔叙述", "Opt.VoiceSoft"),
            ("男声 · 沉稳磁性", "Opt.VoiceDeep"),
            ("男声 · 青年活力", "Opt.VoiceYoung")),
        new ParamFieldDef("speed", "Param.Speed", ParamFieldKind.Range, minimum: 50, maximum: 150),
        Select("alignMode", "Param.AlignMode",
            ("混合模式（音频驱动 + 漂移 ≤15%）", "Opt.AlignHybrid"),
            ("字幕驱动（变速压缩/拉伸）", "Opt.AlignSubtitle"),
            ("音频驱动（回写字幕时间轴）", "Opt.AlignAudio")),
        Select("bgm", "Param.Bgm",
            ("开启（-12 dB）", "Opt.BgmOn"), ("关闭", "Opt.Off")));

    private static readonly ParamSectionDef VideoTranscodeSection = new("transcode", "Param.Transcode",
        Select("container", "Param.OutputFormat",
            ("MP4", "MP4"), ("MKV", "MKV"), ("MOV", "MOV"), ("MXF", "Opt.ContainerMxf")),
        Select("vcodec", "Param.VideoCodec",
            ("H.264 · NVENC（硬件）", "Opt.H264Nvenc"),
            ("H.265 · NVENC（硬件）", "Opt.H265Nvenc"),
            ("H.264 · libx264（软件）", "Opt.H264Libx264"),
            ("H.265 · libx265（软件）", "Opt.H265Libx265"),
            ("ProRes 422", "Opt.ProRes422"),
            ("ProRes 422 HQ", "Opt.ProRes422Hq"),
            ("ProRes 4444", "Opt.ProRes4444"),
            ("DNxHR SQ", "Opt.DnxHrSq"),
            ("DNxHR HQ", "Opt.DnxHrHq"),
            ("FFV1（无损）", "Opt.Ffv1")),
        Select("quality", "Param.Quality",
            ("高（CRF 18）", "Opt.HighQuality"),
            ("均衡（CRF 23）", "Opt.Balanced"),
            ("小体积（CRF 28）", "Opt.SmallSize")),
        Select("scale", "Param.Resolution",
            ("保持原始", "Opt.KeepOriginal"),
            ("3840×2160", "3840×2160"),
            ("2560×1440", "2560×1440"),
            ("1920×1080", "1920×1080"),
            ("1280×720", "1280×720"),
            ("1080×1920（竖屏）", "Opt.ScalePortrait1080"),
            ("720×1280（竖屏）", "Opt.ScalePortrait720")),
        Select("fps", "Param.FrameRate",
            ("auto", "Opt.KeepOriginal"), ("24", "24"), ("25", "25"),
            ("30", "30"), ("50", "50"), ("60", "60")),
        Select("crop", "Param.Crop",
            ("none", "Opt.KeepOriginal"), ("9:16", "Opt.Crop916"),
            ("1:1", "Opt.Crop11"), ("4:5", "Opt.Crop45")),

        Select("videoAudioCodec", "Param.VideoAudioCodec",
            ("aac", "AAC"), ("ac3", "AC-3"), ("copy", "Opt.CopySource")),
        Select("videoAudioBitrate", "Param.VideoAudioBitrate",
            ("96", "96 kbps"), ("128", "128 kbps"), ("192", "192 kbps"),
            ("256", "256 kbps"), ("320", "320 kbps")),
        Select("subtitleMode", "Param.SubtitleTrack",
            ("copy", "Opt.CopySource"), ("remove", "Opt.Remove")));

    private static readonly ParamSectionDef AudioTranscodeSection = new("transcode", "Param.Transcode",
        Select("format", "Param.OutputFormat",
            ("WAV", "WAV"), ("FLAC", "FLAC"), ("MP3 320k", "MP3 320k"),
            ("AAC", "AAC"), ("ALAC", "Opt.Alac"), ("AIFF", "Opt.Aiff")),
        Select("sampleRate", "Param.SampleRate",
            ("16000 Hz", "16000 Hz"), ("22050 Hz", "22050 Hz"), ("32000 Hz", "32000 Hz"),
            ("44100 Hz", "44100 Hz"), ("48000 Hz", "48000 Hz"), ("96000 Hz", "96000 Hz")),
        Select("channels", "Param.Channels",
            ("单声道", "Opt.Mono"), ("立体声", "Opt.Stereo")),
        Select("normalize", "Param.Normalize",
            ("开启（-16 LUFS）", "Opt.NormalizeOn"),
            ("开启（-14 LUFS）", "Opt.Normalize14"),
            ("开启（-23 LUFS / EBU R128）", "Opt.Normalize23"),
            ("关闭", "Opt.Off")),
        Select("audioBitrate", "Param.AudioBitrate",
            ("320", "320 kbps"), ("256", "256 kbps"), ("192", "192 kbps"),
            ("128", "128 kbps"), ("96", "96 kbps")));

    private static readonly ParamSectionDef SegmentsSection = new("extractSegments", "Param.Segments",
        new ParamFieldDef("segments", "Param.SegmentList", ParamFieldKind.Segments));

    private static readonly IReadOnlyList<ParamSectionDef> Video = new[]
    {
        ExtractAudioSection,
        AsrSection,
        TranslateSection,
        TtsSection,
        VideoTranscodeSection,
        SegmentsSection
    };

    private static readonly IReadOnlyList<ParamSectionDef> Audio = new[]
    {
        AsrSection,
        TranslateSection,
        TtsSection,
        AudioTranscodeSection,
        SegmentsSection
    };

    private static readonly IReadOnlyList<ParamSectionDef> Subtitle = new[]
    {
        ProofreadSection,
        TranslateSection,
        TtsSection
    };

    public static IReadOnlyList<ParamFieldDef> PunctuationFields { get; } = new[]
    {
        new ParamFieldDef("punctRestore", "Param.PunctuationRestore", ParamFieldKind.Note),
        new ParamFieldDef("punctWrite", "Param.PunctuationWrite", ParamFieldKind.Toggle)
    };

    public static IReadOnlyList<ParamFieldDef> ProofreadFields(bool configured) => new[]
    {
        new ParamFieldDef("proofreadNote",
            configured ? "Param.ProofreadHint" : "Param.ProofreadNoProvider", ParamFieldKind.Note)
    };

    private static ParamFieldDef Select(string key, string labelKey, params (string Value, string LabelKey)[] options)
        => new(key, labelKey, ParamFieldKind.Select,
            options.Select(o => new ParamOption(o.Value, o.LabelKey)).ToArray());

    private static ParamFieldDef Toggle(string key, string labelKey)
        => new(key, labelKey, ParamFieldKind.Toggle);
}