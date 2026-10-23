using System.Text.Json;

namespace Subline.Ai.Text;

internal sealed record TextEdit(
    int Id,
    string Type,
    int Start,
    int End,
    string Original,
    string Replacement,
    double Confidence);

internal sealed record EditParseResult(
    bool Parsed,
    IReadOnlyList<TextEdit> Edits,
    int Malformed);

internal static class EditResponseParser
{
    public static EditParseResult Parse(string? content)
    {
        var json = ExtractJson(content);
        if (json is null)
        {
            return new EditParseResult(false, Array.Empty<TextEdit>(), 0);
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !document.RootElement.TryGetProperty("edits", out var array)
                || array.ValueKind != JsonValueKind.Array)
            {
                return new EditParseResult(false, Array.Empty<TextEdit>(), 0);
            }

            var edits = new List<TextEdit>();
            var malformed = 0;
            foreach (var element in array.EnumerateArray())
            {
                if (TryRead(element, out var edit))
                {
                    edits.Add(edit);
                }
                else
                {
                    malformed++;
                }
            }

            return new EditParseResult(true, edits, malformed);
        }
        catch (JsonException)
        {
            return new EditParseResult(false, Array.Empty<TextEdit>(), 0);
        }
    }

    private static bool TryRead(JsonElement element, out TextEdit edit)
    {
        edit = null!;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (!TryGetInt(element, "id", out var id)
            || !element.TryGetProperty("type", out var typeElement)
            || typeElement.ValueKind != JsonValueKind.String
            || !TryGetInt(element, "start", out var start)
            || !TryGetInt(element, "end", out var end))
        {
            return false;
        }

        var type = (typeElement.GetString() ?? string.Empty).Trim().ToLowerInvariant();
        var original = GetString(element, "original");
        var replacement = GetString(element, "replacement");
        var confidence = element.TryGetProperty("confidence", out var confidenceElement)
                         && confidenceElement.ValueKind == JsonValueKind.Number
                         && confidenceElement.TryGetDouble(out var value)
            ? value
            : 0d;

        edit = new TextEdit(id, type, start, end, original, replacement, confidence);
        return true;
    }

    private static string? ExtractJson(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var text = content.Trim().Trim('\uFEFF').Trim();
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLineEnd = text.IndexOf('\n');
            var lastFence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (firstLineEnd > 0 && lastFence > firstLineEnd)
            {
                text = text[(firstLineEnd + 1)..lastFence];
            }
        }

        var startBrace = text.IndexOf('{');
        var endBrace = text.LastIndexOf('}');
        if (startBrace < 0 || endBrace <= startBrace)
        {
            return null;
        }

        return text[startBrace..(endBrace + 1)];
    }

    private static bool TryGetInt(JsonElement element, string name, out int value)
    {
        value = 0;
        return element.TryGetProperty(name, out var property)
               && property.ValueKind == JsonValueKind.Number
               && property.TryGetInt32(out value);
    }

    private static string GetString(JsonElement element, string name)
        => element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() ?? string.Empty
            : string.Empty;
}