namespace Subline.Core;

public sealed record AsrSettings(
    string ModelId,
    string Language,
    bool UseVad,
    int MaxCharsPerLine,
    bool PunctuationWriteToText = false,
    bool EnhanceSpeech = false,
    SubtitleFormat Format = SubtitleFormat.Srt);

/// <summary>转写字幕的输出格式。</summary>
public enum SubtitleFormat
{
    Srt,
    Ass,
    Vtt
}

public static class SubtitleFormats
{
    public const string SrtValue = "SRT";

    public const string AssValue = "ASS";

    public const string VttValue = "VTT";

    /// <summary>把参数值（SRT / ASS / VTT，大小写不敏感）解析成格式；未知值按 SRT 处理。</summary>
    public static SubtitleFormat Parse(string? value)
    {
        if (string.Equals(value, AssValue, StringComparison.OrdinalIgnoreCase))
        {
            return SubtitleFormat.Ass;
        }

        return string.Equals(value, VttValue, StringComparison.OrdinalIgnoreCase)
            ? SubtitleFormat.Vtt
            : SubtitleFormat.Srt;
    }

    public static string ToValue(this SubtitleFormat format) => format switch
    {
        SubtitleFormat.Ass => AssValue,
        SubtitleFormat.Vtt => VttValue,
        _ => SrtValue
    };

    public static string Extension(this SubtitleFormat format) => format switch
    {
        SubtitleFormat.Ass => ".ass",
        SubtitleFormat.Vtt => ".vtt",
        _ => ".srt"
    };
}

/// <summary>
/// crispasr 的推理设备：默认交给引擎自选（有 GPU 时走 Vulkan/CUDA），
/// 也可以强制 CPU 或指定某块 GPU。
/// </summary>
public readonly record struct AsrInferenceDevice(bool ForceCpu, int? GpuIndex)
{
    public const string SettingAuto = "auto";

    public const string SettingCpu = "cpu";

    public static AsrInferenceDevice Auto => default;

    public static AsrInferenceDevice Cpu => new(true, null);

    public static AsrInferenceDevice Gpu(int index) => new(false, index);

    /// <summary>把设置里的字符串（auto / cpu / gpu0 / gpu1 …）解析成设备。</summary>
    public static AsrInferenceDevice FromSetting(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || string.Equals(value, SettingAuto, StringComparison.OrdinalIgnoreCase))
        {
            return Auto;
        }

        if (string.Equals(value, SettingCpu, StringComparison.OrdinalIgnoreCase))
        {
            return Cpu;
        }

        if (value.StartsWith("gpu", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(value.AsSpan(3), out var index)
            && index >= 0)
        {
            return Gpu(index);
        }

        return Auto;
    }

    /// <summary>回写成设置字符串。</summary>
    public string ToSetting() => ForceCpu
        ? SettingCpu
        : GpuIndex is { } index ? $"gpu{index}" : SettingAuto;
}

public static class AsrModelCatalog
{
    /// <summary>历史别名：早期设置与任务文件里写的是 <c>SenseVoice-Small</c>。</summary>
    public const string SenseVoiceSmall = "SenseVoice-Small";

    /// <summary>旧版 sherpa ONNX 目录名（已不再支持安装，仅用于把历史设置归一到现在可安装的模型）。</summary>
    public const string LegacySenseVoiceDirectoryName =
        "sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2025-09-09";

    /// <summary>旧版 sherpa ONNX Parakeet 目录名（同上，仅用于历史设置归一）。</summary>
    public const string LegacyParakeetDirectoryName =
        "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8";

    public const string LanguageAuto = "auto";

    public const int AutoMaxCharsPerLine = 0;

    // crispasr 直读的 gguf 模型：id 同时就是模型目录名（<模型根目录>/asr/<id>）。
    public const string Qwen3Asr06B = "qwen3-asr-0.6b-q4_k";

    public const string Qwen3Asr17B = "qwen3-asr-1.7b-q4_k";

    public const string ParakeetTdt06BV2Crisp = "parakeet-tdt-0.6b-v2-q4_k";

    public const string ParakeetTdt06BV3Crisp = "parakeet-tdt-0.6b-v3-q4_k";

    public const string SenseVoiceSmallCrisp = "sensevoice-small-q4_k";

    public const string CohereTranscribe = "cohere-transcribe-q4_k";

    /// <summary>Cohere Transcribe 2（2.15B）：14 语种、自带标点与 10 ms 词级时间戳。</summary>
    public const string CohereTranscribe2 = "cohere-transcribe-2-q4_k";

    /// <summary>Cohere Transcribe 2 Nano（0.45B）：同一套语种与时间戳，体积约为 2.0 的 1/4。</summary>
    public const string CohereTranscribe2Nano = "cohere-transcribe-2-nano-q4_k";

