using System.Diagnostics;
using System.Globalization;
using System.Text;
using Subline.Ai.Speech;
using Subline.Core;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Subtitles;

/// <summary>
/// 字幕翻译策略：
/// 1) 逐条提交：每个字幕条单独发一次请求，不把多条拼成一批；
/// 2) 每条只提交纯文本行，不传 system 消息；用户手动填写的提示词与目标语言一并发在 user 消息里；
/// 3) 模型没有给出有效译文时保留原文，并计入回退条数；
/// 4) 时间轴始终沿用源字幕，模型输出只贡献文本，绝不写出错位字幕。
/// </summary>
public sealed class SubtitleTranslationService : ISubtitleTranslationService
{
    private readonly ILlmClient _llm;

    public SubtitleTranslationService(ILlmClient llm)
    {
        _llm = llm;
    }

    public async Task<SubtitleTranslationResult> TranslateAsync(SubtitleTranslationRequest request,
        IProgress<double>? progress, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.SourcePath) || !File.Exists(request.SourcePath))
        {
            throw new FileNotFoundException("字幕源文件不存在。", request.SourcePath);
        }

        if (!SubtitleDocumentReader.Supports(request.SourcePath))
        {
            throw new NotSupportedException($"不支持的字幕格式：{Path.GetExtension(request.SourcePath)}");
        }

        if (string.IsNullOrWhiteSpace(request.ProfileId))
        {
            throw new InvalidOperationException("未选择本地翻译模型：请先在参数里选一个已安装的本地翻译模型。");
        }

        var sourceCues = await SubtitleDocumentReader.ReadAsync(request.SourcePath, cancellationToken)
            .ConfigureAwait(false);

        if (sourceCues.Count == 0)
        {
            throw new InvalidOperationException($"未能从字幕文件中解析出任何字幕行：{request.SourcePath}");
        }

        cancellationToken.ThrowIfCancellationRequested();
        progress?.Report(5);

        var trace = request.Trace;
        var stopwatch = Stopwatch.StartNew();

        trace?.Section("字幕翻译");
        trace?.Write($"源文件：{request.SourcePath}");
        trace?.Write($"目标语言：{request.TargetLanguage} · 模型："
            + (string.IsNullOrWhiteSpace(request.ProfileId) ? "(默认)" : request.ProfileId));
        trace?.Write($"字幕条数：{sourceCues.Count}（逐条翻译）");

        if (!string.IsNullOrWhiteSpace(request.Prompt))
        {
            trace?.Write($"手动提示词：{request.Prompt.Trim()}");
        }

        var debug = request.DebugMode ? new StringBuilder() : null;
        var texts = new string[sourceCues.Count];
        var changed = 0;
        var reverted = 0;
        var requestCount = 0;

        for (var index = 0; index < sourceCues.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var line = sourceCues[index].Text;

            if (string.IsNullOrWhiteSpace(line))
            {
                texts[index] = line;
            }
            else
            {
                requestCount++;

                var translated = await TranslateLineAsync(request, line, debug, index + 1,
                    sourceCues.Count, cancellationToken).ConfigureAwait(false);

                if (translated is null)
                {
                    texts[index] = line;
                    reverted++;
                    trace?.Write($"第 {index + 1}/{sourceCues.Count} 条未得到有效译文，保留原文");
                }
                else
                {
                    texts[index] = translated;
                    if (!string.Equals(translated, line, StringComparison.Ordinal))
                    {
                        changed++;
                    }
                }
            }

            progress?.Report(5 + 85d * (index + 1) / sourceCues.Count);
        }

        var outputCues = new SubtitleCue[sourceCues.Count];
        for (var i = 0; i < sourceCues.Count; i++)
        {
            outputCues[i] = sourceCues[i] with { Text = texts[i] };
        }

        var debugPath = await WriteDebugAsync(request, debug, requestCount, cancellationToken)
            .ConfigureAwait(false);

        var result = await WriteAsync(request, outputCues, changed, debugPath, cancellationToken)
            .ConfigureAwait(false);

        trace?.Write($"完成：{outputCues.Length} 条 · 请求 {requestCount} 次 · 改写 {changed} 条 · 回退 {reverted} 条"
            + $" · 耗时 {stopwatch.Elapsed.TotalSeconds:0.00}s");
        trace?.Write($"字幕已写出：{result.SubtitlePath}");

        if (debugPath is not null)
        {
            trace?.Write($"提示词与原始返回：{debugPath}");
        }

        progress?.Report(100);
        return result with { RevertedCount = reverted, RequestCount = requestCount };
    }

    /// <summary>提交单条字幕（携带用户手动填写的提示词）；返回 null 表示模型没有给出可用译文，由调用方保留原文。</summary>
    private async Task<string?> TranslateLineAsync(SubtitleTranslationRequest request, string line,
        StringBuilder? debug, int index, int total, CancellationToken cancellationToken)
    {
        var trace = request.Trace;
        var llmRequest = new LlmRequest(BuildUserPrompt(request, line));

        var stopwatch = Stopwatch.StartNew();
        var response = await _llm.CompleteAsync(llmRequest, request.ProfileId, cancellationToken)
            .ConfigureAwait(false);
        stopwatch.Stop();

        debug?.Append("\n===== cue ").Append(index).Append('/').Append(total).Append(" =====\n");
        debug?.Append("--- source ---\n").Append(line).Append('\n');
        debug?.Append("--- user prompt ---\n").Append(llmRequest.UserPrompt).Append('\n');
        debug?.Append("--- raw response ---\n").Append(response.Content).Append('\n');

        trace?.Write($"第 {index}/{total} 条 · 请求 {llmRequest.UserPrompt.Length} 字符"
            + $" · 返回 {response.Content.Length} 字符 · {stopwatch.Elapsed.TotalSeconds:0.00}s");
        trace?.Write("--- source ---\n" + line);
        trace?.Write("--- raw response ---\n" + response.Content);

        return ParseText(response.Content);
    }

    /// <summary>单条字幕的 user 消息：手动提示词（可选）+ 目标语言 + 唯一一行待翻译文本。</summary>
    private static string BuildUserPrompt(SubtitleTranslationRequest request, string line)
    {
        var builder = new StringBuilder();

        if (!string.IsNullOrWhiteSpace(request.Prompt))
        {
            builder.Append("提示词：").Append(request.Prompt.Trim()).Append("\n\n");
        }

        if (!string.IsNullOrWhiteSpace(request.TargetLanguage))
        {
            builder.Append("目标语言：").Append(request.TargetLanguage.Trim()).Append("\n\n");
        }

        builder.Append("把下面这一条字幕翻译成目标语言。只输出译文本身：")
            .Append("不要输出序号、引号、空行、多条结果或任何说明。\n\n");
        builder.Append(line);

        return builder.ToString();
    }

    /// <summary>
    /// 把单条模型输出整理成一行译文：优先取模型自带 SRT 的文本，否则按行拼接并剥离序号前缀。
    /// 输出为空返回 null。
    /// </summary>
    private static string? ParseText(string content)
    {
        var cleaned = CleanOutput(content);
        if (cleaned.Length == 0)
        {
            return null;
        }

        var parsed = SubtitleDocumentReader.Parse("output.srt", cleaned);
        if (parsed.Count > 0)
        {
            var text = NormalizeWhitespace(string.Join(' ', parsed.Select(cue => cue.Text)));
            if (text.Length > 0)
            {
                return text;
            }
        }

        var lines = cleaned.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Select(line => StripNumberPrefix(line.Trim()))
            .Where(line => line.Length > 0)
            .ToArray();

        var joined = NormalizeWhitespace(string.Join(' ', lines));
        return joined.Length == 0 ? null : joined;
    }

    /// <summary>模型偶尔把一句话断成多行，单条字幕合并成一行是安全的。</summary>
    private static string NormalizeWhitespace(string value)
        => string.Join(' ', value.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));

    /// <summary>去掉模型偶尔包在外面的 Markdown 代码块，只保留正文。</summary>
    private static string CleanOutput(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return string.Empty;
        }

        var text = content.Trim();

        if (!text.StartsWith("```", StringComparison.Ordinal))
        {
            return text;
        }

        var firstBreak = text.IndexOf('\n');
        if (firstBreak < 0)
        {
            return text.Trim('`').Trim();
        }

        text = text[(firstBreak + 1)..];
        var closing = text.LastIndexOf("```", StringComparison.Ordinal);
        return (closing >= 0 ? text[..closing] : text).Trim();
    }

    private static string StripNumberPrefix(string line)
    {
        if (line.Length < 3)
        {
            return line;
        }

        var separator = line.IndexOfAny(new[] { '.', '、', '）', ')', ':' });
        if (separator is <= 0 or > 4)
        {
            return line;
        }

        return int.TryParse(line[..separator], NumberStyles.Integer, CultureInfo.InvariantCulture, out _)
            ? line[(separator + 1)..].Trim()
            : line;
    }

    private static async Task<SubtitleTranslationResult> WriteAsync(SubtitleTranslationRequest request,
        IReadOnlyList<SubtitleCue> cues, int changed, string? debugPath, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(request.OutputDirectory);

        var stem = Path.GetFileNameWithoutExtension(request.SourcePath);
        var suffix = ResolveSuffix(request);

        var subtitlePath = Path.Combine(request.OutputDirectory, stem + suffix + ".srt");
        var textPath = Path.Combine(request.OutputDirectory, stem + suffix + ".txt");

        await SubtitleWriter.WriteAsync(subtitlePath, textPath, cues, SubtitleFormat.Srt, cancellationToken)
            .ConfigureAwait(false);

        return new SubtitleTranslationResult(subtitlePath, textPath, cues.Count, changed, debugPath);
    }

    private static string ResolveSuffix(SubtitleTranslationRequest request)
        => "." + NormalizeLanguageTag(request.TargetLanguage);

    /// <summary>
    /// 调试模式：把每条字幕的 user 消息 / 原始返回写入任务输出目录。
    /// 写盘失败不影响主流程。
    /// </summary>
    private static async Task<string?> WriteDebugAsync(SubtitleTranslationRequest request, StringBuilder? debug,
        int requestCount, CancellationToken cancellationToken)
    {
        if (debug is null)
        {
            return null;
        }

        try
        {
            Directory.CreateDirectory(request.OutputDirectory);

            var stem = Path.GetFileNameWithoutExtension(request.SourcePath);
            var path = Path.Combine(request.OutputDirectory, stem + ResolveSuffix(request) + ".llm.txt");

            var builder = new StringBuilder();
            builder.Append("# ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append('\n');
            builder.Append("# source: ").Append(request.SourcePath).Append('\n');
            builder.Append("# target: ").Append(request.TargetLanguage).Append('\n');
            builder.Append("# model: ")
                .Append(string.IsNullOrWhiteSpace(request.ProfileId) ? "(default)" : request.ProfileId)
                .Append('\n');
            builder.Append("# requests: ").Append(requestCount).Append('\n');
            builder.Append(debug);

            await File.WriteAllTextAsync(path, builder.ToString(), new UTF8Encoding(false), cancellationToken)
                .ConfigureAwait(false);

            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private static string NormalizeLanguageTag(string? targetLanguage)
    {
        var value = targetLanguage?.Trim() ?? string.Empty;

        // 新版本存的是语言编码 / 语言全称，直接按清单映射（102 种都覆盖）。
        if (TargetLanguages.ToFileTag(value) is { } catalogTag)
        {
            return catalogTag;
        }

        var known = value.ToLowerInvariant() switch
        {
            "english" or "en" => "en",
            "简体中文" or "中文" or "zh-hans" or "zh-cn" => "zh-hans",
            "繁體中文" or "繁体中文" or "zh-hant" or "zh-tw" => "zh-hant",
            "日本語" or "japanese" or "ja" => "ja",
            "한국어" or "korean" or "ko" => "ko",
            "español" or "spanish" or "es" => "es",
            "français" or "french" or "fr" => "fr",
            "deutsch" or "german" or "de" => "de",
            _ => null
        };

        if (known is not null)
        {
            return known;
        }

        var builder = new StringBuilder();
        foreach (var ch in value.Take(16))
        {
            builder.Append(char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : '-');
        }

        var tag = builder.ToString().Trim('-');
        return tag.Length == 0 ? "target" : tag;
    }
}
