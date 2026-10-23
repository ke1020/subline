namespace Subline.Core;

public enum TranslateMode
{
    /// <summary>仅纠错：修正错别字、漏字与标点，不改语言。</summary>
    Proofread,

    /// <summary>纠错后再翻译为目标语言。</summary>
    ProofreadTranslate
}

/// <summary>「字幕纠错与翻译」参数节的解析结果。</summary>
public sealed record TranslateSettings(
    TranslateMode Mode,
    string TargetLanguage,
    string PromptId,
    string ProfileId)
{
    public bool Translate => Mode == TranslateMode.ProofreadTranslate;
}
