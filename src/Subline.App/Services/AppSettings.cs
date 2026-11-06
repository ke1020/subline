using Subline.Ai.Tts;
using Subline.Core;

namespace Subline.Services;

public sealed class AppSettings
{
    public string? Language { get; set; }

    public string? FfmpegPath { get; set; }

    public string? FfprobePath { get; set; }

    public string? ModelsRoot { get; set; }

    /// <summary>配音模型目录名（<c>models/</c> 下的子目录）；留空时取扫描到的第一个模型。</summary>
    public string? TtsModelId { get; set; }

    /// <summary>参考音色文件路径（.wav 或 .gguf 音色包）；配音服务启动时加载。</summary>
    public string? TtsVoicePath { get; set; }

    /// <summary>参考音频的逐字转写；qwen3-tts 这类音色克隆后端起服务时必需（<c>--ref-text</c>）。</summary>
    public string? TtsReferenceText { get; set; }

    /// <summary>
    /// CustomVoice 后端的固定音色名（<c>--voice</c> 传音色名而非 wav 路径）；
    /// 留空时使用 <see cref="TtsModelLocator.DefaultSpeaker"/>。其它后端忽略此项。
    /// </summary>
    public string? TtsSpeaker { get; set; }

    /// <summary>crispasr 识别推理设备：<c>auto</c>（默认）/ <c>cpu</c> / <c>gpu0</c>、<c>gpu1</c> …</summary>
    public string? AsrDevice { get; set; }

    /// <summary>配音引擎推理设备：<c>cpu</c> 或 <c>gpu</c>（默认，交给引擎选择 GPU 设备）。</summary>
    public string? TtsDevice { get; set; }

    /// <summary>
    /// 配音语言（<c>zh</c> / <c>en</c> / <c>ja</c> …）；留空表示由引擎按文本自行判断。
    /// 目前只有 audio.cpp 的 Ming 系列模型使用，crispasr 忽略。
    /// </summary>
    public string? TtsLanguage { get; set; }

    /// <summary>全局输出目录根；留空表示应用根目录下的 <c>output</c>。</summary>
    public string? OutputDirectory { get; set; }

    /// <summary>字幕样式默认值（字体、字号、颜色、描边、位置）；为空表示使用内置默认样式。</summary>
    public SubtitleStyle? SubtitleStyle { get; set; }

    /// <summary>全局水印设置（Logo / 文字 / 位置 / 透明度），音视频合并任务默认套用。</summary>
    public WatermarkSettings? Watermark { get; set; }

    public string? PreferencesTab { get; set; }

    /// <summary>
    /// 是否已经向用户解释过「关闭窗口只是收进托盘」。
    /// 只在首次关闭时弹一次说明，避免每次关闭都打断（U2）。
    /// </summary>
    public bool TrayHintShown { get; set; }

    /// <summary>侧栏宽度（像素），由分隔条拖拽写入；0 表示用默认值（U9）。</summary>
    public double SidebarWidthPx { get; set; }

    /// <summary>检查器宽度（像素），同上。</summary>
    public double InspectorWidthPx { get; set; }

    /// <summary>字幕编辑器的「字幕列表」列宽（像素）；0 表示默认 400（U16）。</summary>
    public double SubtitleEditorCueWidthPx { get; set; }

    /// <summary>字幕编辑器的时间轴高度（像素）；0 表示默认 118（U16）。</summary>
    public double SubtitleEditorTimelineHeightPx { get; set; }

    /// <summary>字幕编辑器的时间轴是否收起：收起后只留一次点击就能展开（U16）。</summary>
    public bool SubtitleEditorTimelineCollapsed { get; set; }

    /// <summary>时间轴拖拽是否吸附到相邻字幕边界；默认开启（U17）。</summary>
    public bool SubtitleEditorSnapEnabled { get; set; } = true;

    /// <summary>
    /// 字幕编辑器窗口配色（U20）：<c>cool</c>（青蓝相近色，默认）/ <c>charcoal</c>（中性炭黑提亮一档）。
    /// 存字符串而不是枚举，免得为它给全局 JSON 选项加转换器。
    /// </summary>
    public string? SubtitleEditorPalette { get; set; }

    /// <summary>字幕编辑器窗口尺寸（逻辑像素）；0 表示还没记录过，首次打开按默认尺寸居中。</summary>
    public double SubtitleEditorWindowWidthPx { get; set; }

    public double SubtitleEditorWindowHeightPx { get; set; }

    /// <summary>字幕编辑器窗口左上角（屏幕物理像素）；null 表示还没记录过。</summary>
    public int? SubtitleEditorWindowLeftPx { get; set; }

    public int? SubtitleEditorWindowTopPx { get; set; }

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