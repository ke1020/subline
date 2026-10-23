namespace Subline.Core;

public sealed record AsrSettings(
    string ModelId,
    string ModelDirectoryName,
    string Language,
    bool UseVad,
    int MaxCharsPerLine,
    bool PunctuationWriteToText = false,
    bool EnhanceSpeech = false);

public enum AsrEngineKind
{
    SenseVoice,
    Transducer
}

public readonly record struct AsrModelProfile(
    AsrEngineKind Engine,
    string DirectoryName,
    string? ModelType = null,
    string? FixedLanguage = null,
    bool NativePunctuation = false);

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

    public static IReadOnlyList<string> SupportedModelIds { get; } = new[]
    {
        SenseVoiceDirectoryName,
        ParakeetTdt06BV2
    };

    public static AsrModelProfile ResolveProfile(string modelId) =>
        IsParakeet(modelId)
            ? new AsrModelProfile(AsrEngineKind.Transducer, ParakeetDirectoryName,
                NemoTransducerModelType, "en", NativePunctuation: true)
            : new AsrModelProfile(AsrEngineKind.SenseVoice, SenseVoiceDirectoryName);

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
        || IsParakeet(modelId);

    /// <summary>
    /// 将历史别名（如 SenseVoice-Small）归一到模型清单中的实际 ID。
    /// </summary>
    public static string NormalizeModelId(string modelId) =>
        IsParakeet(modelId) ? ParakeetTdt06BV2 : SenseVoiceDirectoryName;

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