using System.Diagnostics;
using System.Globalization;
using System.Text;
using Subline.Ai.Speech;
using Subline.Core;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Subtitles;

/// <summary>
/// 字幕纠错 / 翻译策略：
/// 1) 按「字符预算 + 条数预算」把整份字幕切成若干批，短字幕只有一批即一次性提交；
/// 2) 每批只提交纯文本行，system 提示词原样取自用户提示词库，代码不追加格式约束；
/// 3) 模型返回按行对齐，行数不符时追加一次「严格 N 行」要求重试；
/// 4) 仍对不齐则把该批二分后重试（ASR 字幕常被时间轴切成半句，模型容易合并成整句；
///    小批更不容易合并），直到拆到很小仍失败才回退这一小段原文；
/// 5) 时间轴始终沿用源字幕，模型输出只贡献文本，绝不写出错位字幕。
/// </summary>
public sealed class SubtitleCorrectionService : ISubtitleCorrectionService
{
    /// <summary>单批文本字符预算，超过即切下一批。</summary>
    private const int BatchCharBudget = 4000;

    /// <summary>单批字幕条数上限。</summary>
    private const int BatchCueBudget = 120;

    /// <summary>行数对不齐时的额外重试次数。</summary>
    private const int MaxAlignRetries = 1;

    /// <summary>行数对不齐时二分重试的最大深度（0 表示不拆分）。</summary>
    private const int MaxSplitDepth = 4;

    /// <summary>拆到该条数以下仍对不齐，才回退这一小段原文。</summary>
    private const int MinSplitLines = 3;

    private readonly ILlmClient _llm;

    public SubtitleCorrectionService(ILlmClient llm)
    {
        _llm = llm;
    }

    public async Task<SubtitleCorrectionResult> CorrectAsync(SubtitleCorrectionRequest request,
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

        trace?.Section("字幕纠错 / 翻译");
        trace?.Write($"源文件：{request.SourcePath}");
        trace?.Write($"模式：{request.Mode} · 目标语言：{request.TargetLanguage} · 模型："
            + (string.IsNullOrWhiteSpace(request.ProfileId) ? "(默认)" : request.ProfileId));
        trace?.Write($"字幕条数：{sourceCues.Count} · system 提示词：{ResolvePrompt(request).Length} 字符");

        var batches = BuildBatches(sourceCues);
        var debug = request.DebugMode ? new StringBuilder() : null;
        var texts = new string[sourceCues.Count];
        var changed = 0;
        var reverted = 0;

        trace?.Write($"分批：{batches.Count} 批（单批上限 {BatchCharBudget} 字符 / {BatchCueBudget} 条）");

        for (var index = 0; index < batches.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var (start, lines) = batches[index];
            var (batchReverted, batchChanged) = await CorrectRangeAsync(request, lines, start, texts, debug,
                label: $"{index + 1}/{batches.Count}", depth: 0, cancellationToken).ConfigureAwait(false);

            reverted += batchReverted;
            changed += batchChanged;

            progress?.Report(5 + 85d * (index + 1) / batches.Count);
        }

        var outputCues = new SubtitleCue[sourceCues.Count];
        for (var i = 0; i < sourceCues.Count; i++)
        {
            outputCues[i] = sourceCues[i] with { Text = texts[i] };
        }

        var debugPath = await WriteDebugAsync(request, debug, batches.Count, cancellationToken)
            .ConfigureAwait(false);

        var result = await WriteAsync(request, outputCues, changed, debugPath, cancellationToken)
            .ConfigureAwait(false);

        trace?.Write($"完成：{outputCues.Length} 条 · 改写 {changed} 条 · 回退 {reverted} 条"
            + $" · 耗时 {stopwatch.Elapsed.TotalSeconds:0.00}s");
        trace?.Write($"字幕已写出：{result.SubtitlePath}");

        if (debugPath is not null)
        {
            trace?.Write($"提示词与原始返回：{debugPath}");
        }

        progress?.Report(100);
        return result with { RevertedCount = reverted, BatchCount = batches.Count };
    }

