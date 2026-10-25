namespace Subline.Core;

/// <summary>配音音频与字幕时间轴的对齐策略。</summary>
public enum TtsAlignMode
{
    /// <summary>混合：漂移在阈值内变速贴齐，超出则回写字幕时间轴。</summary>
    Hybrid,

    /// <summary>字幕驱动：一律变速到字幕区间，画面节奏不变。</summary>
    Subtitle,

    /// <summary>音频驱动：保持自然语速，按实际音频回写字幕时间轴。</summary>
    Audio
}

/// <summary>
/// 「配音」参数节的解析结果。模型与参考音色属于引擎配置，统一在首选项 → 通用 → 配音引擎中设置。
/// </summary>
public sealed record TtsSettings(
    int SpeedPercent,
    TtsAlignMode AlignMode)
{
    /// <summary>语速倍率，用于 ffmpeg atempo。</summary>
    public double SpeedRatio => Math.Clamp(SpeedPercent / 100d, 0.5, 1.5);
}

/// <summary>
/// 配音引擎的推理设备：由用户手动选择 CPU 或 GPU，不再做硬件自动判断。
/// CPU 时选 cpu 构建并加 <c>--no-gpu</c>；GPU 时选 vulkan/cuda 构建，设备交给引擎自选。
/// </summary>
public readonly record struct TtsInferenceDevice(bool UseGpu)
{
    public const string SettingCpu = "cpu";

    public const string SettingGpu = "gpu";

    public static TtsInferenceDevice Cpu => new(false);

    public static TtsInferenceDevice Gpu => new(true);

    /// <summary>把设置字符串（cpu / gpu）解析成设备；缺省按 GPU 处理。</summary>
    public static TtsInferenceDevice FromSetting(string? value)
        => string.Equals(value, SettingCpu, StringComparison.OrdinalIgnoreCase) ? Cpu : Gpu;

    public string ToSetting() => UseGpu ? SettingGpu : SettingCpu;
}
