namespace Subline.Core;

/// <summary>「字幕翻译」参数节的解析结果。</summary>
public sealed record TranslateSettings(
    string TargetLanguage,
    string ProfileId,
    string Prompt = "");