    /// <summary>按字符预算与条数预算切批；单条超预算时该批只放这一条。</summary>
    private static List<(int Start, string[] Lines)> BuildBatches(IReadOnlyList<SubtitleCue> cues)
    {
        var batches = new List<(int Start, string[] Lines)>();
        var cursor = 0;

        while (cursor < cues.Count)
        {
            var start = cursor;
            var characters = 0;

            while (cursor < cues.Count && cursor - start < BatchCueBudget)
            {
                var length = cues[cursor].Text.Length + 1;
                if (cursor > start && characters + length > BatchCharBudget)
                {
                    break;
                }

                characters += length;
                cursor++;
            }

            var lines = new string[cursor - start];
            for (var i = 0; i < lines.Length; i++)
            {
                lines[i] = cues[start + i].Text;
            }

            batches.Add((start, lines));
        }

        return batches;
    }

    /// <summary>
    /// 处理一段连续字幕：先整段请求；行数对不齐时二分重试，成功的小段写回目标数组，
    /// 只有拆到 <see cref="MinSplitLines"/> 条以下仍失败才回退这一小段原文。
    /// </summary>
    private async Task<(int Reverted, int Changed)> CorrectRangeAsync(SubtitleCorrectionRequest request,
        string[] lines, int offset, string[] destination, StringBuilder? debug, string label, int depth,
        CancellationToken cancellationToken)
    {
        // 整批给两次机会（严格重试一次），拆分后的小段只给一次，避免调用次数爆炸。
        var attempts = depth == 0 ? MaxAlignRetries + 1 : 1;
        var parsed = await CorrectBatchAsync(request, lines, debug, label, attempts, cancellationToken)
            .ConfigureAwait(false);

        if (parsed is not null)
        {
            var changed = 0;
            for (var i = 0; i < lines.Length; i++)
            {
                destination[offset + i] = parsed[i];
                if (!string.Equals(parsed[i], lines[i], StringComparison.Ordinal))
                {
                    changed++;
                }
            }

            return (0, changed);
        }

        if (depth < MaxSplitDepth && lines.Length > MinSplitLines)
        {
            var mid = lines.Length / 2;
            request.Trace?.Write($"batch {label} 行数对不齐，拆成 {mid} + {lines.Length - mid} 行重试");

            var (leftReverted, leftChanged) = await CorrectRangeAsync(request, lines[..mid], offset, destination,
                debug, label + "a", depth + 1, cancellationToken).ConfigureAwait(false);
            var (rightReverted, rightChanged) = await CorrectRangeAsync(request, lines[mid..], offset + mid,
                destination, debug, label + "b", depth + 1, cancellationToken).ConfigureAwait(false);

            return (leftReverted + rightReverted, leftChanged + rightChanged);
        }

        Array.Copy(lines, 0, destination, offset, lines.Length);
        request.Trace?.Write($"batch {label} 行数对不齐，回退原文（{lines.Length} 条）");
        return (lines.Length, 0);
    }

    private async Task<string[]?> CorrectBatchAsync(SubtitleCorrectionRequest request, string[] lines,
        StringBuilder? debug, string label, int attempts, CancellationToken cancellationToken)
    {
        var trace = request.Trace;

        for (var attempt = 0; attempt < attempts; attempt++)
        {
            var llmRequest = new LlmRequest(
                BuildUserPrompt(request, lines, strict: attempt > 0),
                ResolvePrompt(request));

            var stopwatch = Stopwatch.StartNew();
            var response = string.IsNullOrWhiteSpace(request.ProfileId)
                ? await _llm.CompleteAsync(llmRequest, cancellationToken).ConfigureAwait(false)
                : await _llm.CompleteAsync(llmRequest, request.ProfileId, cancellationToken)
                    .ConfigureAwait(false);
            stopwatch.Stop();

            debug?.Append("\n===== batch ").Append(label)
                .Append(" · attempt ").Append(attempt + 1).Append(" =====\n");
            debug?.Append("--- user prompt ---\n").Append(llmRequest.UserPrompt).Append('\n');
            debug?.Append("--- raw response ---\n").Append(response.Content).Append('\n');

            trace?.Write($"batch {label} · attempt {attempt + 1} · {lines.Length} 行"
                + $" · 请求 {llmRequest.UserPrompt.Length} 字符 · 返回 {response.Content.Length} 字符"
                + $" · {stopwatch.Elapsed.TotalSeconds:0.00}s");
            trace?.Write("--- user prompt ---\n" + llmRequest.UserPrompt);
            trace?.Write("--- raw response ---\n" + response.Content);

            var parsed = TryParseTexts(response.Content, lines.Length);
            if (parsed is not null)
            {
                return parsed;
            }

            trace?.Write($"batch {label} 解析结果与输入行数（{lines.Length}）不一致");
        }

        return null;
    }

