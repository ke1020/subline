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

    /// <summary>配音模型目录名（<c>models/</c> 下的子目录）；留空时取扫描到的第一个模型。</summary>
    public string? TtsModelId { get; set; }

    /// <summary>参考音色文件路径（.wav 或 .gguf 音色包）；配音服务启动时加载。</summary>
    public string? TtsVoicePath { get; set; }

    /// <summary>参考音频的逐字转写；qwen3-tts 这类音色克隆后端起服务时必需（<c>--ref-text</c>）。</summary>
    public string? TtsReferenceText { get; set; }

    /// <summary>crispasr 识别推理设备：<c>auto</c>（默认）/ <c>cpu</c> / <c>gpu0</c>、<c>gpu1</c> …</summary>
    public string? AsrDevice { get; set; }

    /// <summary>允许引擎版本与清单不一致（默认严格校验，避免旧版参数语义漂移）。</summary>
    public bool TtsAllowEngineVersionMismatch { get; set; }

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