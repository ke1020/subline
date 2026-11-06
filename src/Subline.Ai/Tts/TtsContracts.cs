using Subline.Ai.Engine;
using Subline.Core;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Tts;

/// <summary>一个可用的本地 TTS 模型（由模型目录扫描得到）。</summary>
/// <param name="Backend">
/// 引擎内的模型后端 / 模型族 id（crispasr 的 <c>--backend</c>、audio.cpp 的 <c>--family</c>）。
/// </param>
/// <param name="Engine">运行该模型的引擎 id（<see cref="EngineSpecs"/>）；默认 crispasr。</param>
public sealed record TtsModelInfo(
    string Id,
    string DisplayName,
    string Backend,
    string Directory,
    string ModelPath,
    string? CodecPath,
    string Engine = EngineSpecs.CrispAsrId);

/// <summary>
/// <c>GET /backends</c> 的解析结果。
/// 注意：这里的 <see cref="Available"/> 是**模型后端名**（indextts / whisper / …），
/// 不是计算设备（cpu / cuda / vulkan）；设备能力要看 <c>--version</c> 的 <c>ggml backends</c> 行。
/// </summary>
public sealed record TtsBackends(IReadOnlyList<string> Available, string? Active)
{
    public static TtsBackends Empty { get; } = new([], null);
}

/// <summary>配音任务输入。</summary>
public sealed record TtsRequest(
    string SourcePath,
    string OutputDirectory,
    TtsModelInfo Model,
    string VoicePath,
    double SpeedRatio,
    TtsAlignMode AlignMode,
    string? FfmpegPath = null,
    IDebugTrace? Trace = null);

/// <summary>配音产物：音频为必产出，时间轴被回写时才另出字幕。</summary>
/// <param name="TempoAvailable">
/// 变速工具（ffmpeg）是否可用。为 false 时「字幕驱动」无法把音频压/拉进字幕槽位，
/// 一律退化为音频驱动回写时间轴，调用方应把这一点告诉用户，而不是静默交付。
/// </param>
public sealed record TtsResult(
    string AudioPath,
    string? SubtitlePath,
    int CueCount,
    TimeSpan Duration,
    int StretchedCount,
    int ReflowedCount,
    int MaxDriftPercent,
    string VoiceName,
    bool TempoAvailable = true);

public interface ITtsService
{
    Task<TtsResult> SynthesizeAsync(TtsRequest request, IProgress<double>? progress,
        CancellationToken cancellationToken);
}
