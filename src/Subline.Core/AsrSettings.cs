namespace Subline.Core;

public sealed record AsrSettings(
    string ModelId,
    string ModelDirectoryName,
    string Language,
    bool UseVad,
    int MaxCharsPerLine,
    bool PunctuationWriteToText = false,
    bool Proofread = false);

public static class AsrModelCatalog
{
    public const string SenseVoiceSmall = "SenseVoice-Small";

    public const string SenseVoiceDirectoryName =
        "sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2025-09-09";

    public const string LanguageAuto = "auto";

    public const int AutoMaxCharsPerLine = 0;

    public static string ResolveDirectoryName(string modelId) => SenseVoiceDirectoryName;

    public static string ResolveLanguage(string label) => label switch
    {
        "英文" => "en",
        "日语" => "ja",
        "韩语" => "ko",
        "粤语" => "yue",
        "自动检测" => LanguageAuto,
        _ => "zh"
    };
}