namespace Subline.Core;

public static class CorrectionTranslationDefaults
{
    public const string ProofreadPrompt =
        "修正语音识别文本中的错别字、同音字、漏字、重复和标点错误；保持原意、语言、说话人和时间轴不变；不要总结、扩写或翻译。只输出修正后的文本。";

    public const string TranslatePrompt =
        "先修正语音识别文本中的错别字、同音字、漏字、重复和标点错误，再在不增删信息的前提下将文本翻译为目标语言；保持原意和时间轴，使用简洁自然的口语化表达。只输出最终文本。";
}
