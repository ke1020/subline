namespace Subline.Core;

public sealed record AsrSettings(
    string ModelId,
    string ModelDirectoryName,
    string Language,
    bool UseVad,
    int MaxCharsPerLine);

public static class AsrModelCatalog
{
    public const string SenseVoiceSmall = "SenseVoice-Small";

    public const string SenseVoiceDirectoryName =
        "sherpa-onnx-sense-voice-zh-en-ja-ko-yue-int8-2025-09-09";

    public const string LanguageAuto = "auto";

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

    public static int ResolveMaxCharsPerLine(string label) => label switch
    {
        "中文 18 字" => 18,
        "英文 42 字" => 42,
        _ => 22
    };
}