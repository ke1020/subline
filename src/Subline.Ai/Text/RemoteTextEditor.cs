using Subline.Ai.Speech;
using Subline.Core;

namespace Subline.Ai.Text;

public sealed class RemoteTextEditor : ITextEditService
{
    private const int MaxAttemptsPerChunk = 2;
    private readonly ILlmClient _client;

    public RemoteTextEditor(ILlmClient client)
    {
        _client = client;
    }

    public async Task<TextEditResult> EditAsync(
        IReadOnlyList<SubtitleCue> cues,
        TextEditSettings settings,
        IProgress<TextEditProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(cues);
        ArgumentNullException.ThrowIfNull(settings);

        if (cues.Count == 0)
        {
            return new TextEditResult(cues, 0, 0, 0, 0);
        }

        var texts = new string[cues.Count];
        for (var i = 0; i < cues.Count; i++)
        {
            texts[i] = cues[i].Text ?? string.Empty;
        }

        var maxChars = Math.Max(200, settings.MaxCharsPerChunk);
        var chunks = BuildChunks(texts, maxChars);
        var editCount = 0;
        var rejected = 0;
        var failed = 0;

        for (var i = 0; i < chunks.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var outcome = await EditChunkAsync(chunks[i], texts, settings, cancellationToken).ConfigureAwait(false);
            if (outcome is null)
            {
                failed++;
            }
            else
            {
                editCount += outcome.Edits;
                rejected += outcome.Rejected;
            }

            progress?.Report(new TextEditProgress(i + 1, chunks.Count, editCount));
        }

        var result = new List<SubtitleCue>(cues.Count);
        for (var i = 0; i < cues.Count; i++)
        {
            var cue = cues[i];
            result.Add(string.Equals(cue.Text, texts[i], StringComparison.Ordinal)
                ? cue
                : cue with { Text = texts[i] });
        }

        return new TextEditResult(result, editCount, rejected, failed, chunks.Count);
    }

    private async Task<ChunkOutcome?> EditChunkAsync(EditChunk chunk, string[] texts,
        TextEditSettings settings, CancellationToken cancellationToken)
    {
        var ids = new List<int>(chunk.Indices.Count);
        var items = new List<string>(chunk.Indices.Count);
        for (var i = 0; i < chunk.Indices.Count; i++)
        {
            ids.Add(i + 1);
            items.Add(texts[chunk.Indices[i]]);
        }

        var request = new LlmRequest(
            EditPrompt.BuildUserPrompt(items, ids, chunk.Context, settings),
            EditPrompt.System,
            Temperature: 0d,
            JsonMode: true);

        var rejectedTotal = 0;
        for (var attempt = 1; attempt <= MaxAttemptsPerChunk; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string content;
            try
            {
                var response = await _client.CompleteAsync(request, cancellationToken).ConfigureAwait(false);
                content = response.Content;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception) when (attempt < MaxAttemptsPerChunk)
            {
                continue;
            }
            catch (Exception)
            {
                return null;
            }

            var parsed = EditResponseParser.Parse(content);
            if (!parsed.Parsed)
            {
                continue;
            }

            var applied = ApplyEdits(chunk, texts, parsed.Edits, settings, out var rejected);
            rejectedTotal = rejected + parsed.Malformed;

            if (applied == 0 && parsed.Edits.Count > 0 && attempt < MaxAttemptsPerChunk)
            {
                continue;
            }

            return new ChunkOutcome(applied, rejectedTotal);
        }

        return null;
    }

