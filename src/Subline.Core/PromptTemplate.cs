namespace Subline.Core;

public enum PromptCategory
{
    Proofread,
    ProofreadTranslate
}

public sealed record PromptTemplate(
    string Id,
    string Name,
    PromptCategory Category,
    string Content);
