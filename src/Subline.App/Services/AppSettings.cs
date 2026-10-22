using Subline.Core;

namespace Subline.Services;

public sealed class AppSettings
{
    public string? Language { get; set; }

    public string? FfmpegPath { get; set; }

    public string? FfprobePath { get; set; }

    public string? ModelsRoot { get; set; }

    public string? PreferencesTab { get; set; }

    public bool ProxyEnabled { get; set; }

    public string? ProxyUrl { get; set; }

    public string? PunctuationModelPath { get; set; }

    public bool PunctuationWriteToText { get; set; }

    public Dictionary<string, List<string>> SectionOrder { get; set; } = new();

    public List<LlmProviderProfile> ApiProviders { get; set; } = new();

    public string? ActiveApiProviderId { get; set; }
}