    private static int ApplyEdits(EditChunk chunk, string[] items, IReadOnlyList<TextEdit> edits,
        TextEditSettings settings, out int rejected)
    {
        rejected = 0;
        var byCue = new Dictionary<int, List<TextEdit>>();

        foreach (var edit in edits)
        {
            if (!TryValidate(edit, chunk, items, settings, out var cueIndex, out var start, out var end))
            {
                rejected++;
                continue;
            }

            if (!byCue.TryGetValue(cueIndex, out var list))
            {
                list = new List<TextEdit>();
                byCue[cueIndex] = list;
            }

            if (list.Exists(existing => existing.Start == start && existing.End == end))
            {
                rejected++;
                continue;
            }

            list.Add(edit with { Start = start, End = end });
        }

        var applied = 0;
        foreach (var (cueIndex, list) in byCue)
        {
            var text = items[cueIndex];
            var touched = 0;
            foreach (var edit in list)
            {
                touched += Math.Max(edit.Original.Length, edit.Replacement.Length);
            }

            if (text.Length > 0 && touched > text.Length * settings.MaxEditRatio)
            {
                rejected += list.Count;
                continue;
            }

            var updated = text;
            foreach (var edit in list.OrderByDescending(item => item.Start))
            {
                var length = edit.End - edit.Start;
                if (edit.Start > updated.Length || edit.Start + length > updated.Length)
                {
                    rejected++;
                    continue;
                }

                var next = updated.Remove(edit.Start, length).Insert(edit.Start, edit.Replacement);
                if (string.Equals(next, updated, StringComparison.Ordinal))
                {
                    continue;
                }

                updated = next;
                applied++;
            }

            items[cueIndex] = updated;
        }

        return applied;
    }

    private static bool TryValidate(TextEdit edit, EditChunk chunk, IReadOnlyList<string> items,
        TextEditSettings settings, out int cueIndex, out int start, out int end)
    {
        cueIndex = -1;
        start = edit.Start;
        end = edit.End;

        if (edit.Id < 1 || edit.Id > chunk.Indices.Count)
        {
            return false;
        }

        if (edit.Type is not ("replace" or "case" or "insert_punct"))
        {
            return false;
        }

        if (edit.Confidence < settings.MinConfidence)
        {
            return false;
        }

        cueIndex = chunk.Indices[edit.Id - 1];
        var text = items[cueIndex];

        if (start < 0 || end < start || end > text.Length)
        {
            return false;
        }

        var original = edit.Original ?? string.Empty;
        var actual = text[start..end];
        if (!string.Equals(original, actual, StringComparison.Ordinal))
        {
            if (string.IsNullOrEmpty(original))
            {
                return false;
            }

            var first = text.IndexOf(original, StringComparison.Ordinal);
            if (first < 0)
            {
                return false;
            }

            if (text.IndexOf(original, first + 1, StringComparison.Ordinal) >= 0)
            {
                return false;
            }

            start = first;
            end = first + original.Length;
        }

        var replacement = edit.Replacement ?? string.Empty;
        if (string.IsNullOrEmpty(replacement) && edit.Type != "replace")
        {
            return false;
        }

        return edit.Type switch
        {
            "replace" => replacement != actual && Math.Abs(replacement.Length - actual.Length) <= 2,
            "case" => !string.IsNullOrEmpty(replacement)
                      && !string.Equals(replacement, actual, StringComparison.Ordinal)
                      && string.Equals(replacement, actual, StringComparison.OrdinalIgnoreCase)
                      && HasSameLetterShape(replacement, actual),
            "insert_punct" => actual.Length == 0 && IsPunctuationOrSpace(replacement),
            _ => false
        };
    }

    private static bool HasSameLetterShape(string left, string right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (var i = 0; i < left.Length; i++)
        {
            if (char.ToLowerInvariant(left[i]) != char.ToLowerInvariant(right[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsPunctuationOrSpace(string value)
    {
        foreach (var c in value)
        {
            if (!char.IsPunctuation(c) && !char.IsWhiteSpace(c))
            {
                return false;
            }
        }

        return value.Length > 0;
    }

    private static List<EditChunk> BuildChunks(IReadOnlyList<string> texts, int maxChars)
    {
        var chunks = new List<EditChunk>();
        var current = new List<int>();
        var length = 0;

        void Flush()
        {
            if (current.Count == 0)
            {
                return;
            }

            var first = current[0];
            var context = first > 0 ? texts[first - 1] : null;
            chunks.Add(new EditChunk(current.ToArray(), context));
            current.Clear();
            length = 0;
        }

        for (var i = 0; i < texts.Count; i++)
        {
            var size = texts[i].Length;
            if (current.Count > 0 && length + size > maxChars)
            {
                Flush();
            }

            current.Add(i);
            length += size;

            if (size > maxChars)
            {
                Flush();
            }
        }

        Flush();
        return chunks;
    }

    private sealed record EditChunk(IReadOnlyList<int> Indices, string? Context);

    private sealed record ChunkOutcome(int Edits, int Rejected);
}