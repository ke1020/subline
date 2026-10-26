namespace Subline.Core;

public sealed record AsrSettings(
    string ModelId,
    string ModelDirectoryName,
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

public enum AsrEngineKind
{
    SenseVoice,
    Transducer,

    /// <summary>交给 crispasr 命令行整段识别（gguf 模型，自带 VAD 与时间戳）。</summary>
    CrispAsr
}

public readonly record struct AsrModelProfile(
    AsrEngineKind Engine,
    string DirectoryName,
    string? ModelType = null,
    string? FixedLanguage = null,
    bool NativePunctuation = false);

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
    public const string SenseVoiceSmall = "SenseVoice-Small";

    public const string ParakeetTdt06BV2 = "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8";

    public const string SenseVoiceDirectoryName =
        "sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2025-09-09";

    public const string ParakeetDirectoryName =
        "sherpa-onnx-nemo-parakeet-tdt-0.6b-v2-int8";

    public const string NemoTransducerModelType = "nemo_transducer";

    public const string LanguageAuto = "auto";

    public const int AutoMaxCharsPerLine = 0;

    // crispasr 直读的 gguf 模型：id 同时就是模型目录名（<模型根目录>/asr/<id>）。
    public const string Qwen3Asr06B = "qwen3-asr-0.6b-q4_k";

    public const string Qwen3Asr17B = "qwen3-asr-1.7b-q4_k";

    public const string ParakeetTdt06BV2Crisp = "parakeet-tdt-0.6b-v2-q4_k";

    public const string ParakeetTdt06BV3Crisp = "parakeet-tdt-0.6b-v3-q4_k";

    public const string SenseVoiceSmallCrisp = "sensevoice-small-q4_k";

    public const string CohereTranscribe = "cohere-transcribe-q4_k";

    public const string NemotronStreaming = "nemotron-3.5-asr-streaming-0.6b-q4_k";

    /// <summary>强制对齐器：辅助模型，不能单独做识别，故不进可选列表。</summary>
    public const string Qwen3ForcedAligner = "qwen3-forced-aligner-0.6b-q4_k";

    /// <summary>crispasr 模型 → (固定语言, 是否自带标点)。</summary>
    private static readonly Dictionary<string, (string? Language, bool NativePunctuation)> CrispAsrModels =
        new(StringComparer.OrdinalIgnoreCase)
        {
            [Qwen3Asr06B] = (null, true),
            [Qwen3Asr17B] = (null, true),
            [CohereTranscribe] = (null, true),
            [NemotronStreaming] = ("en", true),
            [ParakeetTdt06BV2Crisp] = ("en", false),
            [ParakeetTdt06BV3Crisp] = (null, false),
            [SenseVoiceSmallCrisp] = (null, false)
        };

    public static IReadOnlyList<string> SupportedModelIds { get; } = new[]
    {
        SenseVoiceDirectoryName,
        ParakeetTdt06BV2,
        Qwen3Asr06B,
        SenseVoiceSmallCrisp,
        CohereTranscribe,
        ParakeetTdt06BV3Crisp,
        NemotronStreaming,
        Qwen3Asr17B,
        ParakeetTdt06BV2Crisp
    };

    public static AsrModelProfile ResolveProfile(string modelId)
    {
        if (TryResolveCrispAsr(modelId, out var crisp))
        {
            return crisp;
        }

        return IsParakeet(modelId)
            ? new AsrModelProfile(AsrEngineKind.Transducer, ParakeetDirectoryName,
                NemoTransducerModelType, "en", NativePunctuation: true)
            : new AsrModelProfile(AsrEngineKind.SenseVoice, SenseVoiceDirectoryName);
    }

    private static bool TryResolveCrispAsr(string? modelId, out AsrModelProfile profile)
    {
        profile = default;
        if (string.IsNullOrWhiteSpace(modelId))
        {
            return false;
        }

        foreach (var (id, capability) in CrispAsrModels)
        {
            if (!string.Equals(id, modelId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            profile = new AsrModelProfile(AsrEngineKind.CrispAsr, id,
                FixedLanguage: capability.Language, NativePunctuation: capability.NativePunctuation);
            return true;
        }

        return false;
    }

    /// <summary>是否为 crispasr 直读的 gguf 模型。</summary>
    public static bool IsCrispAsr(string? modelId) => TryResolveCrispAsr(modelId, out _);

    public static string ResolveDirectoryName(string modelId) => ResolveProfile(modelId).DirectoryName;

    public static AsrEngineKind ResolveEngineKind(string modelId) => ResolveProfile(modelId).Engine;

    public static string? ResolveModelType(string modelId) => ResolveProfile(modelId).ModelType;

    public static bool SupportsNativePunctuation(string modelId) =>
        ResolveProfile(modelId).NativePunctuation;

    public static bool DefaultPunctuationWriteToText(string modelId) =>
        SupportsNativePunctuation(modelId);

    public static bool IsParakeet(string modelId) =>
        string.Equals(modelId, ParakeetTdt06BV2, StringComparison.OrdinalIgnoreCase);

    public static bool IsSupported(string modelId) =>
        string.Equals(modelId, SenseVoiceDirectoryName, StringComparison.OrdinalIgnoreCase)
        || IsParakeet(modelId)
        || IsCrispAsr(modelId);

    /// <summary>
    /// 将历史别名（如 SenseVoice-Small）归一到模型清单中的实际 ID。
    /// </summary>
    public static string NormalizeModelId(string modelId)
    {
        if (TryResolveCrispAsr(modelId, out var profile))
        {
            return profile.DirectoryName;
        }

        return IsParakeet(modelId) ? ParakeetTdt06BV2 : SenseVoiceDirectoryName;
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
        ResolveProfile(modelId).FixedLanguage ?? ResolveLanguage(label);
}