using Subline.Core;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Tts;

/// <summary>一个可用的本地 TTS 模型（由模型目录扫描得到）。</summary>
public sealed record TtsModelInfo(
    string Id,
    string DisplayName,
    string Backend,
    string Directory,
    string ModelPath,
    string? CodecPath);

/// <summary>配音任务输入。</summary>
public sealed record TtsRequest(
    string SourcePath,
    string OutputDirectory,
    string ExecutablePath,
    TtsModelInfo Model,
    string VoicePath,
    double SpeedRatio,
    TtsAlignMode AlignMode,
    string? FfmpegPath = null,
    IDebugTrace? Trace = null);

/// <summary>配音产物：音频为必产出，时间轴被回写时才另出字幕。</summary>
public sealed record TtsResult(
    string AudioPath,
    string? SubtitlePath,
    int CueCount,
    TimeSpan Duration,
    int StretchedCount,
    int ReflowedCount,
    int MaxDriftPercent,
    string VoiceName);

public interface ITtsService
{
    Task<TtsResult> SynthesizeAsync(TtsRequest request, IProgress<double>? progress,
        CancellationToken cancellationToken);
}
