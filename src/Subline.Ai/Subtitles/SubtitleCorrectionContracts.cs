using Subline.Core;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Subtitles;

/// <summary>字幕纠错 / 纠错+翻译的输入契约。</summary>
public sealed record SubtitleCorrectionRequest(
    string SourcePath,
    string OutputDirectory,
    TranslateMode Mode,
    string Prompt = "",
    string TargetLanguage = "",
    string ProfileId = "",
    bool DebugMode = false,
    IDebugTrace? Trace = null);

/// <summary>
/// 字幕纠错 / 翻译的产物：SRT 与纯文本各一份；调试模式下另有大模型原始返回。
/// <paramref name="RevertedCount"/> 为行数对不齐而被回退原文的字幕条数，<paramref name="BatchCount"/> 为分批数。
/// </summary>
public sealed record SubtitleCorrectionResult(
    string SubtitlePath,
    string TextPath,
    int CueCount,
    int ChangedCount,
    string? DebugPath = null,
    int RevertedCount = 0,
    int BatchCount = 0);

public interface ISubtitleCorrectionService
{
    Task<SubtitleCorrectionResult> CorrectAsync(
        SubtitleCorrectionRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken);
}