    /// <summary>强制对齐器：辅助模型，不能单独做识别，故不进可选列表。</summary>
    public const string Qwen3ForcedAligner = "qwen3-forced-aligner-0.6b-q4_k";

    /// <summary>历史 id → 清单里的实际模型 id（老的 sherpa 目录与别名都已废弃）。</summary>
    private static readonly Dictionary<string, string> LegacyModelIds = new(StringComparer.OrdinalIgnoreCase)
    {
        [SenseVoiceSmall] = SenseVoiceSmallCrisp,
        [LegacySenseVoiceDirectoryName] = SenseVoiceSmallCrisp,
        [LegacyParakeetDirectoryName] = ParakeetTdt06BV2Crisp
    };

    /// <summary>crispasr 模型 → (固定语言, 是否自带标点)。</summary>
    private static readonly Dictionary<string, (string? Language, bool NativePunctuation)> CrispAsrModels =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [Qwen3Asr06B] = (null, true),
            [Qwen3Asr17B] = (null, true),
            [CohereTranscribe] = (null, true),
            [CohereTranscribe2] = (null, true),
            [CohereTranscribe2Nano] = (null, true),
            [ParakeetTdt06BV2Crisp] = ("en", false),
            [ParakeetTdt06BV3Crisp] = (null, false),
            [SenseVoiceSmallCrisp] = (null, false)
        };

    /// <summary>可在界面上选择的识别模型（全部来自模型清单，需用户安装）。</summary>
    public static IReadOnlyList<string> SupportedModelIds { get; } = new[]
    {
        Qwen3Asr06B,
        SenseVoiceSmallCrisp,
        CohereTranscribe2,
        CohereTranscribe2Nano,
        // 旧版：已从下载列表隐藏，装过的仍可选、可用，避免用户被动换模型。
        CohereTranscribe,
        ParakeetTdt06BV3Crisp,
        Qwen3Asr17B,
        ParakeetTdt06BV2Crisp
    };

    /// <summary>清单里的规范 id（大小写不敏感）；不在清单里返回 <c>null</c>。</summary>
    private static string? CanonicalId(string? modelId)
    {
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return null;
        }

        var trimmed = modelId.Trim();
        foreach (var id in CrispAsrModels.Keys)
        {
            if (string.Equals(id, trimmed, StringComparison.OrdinalIgnoreCase))
            {
                return id;
            }
        }

        return null;
    }

    /// <summary>是否为 crispasr 直读的 gguf 模型（当前也是唯一支持的识别模型形态）。</summary>
    public static bool IsCrispAsr(string? modelId) => CanonicalId(modelId) is not null;

    public static bool SupportsNativePunctuation(string modelId) =>
        CanonicalId(modelId) is { } canonical && CrispAsrModels[canonical].NativePunctuation;

    public static bool DefaultPunctuationWriteToText(string modelId) =>
        SupportsNativePunctuation(modelId);

    /// <summary>Parakeet 系（v2 / v3，含历史目录名）：界面上用不同提示，语言固定为英文。</summary>
    public static bool IsParakeet(string modelId) =>
        string.Equals(modelId, ParakeetTdt06BV2Crisp, StringComparison.OrdinalIgnoreCase)
        || string.Equals(modelId, ParakeetTdt06BV3Crisp, StringComparison.OrdinalIgnoreCase)
        || string.Equals(modelId, LegacyParakeetDirectoryName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// 将历史别名/旧目录名（SenseVoice-Small、sherpa-onnx-*）归一到模型清单中的实际 ID；
    /// 未知值回退到默认模型。
    /// </summary>
    public static string NormalizeModelId(string modelId)
    {
        if (CanonicalId(modelId) is { } canonical)
        {
            return canonical;
        }

        if (!string.IsNullOrWhiteSpace(modelId)
            && LegacyModelIds.TryGetValue(modelId.Trim(), out var mapped))
        {
            return mapped;
        }

        return SenseVoiceSmallCrisp;
    }

    public static string ResolveLanguage(string label) => label switch
    {
        "英文" => "en",
        "日语" => "ja",
        "韩语" => "ko",
        "粤语" => "yue",
        "自动检测" => LanguageAuto,
        _ => "zh"
    };

    /// <summary>
    /// Parakeet TDT 0.6B v2 仅支持英文，语言需固定为 en，避免断行与标点走错分支。
    /// </summary>
    public static string ResolveLanguage(string modelId, string label) =>
        (CanonicalId(modelId) is { } canonical ? CrispAsrModels[canonical].Language : null)
        ?? ResolveLanguage(label);
}