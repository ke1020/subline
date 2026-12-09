using Subline.Core.Diagnostics;

namespace Subline.Ai.Subtitles;

/// <summary>字幕翻译的输入契约。</summary>
public sealed record SubtitleTranslationRequest(
    string SourcePath,
    string OutputDirectory,
    string TargetLanguage = "",
    string ProfileId = "",
    string Prompt = "",
    bool DebugMode = false,
    IDebugTrace? Trace = null);

/// <summary>
/// 字幕翻译的产物：SRT 与纯文本各一份；调试模式下另有大模型原始返回。
/// <paramref name="RevertedCount"/> 为未得到有效译文而保留原文的字幕条数，
/// <paramref name="RequestCount"/> 为实际向模型提交的请求次数（逐条翻译时等于非空字幕条数）。
/// </summary>
public sealed record SubtitleTranslationResult(
    string SubtitlePath,
    string TextPath,
    int CueCount,
    int ChangedCount,
    string? DebugPath = null,
    int RevertedCount = 0,
    int RequestCount = 0);

public interface ISubtitleTranslationService
{
    Task<SubtitleTranslationResult> TranslateAsync(
        SubtitleTranslationRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken);
}
