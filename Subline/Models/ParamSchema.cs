namespace Subline.Models;

public enum ParamFieldKind
{
    Select,
    Range,
    Segments
}

public sealed class ParamFieldDef
{
    public ParamFieldDef(string key, string label, ParamFieldKind kind,
        IReadOnlyList<string>? options = null, double minimum = 0, double maximum = 0)
    {
        Key = key;
        Label = label;
        Kind = kind;
        Options = options ?? Array.Empty<string>();
        Minimum = minimum;
        Maximum = maximum;
    }

    public string Key { get; }
    public string Label { get; }
    public ParamFieldKind Kind { get; }
    public IReadOnlyList<string> Options { get; }
    public double Minimum { get; }
    public double Maximum { get; }
}

public sealed class ParamSectionDef
{
    public ParamSectionDef(string opKey, string label, params ParamFieldDef[] fields)
    {
        OpKey = opKey;
        Label = label;
        Fields = fields;
    }

    public string OpKey { get; }
    public string Label { get; }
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
        new ParamSectionDef("transcode", "转码",
            Select("container", "容器", "MP4", "MKV", "MOV"),
            Select("vcodec", "视频编码", "H.264 · NVENC（硬件）", "H.265 · NVENC（硬件）", "H.264 · libx264（软件）", "ProRes 422"),
            Select("quality", "质量", "高（CRF 18）", "均衡（CRF 23）", "小体积（CRF 28）"),
            Select("scale", "分辨率", "保持原始", "1920×1080", "1280×720")),
        new ParamSectionDef("extractSegments", "片段",
            new ParamFieldDef("segments", "片段列表", ParamFieldKind.Segments)),
        new ParamSectionDef("extractAudio", "抽取音频",
            Select("audioFormat", "音频格式", "WAV", "FLAC", "MP3 320k", "AAC"),
            Select("sampleRate", "采样率", "16000 Hz", "44100 Hz", "48000 Hz"),
            Select("channels", "声道", "单声道", "立体声"))
    };

    private static readonly IReadOnlyList<ParamSectionDef> Audio = new[]
    {
        new ParamSectionDef("transcode", "转码",
            Select("format", "输出格式", "WAV", "FLAC", "MP3 320k", "AAC"),
            Select("sampleRate", "采样率", "16000 Hz", "44100 Hz", "48000 Hz"),
            Select("channels", "声道", "单声道", "立体声"),
            Select("normalize", "响度标准化", "开启（-16 LUFS）", "关闭")),
        new ParamSectionDef("extractSegments", "片段",
            new ParamFieldDef("segments", "片段列表", ParamFieldKind.Segments)),
        new ParamSectionDef("asr", "转写",
            Select("asrModel", "转写模型", "Faster-Whisper large-v3", "Whisper large-v3", "SenseVoice-Small", "Paraformer-zh", "阿里云 · 智能语音"),
            Select("asrLang", "语言", "中文", "英文", "自动检测"),
            Select("vad", "VAD 静音切分", "开启", "关闭"),
            Select("maxLine", "单行字数", "中文 22 字", "中文 18 字", "英文 42 字"))
    };

    private static readonly IReadOnlyList<ParamSectionDef> Subtitle = new[]
    {
        new ParamSectionDef("proofread", "纠错",
            Select("proofreadModel", "纠错模型", "Qwen2.5-14B-Instruct", "Qwen2.5-7B-Instruct", "DeepSeek-V3", "GPT-4o mini")),
        new ParamSectionDef("translate", "翻译",
            Select("translateTarget", "目标语言", "English", "日本語", "한국어", "Español", "Français"),
            Select("translateModel", "翻译模型", "Qwen2.5-14B-Instruct", "DeepSeek-V3", "GPT-4o mini")),
        new ParamSectionDef("tts", "配音",
            Select("ttsModel", "配音模型", "CosyVoice2-0.5B", "GPT-SoVITS", "MiniMax speech-02", "Azure Neural TTS"),
            Select("voice", "音色", "女声 · 温柔叙述", "男声 · 沉稳磁性", "男声 · 青年活力"),
            new ParamFieldDef("speed", "语速", ParamFieldKind.Range, minimum: 50, maximum: 150),
            Select("alignMode", "对齐策略", "混合模式（音频驱动 + 漂移 ≤15%）", "字幕驱动（变速压缩/拉伸）", "音频驱动（回写字幕时间轴）"),
            Select("bgm", "保留 BGM", "开启（-12 dB）", "关闭"))
    };

    private static ParamFieldDef Select(string key, string label, params string[] options)
        => new(key, label, ParamFieldKind.Select, options);
}