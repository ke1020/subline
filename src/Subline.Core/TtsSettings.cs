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

/// <summary>「配音」参数节的解析结果。</summary>
public sealed record TtsSettings(
    string ModelId,
    string VoicePath,
    int SpeedPercent,
    TtsAlignMode AlignMode)
{
    /// <summary>语速倍率，用于 ffmpeg atempo。</summary>
    public double SpeedRatio => Math.Clamp(SpeedPercent / 100d, 0.5, 1.5);

    public bool HasVoice => !string.IsNullOrWhiteSpace(VoicePath);
}
