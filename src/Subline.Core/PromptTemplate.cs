namespace Subline.Core;

public enum PromptCategory
{
    /// <summary>字幕翻译提示词。</summary>
    Translate
}

public sealed record PromptTemplate(
    string Id,
    string Name,
    PromptCategory Category,
    string Content);
