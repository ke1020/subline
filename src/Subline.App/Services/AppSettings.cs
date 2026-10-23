using Subline.Core;

namespace Subline.Services;

public sealed class AppSettings
{
    public string? Language { get; set; }

    public string? FfmpegPath { get; set; }

    public string? FfprobePath { get; set; }

    public string? ModelsRoot { get; set; }

    /// <summary>全局输出目录根；留空表示应用根目录下的 <c>output</c>。</summary>
    public string? OutputDirectory { get; set; }

    public string? PreferencesTab { get; set; }

    /// <summary>调试模式：开启后把大模型对字幕纠错/翻译的原始返回写入任务输出目录。</summary>
    public bool DebugMode { get; set; }

    public bool ProxyEnabled { get; set; }

    public string? ProxyUrl { get; set; }


    public Dictionary<string, List<string>> SectionOrder { get; set; } = new();

    public List<LlmProviderProfile> ApiProviders { get; set; } = new();

    public string? ActiveApiProviderId { get; set; }
}