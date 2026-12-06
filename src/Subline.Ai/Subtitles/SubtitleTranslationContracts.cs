using Subline.Core.Diagnostics;

namespace Subline.Ai.Subtitles;

/// <summary>字幕翻译的输入契约。</summary>
public sealed record SubtitleTranslationRequest(
    string SourcePath,
    string OutputDirectory,
    string Prompt = "",
    string TargetLanguage = "",
    string ProfileId = "",
    bool DebugMode = false,
    IDebugTrace? Trace = null);

/// <summary>
/// 字幕翻译的产物：SRT 与纯文本各一份；调试模式下另有大模型原始返回。
/// <paramref name="RevertedCount"/> 为行数对不齐而被回退原文的字幕条数，<paramref name="BatchCount"/> 为分批数。
/// </summary>
public sealed record SubtitleTranslationResult(
    string SubtitlePath,
    string TextPath,
    int CueCount,
    int ChangedCount,
    string? DebugPath = null,
    int RevertedCount = 0,
    int BatchCount = 0);

public interface ISubtitleTranslationService
{
    Task<SubtitleTranslationResult> TranslateAsync(
        SubtitleTranslationRequest request,
        IProgress<double>? progress,
        CancellationToken cancellationToken);
}
