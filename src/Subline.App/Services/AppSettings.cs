using Subline.Core;

namespace Subline.Services;

public sealed class AppSettings
{
    public string? Language { get; set; }

    public string? FfmpegPath { get; set; }

    public string? FfprobePath { get; set; }

    public string? ModelsRoot { get; set; }

    /// <summary>crispasr 可执行文件路径；留空时按应用目录 tools/crispasr 与 PATH 查找。</summary>
    public string? TtsExecutablePath { get; set; }

    /// <summary>全局输出目录根；留空表示应用根目录下的 <c>output</c>。</summary>
    public string? OutputDirectory { get; set; }

    public string? PreferencesTab { get; set; }

    /// <summary>
    /// 调试模式：开启后把每个任务的执行细节（参数、ffmpeg 命令行与输出、识别分段、大模型请求与原始返回）
    /// 写入任务输出目录的 <c>{stem}.debug.log</c>，字幕纠错另存 <c>*.llm.txt</c>。
    /// </summary>
    public bool DebugMode { get; set; }

    public bool ProxyEnabled { get; set; }

    public string? ProxyUrl { get; set; }


    public Dictionary<string, List<string>> SectionOrder { get; set; } = new();

    public List<LlmProviderProfile> ApiProviders { get; set; } = new();

    public string? ActiveApiProviderId { get; set; }
}