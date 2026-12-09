namespace Subline.Core;

public enum ParamFieldKind
{
    Select,

    /// <summary>可输入搜索的下拉（选项多时用，如 102 种目标语言）。</summary>
    AutoComplete,
    Range,
    Segments,
    Toggle,
    Note,

    /// <summary>自由文本 / 文件路径输入，右侧带浏览按钮（如 TTS 参考音色）。</summary>
    Text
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
        IReadOnlyList<ParamOption>? options = null, double minimum = 0, double maximum = 0,
        string? hintKey = null)
    {
        Key = key;
        LabelKey = labelKey;
        Kind = kind;
        Options = options ?? Array.Empty<ParamOption>();
        Minimum = minimum;
        Maximum = maximum;
        HintKey = hintKey;
    }

    public string Key { get; }
    public string LabelKey { get; }
    public ParamFieldKind Kind { get; }
    public IReadOnlyList<ParamOption> Options { get; }
    public double Minimum { get; }
    public double Maximum { get; }
    public string? HintKey { get; }

    /// <summary>已经本地化好的标签文本；只为「文案随数据变化」的字段准备（如单模型名）。</summary>
    public string? LabelText { get; init; }

    /// <summary>Text 字段是否多行输入（提示词等长文本用；路径仍用单行）。</summary>
    public bool IsMultiline { get; init; }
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
        "extractAudio", "asr", "transcode", "extractSegments"
    };

    private static readonly string[] AudioExecution =
    {
        "asr", "transcode", "extractSegments"
    };

    private static readonly string[] SubtitleExecution =
    {
        "translate", "tts"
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
        Select("asrLang", "Param.Language",
            ("中文", "Opt.Chinese"), ("英文", "Opt.English"), ("自动检测", "Opt.AutoDetect")),
        Select("asrFormat", "Param.SubtitleFormat",
            (SubtitleFormats.SrtValue, "SRT"), (SubtitleFormats.AssValue, "ASS"),
            (SubtitleFormats.VttValue, "VTT")),
        new ParamFieldDef("asrEnhance", "Param.SpeechEnhance", ParamFieldKind.Toggle,
            hintKey: "Param.SpeechEnhanceHint"));

    private static readonly ParamSectionDef TranslateSection = new("translate", "Param.Translate",
        // 翻译模型只发 user 消息；面板暴露目标语言与手动提示词，处理模型在页面渲染时动态注入。
        // 语言清单由 TargetLanguages 在渲染时注入（102 种，可输入搜索 + 下拉按钮展开）。
        new ParamFieldDef("translateTarget", "Param.TargetLanguage", ParamFieldKind.AutoComplete),
        new ParamFieldDef("translatePrompt", "Param.TranslatePrompt", ParamFieldKind.Text,
            hintKey: "Param.TranslatePromptHint")
        {
            IsMultiline = true
        });

    private static readonly ParamSectionDef TtsSection = new("tts", "Param.Tts",
        // 模型在参数面板里选（写入全局设置），参考音色与引擎路径在首选项 → 引擎中维护。
        new ParamFieldDef("ttsEngineNote", "Param.TtsEngineNote", ParamFieldKind.Note),
        new ParamFieldDef("speed", "Param.Speed", ParamFieldKind.Range, minimum: 50, maximum: 150),
        new ParamFieldDef("alignMode", "Param.AlignMode", ParamFieldKind.Select,
            new[]
            {
                new ParamOption(MediaParameterValues.TtsAlignHybrid, "Opt.AlignHybrid"),
                new ParamOption(MediaParameterValues.TtsAlignSubtitle, "Opt.AlignSubtitle"),
                new ParamOption(MediaParameterValues.TtsAlignAudio, "Opt.AlignAudio")
            },
            hintKey: "Param.AlignModeHint"));

    private static readonly ParamSectionDef VideoTranscodeSection = new("transcode", "Param.Transcode",
        SelectWithHint("container", "Param.OutputFormat", "Param.ContainerCompatHint",
            ("MP4", "MP4"), ("MKV", "MKV"), ("MOV", "MOV"), ("AVI", "AVI"),
            ("WebM", "WebM"), ("MXF", "Opt.ContainerMxf")),
        Select("vcodec", "Param.VideoCodec",
            ("H.264 · NVENC（硬件）", "Opt.H264Nvenc"),
            ("H.265 · NVENC（硬件）", "Opt.H265Nvenc"),
            ("H.264 · QSV（硬件）", "Opt.H264Qsv"),
            ("H.265 · QSV（硬件）", "Opt.H265Qsv"),
            ("H.264 · AMF（硬件）", "Opt.H264Amf"),
            ("H.265 · AMF（硬件）", "Opt.H265Amf"),
            ("H.264 · VideoToolbox（硬件）", "Opt.H264Videotoolbox"),
            ("H.265 · VideoToolbox（硬件）", "Opt.H265Videotoolbox"),
            ("H.264 · VAAPI（硬件）", "Opt.H264Vaapi"),
            ("H.265 · VAAPI（硬件）", "Opt.H265Vaapi"),
            ("H.264 · libx264（软件）", "Opt.H264Libx264"),
            ("H.265 · libx265（软件）", "Opt.H265Libx265"),
            ("VP9 · libvpx-vp9（软件）", "Opt.Vp9"),
            ("AV1 · libsvtav1（软件）", "Opt.Av1"),
            ("MPEG-4（Xvid 兼容）", "Opt.Mpeg4"),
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
            ("aac", "AAC"), ("ac3", "AC-3"), ("opus", "Opus"), ("mp3", "MP3"),
            ("copy", "Opt.CopySource")),
        Select("videoAudioBitrate", "Param.VideoAudioBitrate",
            ("96", "96 kbps"), ("128", "128 kbps"), ("192", "192 kbps"),
            ("256", "256 kbps"), ("320", "320 kbps")),
        Select("subtitleMode", "Param.SubtitleTrack",
            ("copy", "Opt.CopySource"), ("embed", "Opt.EmbedSubtitle"),
            ("burn", "Opt.BurnSubtitle"), ("remove", "Opt.Remove")),
        new ParamFieldDef("subtitleFile", "Param.SubtitleFile", ParamFieldKind.Text,
            hintKey: "Param.SubtitleFileHint"));

    private static readonly ParamSectionDef AudioTranscodeSection = new("transcode", "Param.Transcode",
        Select("format", "Param.OutputFormat",
            ("WAV", "WAV"), ("FLAC", "FLAC"), ("MP3 320k", "MP3 320k"),
            ("AAC", "AAC"), ("ALAC", "Opt.Alac"), ("AIFF", "Opt.Aiff")),
        // 默认沿用原音频参数：不传 -ar / -ac，交给 ffmpeg 保留源采样率与声道数。
        Select("sampleRate", "Param.SampleRate",
            (MediaParameterValues.Auto, "Opt.KeepOriginal"),
            ("16000 Hz", "16000 Hz"), ("22050 Hz", "22050 Hz"), ("32000 Hz", "32000 Hz"),
            ("44100 Hz", "44100 Hz"), ("48000 Hz", "48000 Hz"), ("96000 Hz", "96000 Hz")),
        Select("channels", "Param.Channels",
            ("keep", "Opt.KeepOriginal"), ("单声道", "Opt.Mono"), ("立体声", "Opt.Stereo")),
        Select("audioBitrate", "Param.AudioBitrate",
            ("320", "320 kbps"), ("256", "256 kbps"), ("192", "192 kbps"),
            ("128", "128 kbps"), ("96", "96 kbps")),
        Select("normalize", "Param.Normalize",
            ("关闭", "Opt.Off"),
            ("开启（-16 LUFS）", "Opt.NormalizeOn"),
            ("开启（-14 LUFS）", "Opt.Normalize14"),
            ("开启（-23 LUFS / EBU R128）", "Opt.Normalize23")));

    private static readonly ParamSectionDef SegmentsSection = new("extractSegments", "Param.Segments",
        new ParamFieldDef("segments", "Param.SegmentList", ParamFieldKind.Segments));

    private static readonly IReadOnlyList<ParamSectionDef> Video = new[]
    {
        ExtractAudioSection,
        AsrSection,
        VideoTranscodeSection,
        SegmentsSection
    };

    private static readonly IReadOnlyList<ParamSectionDef> Audio = new[]
    {
        AsrSection,
        AudioTranscodeSection,
        SegmentsSection
    };

    private static readonly IReadOnlyList<ParamSectionDef> Subtitle = new[]
    {
        TranslateSection,
        TtsSection
    };

    public static IReadOnlyList<ParamFieldDef> PunctuationFields { get; } = new[]
    {
        new ParamFieldDef("punctRestore", "Param.PunctuationRestore", ParamFieldKind.Note),
        new ParamFieldDef("punctWrite", "Param.PunctuationWrite", ParamFieldKind.Toggle)
    };

    public static IReadOnlyList<ParamFieldDef> NativePunctuationFields { get; } = new[]
    {
        new ParamFieldDef("punctNative", "Param.PunctuationNative", ParamFieldKind.Note),
        new ParamFieldDef("punctWrite", "Param.PunctuationWrite", ParamFieldKind.Toggle)
    };

    private static ParamFieldDef Select(string key, string labelKey, params (string Value, string LabelKey)[] options)
        => new(key, labelKey, ParamFieldKind.Select,
            options.Select(o => new ParamOption(o.Value, o.LabelKey)).ToArray());

    private static ParamFieldDef SelectWithHint(string key, string labelKey, string hintKey,
        params (string Value, string LabelKey)[] options)
        => new(key, labelKey, ParamFieldKind.Select,
            options.Select(o => new ParamOption(o.Value, o.LabelKey)).ToArray(), hintKey: hintKey);

    private static ParamFieldDef Toggle(string key, string labelKey)
        => new(key, labelKey, ParamFieldKind.Toggle);

    private static ParamFieldDef TextWithHint(string key, string labelKey, string hintKey)
        => new(key, labelKey, ParamFieldKind.Text, hintKey: hintKey);
}