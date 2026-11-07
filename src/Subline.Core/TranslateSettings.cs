namespace Subline.Core;

public enum TranslateMode
{
    /// <summary>仅纠错：修正错别字、漏字与标点，不改语言。</summary>
    Proofread,

    /// <summary>纠错后再翻译为目标语言。</summary>
    ProofreadTranslate,

    /// <summary>仅翻译：跳过纠错，直接把原文逐行翻译为目标语言。</summary>
    TranslateOnly
}

/// <summary>「字幕纠错与翻译」参数节的解析结果。</summary>
public sealed record TranslateSettings(
    TranslateMode Mode,
    string TargetLanguage,
    string PromptId,
    string ProfileId)
{
    /// <summary>本次处理是否会输出目标语言的译文（纠错+翻译、仅翻译都为 true）。</summary>
    public bool Translate => Mode != TranslateMode.Proofread;
}