    private static string ResolvePrompt(SubtitleCorrectionRequest request)
    {
        if (!string.IsNullOrWhiteSpace(request.Prompt))
        {
            return request.Prompt.Trim();
        }

        // 仅纠错用纠错提示词；纠错+翻译与仅翻译都走翻译提示词。
        return request.Mode == TranslateMode.Proofread
            ? CorrectionTranslationDefaults.ProofreadPrompt
            : CorrectionTranslationDefaults.TranslatePrompt;
    }

    /// <summary>本批字幕逐行提交；需要翻译时首行说明目标语言，重试时首行追加严格行数要求。</summary>
    private static string BuildUserPrompt(SubtitleCorrectionRequest request, IReadOnlyList<string> lines, bool strict)
    {
        var builder = new StringBuilder();

        if (request.Mode != TranslateMode.Proofread && !string.IsNullOrWhiteSpace(request.TargetLanguage))
        {
            builder.Append("目标语言：").Append(request.TargetLanguage.Trim()).Append("\n\n");
        }

        if (strict)
        {
            builder.Append("上一次输出的行数与输入不一致（很可能把被时间轴切断的半句合并成了整句）。请严格输出 ")
                .Append(lines.Count)
                .Append(" 行：即使某条只是半句话，也必须按行一一对应；不要合并、拆分，不要输出序号、空行或任何说明。\n\n");
        }
        else
        {
            builder.Append("输入共 ").Append(lines.Count).Append(" 行，输出必须为 ")
                .Append(lines.Count).Append(" 行。\n\n");
        }

        foreach (var line in lines)
        {
            builder.Append(line).Append('\n');
        }

        return builder.ToString().TrimEnd('\n');
    }

    /// <summary>
    /// 把模型输出解析成逐条文本：优先识别模型自带的 SRT（取其文本），否则按行拆分并剥离序号前缀。
    /// 条数不一致返回 null，由调用方决定重试或回退。
    /// </summary>
    private static string[]? TryParseTexts(string content, int expected)
    {
        var cleaned = CleanOutput(content);
        if (cleaned.Length == 0)
        {
            return null;
        }

        var parsed = SubtitleDocumentReader.Parse("output.srt", cleaned);
        if (parsed.Count == expected)
        {
            return parsed.Select(cue => cue.Text).ToArray();
        }

        var lines = cleaned.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Select(line => StripNumberPrefix(line.Trim()))
            .Where(line => line.Length > 0)
            .ToArray();

        if (lines.Length == expected)
        {
            return lines;
        }

        // 只提交一条字幕时，模型偶尔会把一句话断成两行；合并回一条是安全的。
        return expected == 1 && lines.Length > 1 ? [string.Join(' ', lines)] : null;
    }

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

    private static async Task<SubtitleCorrectionResult> WriteAsync(SubtitleCorrectionRequest request,
        IReadOnlyList<SubtitleCue> cues, int changed, string? debugPath, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(request.OutputDirectory);

        var stem = Path.GetFileNameWithoutExtension(request.SourcePath);
        var suffix = ResolveSuffix(request);

        var subtitlePath = Path.Combine(request.OutputDirectory, stem + suffix + ".srt");
        var textPath = Path.Combine(request.OutputDirectory, stem + suffix + ".txt");

        await SubtitleWriter.WriteAsync(subtitlePath, textPath, cues, SubtitleFormat.Srt, cancellationToken)
            .ConfigureAwait(false);

        return new SubtitleCorrectionResult(subtitlePath, textPath, cues.Count, changed, debugPath);
    }

    private static string ResolveSuffix(SubtitleCorrectionRequest request)
        => request.Mode == TranslateMode.Proofread
            ? ".corrected"
            : "." + NormalizeLanguageTag(request.TargetLanguage);

    /// <summary>
    /// 调试模式：把 system 提示词与每批的请求 / 原始返回写入任务输出目录。
    /// 写盘失败不影响主流程。
    /// </summary>
    private static async Task<string?> WriteDebugAsync(SubtitleCorrectionRequest request, StringBuilder? debug,
        int batchCount, CancellationToken cancellationToken)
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
            builder.Append("# mode: ").Append(request.Mode).Append('\n');
            builder.Append("# model: ")
                .Append(string.IsNullOrWhiteSpace(request.ProfileId) ? "(default)" : request.ProfileId)
                .Append('\n');
            builder.Append("# batches: ").Append(batchCount).Append('\n');
            builder.Append("\n===== system prompt =====\n").Append(ResolvePrompt(request)).Append('\n');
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
