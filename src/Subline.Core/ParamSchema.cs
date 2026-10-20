namespace Subline.Core;

public enum ParamFieldKind
{
    Select,
    Range,
    Segments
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
    {
        OpKey = opKey;
        LabelKey = labelKey;
        Fields = fields;
    }

    public string OpKey { get; }
    public string LabelKey { get; }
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

    private static readonly IReadOnlyList<ParamSectionDef> Video = new[]
    {
        new ParamSectionDef("transcode", "Param.Transcode",
            Select("container", "Param.Container",
                ("MP4", "MP4"), ("MKV", "MKV"), ("MOV", "MOV")),
            Select("vcodec", "Param.VideoCodec",
                ("H.264 · NVENC（硬件）", "Opt.H264Nvenc"),
                ("H.265 · NVENC（硬件）", "Opt.H265Nvenc"),
                ("H.264 · libx264（软件）", "Opt.H264Libx264"),
                ("ProRes 422", "Opt.ProRes422")),
            Select("quality", "Param.Quality",
                ("高（CRF 18）", "Opt.HighQuality"),
                ("均衡（CRF 23）", "Opt.Balanced"),
                ("小体积（CRF 28）", "Opt.SmallSize")),
            Select("scale", "Param.Resolution",
                ("保持原始", "Opt.KeepOriginal"),
                ("1920×1080", "1920×1080"),
                ("1280×720", "1280×720"))),
        new ParamSectionDef("extractSegments", "Param.Segments",
            new ParamFieldDef("segments", "Param.SegmentList", ParamFieldKind.Segments)),
        new ParamSectionDef("extractAudio", "Param.ExtractAudio",
            Select("audioFormat", "Param.AudioFormat",
                ("WAV", "WAV"), ("FLAC", "FLAC"), ("MP3 320k", "MP3 320k"), ("AAC", "AAC")),
            Select("sampleRate", "Param.SampleRate",
                ("16000 Hz", "16000 Hz"), ("44100 Hz", "44100 Hz"), ("48000 Hz", "48000 Hz")),
            Select("channels", "Param.Channels",
                ("单声道", "Opt.Mono"), ("立体声", "Opt.Stereo")))
    };

    private static readonly IReadOnlyList<ParamSectionDef> Audio = new[]
    {
        new ParamSectionDef("transcode", "Param.Transcode",
            Select("format", "Param.OutputFormat",
                ("WAV", "WAV"), ("FLAC", "FLAC"), ("MP3 320k", "MP3 320k"), ("AAC", "AAC")),
            Select("sampleRate", "Param.SampleRate",
                ("16000 Hz", "16000 Hz"), ("44100 Hz", "44100 Hz"), ("48000 Hz", "48000 Hz")),
            Select("channels", "Param.Channels",
                ("单声道", "Opt.Mono"), ("立体声", "Opt.Stereo")),
            Select("normalize", "Param.Normalize",
                ("开启（-16 LUFS）", "Opt.NormalizeOn"), ("关闭", "Opt.Off"))),
        new ParamSectionDef("extractSegments", "Param.Segments",
            new ParamFieldDef("segments", "Param.SegmentList", ParamFieldKind.Segments)),
        new ParamSectionDef("asr", "Param.Asr",
            Select("asrModel", "Param.AsrModel",
                ("Faster-Whisper large-v3", "Faster-Whisper large-v3"),
                ("Whisper large-v3", "Whisper large-v3"),
                ("SenseVoice-Small", "SenseVoice-Small"),
                ("Paraformer-zh", "Paraformer-zh"),
                ("阿里云 · 智能语音", "Opt.AliyunAsr")),
            Select("asrLang", "Param.Language",
                ("中文", "Opt.Chinese"), ("英文", "Opt.English"), ("自动检测", "Opt.AutoDetect")),
            Select("vad", "Param.Vad",
                ("开启", "Opt.On"), ("关闭", "Opt.Off")),
            Select("maxLine", "Param.MaxLine",
                ("中文 22 字", "Opt.MaxLineZh22"),
                ("中文 18 字", "Opt.MaxLineZh18"),
                ("英文 42 字", "Opt.MaxLineEn42")))
    };

    private static readonly IReadOnlyList<ParamSectionDef> Subtitle = new[]
    {
        new ParamSectionDef("proofread", "Param.Proofread",
            Select("proofreadModel", "Param.ProofreadModel",
                ("Qwen2.5-14B-Instruct", "Qwen2.5-14B-Instruct"),
                ("Qwen2.5-7B-Instruct", "Qwen2.5-7B-Instruct"),
                ("DeepSeek-V3", "DeepSeek-V3"),
                ("GPT-4o mini", "GPT-4o mini"))),
        new ParamSectionDef("translate", "Param.Translate",
            Select("translateTarget", "Param.TargetLanguage",
                ("English", "English"), ("日本語", "日本語"), ("한국어", "한국어"),
                ("Español", "Español"), ("Français", "Français")),
            Select("translateModel", "Param.TranslateModel",
                ("Qwen2.5-14B-Instruct", "Qwen2.5-14B-Instruct"),
                ("DeepSeek-V3", "DeepSeek-V3"),
                ("GPT-4o mini", "GPT-4o mini"))),
        new ParamSectionDef("tts", "Param.Tts",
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
                ("开启（-12 dB）", "Opt.BgmOn"), ("关闭", "Opt.Off")))
    };

    private static ParamFieldDef Select(string key, string labelKey, params (string Value, string LabelKey)[] options)
        => new(key, labelKey, ParamFieldKind.Select,
            options.Select(o => new ParamOption(o.Value, o.LabelKey)).ToArray());
}