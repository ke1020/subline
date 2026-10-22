namespace Subline.Core;

public sealed class ModelOptions
{
    public string? ModelsRoot { get; set; }

    public string? ResolveRoot()
        => string.IsNullOrWhiteSpace(ModelsRoot) ? null : ModelsRoot.Trim();
}