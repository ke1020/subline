using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using Subline.Core;

namespace Subline.Services;

public interface IPromptLibraryStore
{
    string FilePath { get; }
    IReadOnlyList<PromptTemplate> Prompts { get; }
    void Reload();
    void Save(IReadOnlyList<PromptTemplate> prompts);
}

public sealed class PromptLibraryStore : IPromptLibraryStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    private readonly string _defaultFilePath;
    private List<PromptTemplate> _prompts = new();

    public PromptLibraryStore()
        : this(
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                "Subline", "prompts.json"),
            Path.Combine(AppContext.BaseDirectory, "prompts.default.json"))
    {
    }

    public PromptLibraryStore(string filePath, string defaultFilePath)
    {
        FilePath = filePath;
        _defaultFilePath = defaultFilePath;
        Reload();
    }

    public string FilePath { get; }

    public IReadOnlyList<PromptTemplate> Prompts => _prompts;

    public void Reload()
    {
        var loaded = TryRead(FilePath);
        if (loaded is not null)
        {
            _prompts = loaded;
            return;
        }

        _prompts = TryRead(_defaultFilePath) ?? CreateFallbackDefaults();
        if (!File.Exists(FilePath))
        {
            try
            {
                Save(_prompts);
            }
            catch (Exception)
            {
                // 配置文件目录不可写时仍允许本次会话使用默认提示词。
            }
        }
    }

    public void Save(IReadOnlyList<PromptTemplate> prompts)
    {
        _prompts = prompts.ToList();

        var directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var entries = _prompts.Select(prompt => new PromptDto
        {
            Id = prompt.Id,
            Name = prompt.Name,
            Category = CategoryKey(prompt.Category),
            Content = prompt.Content
        });

        var temporaryPath = FilePath + ".tmp";
        File.WriteAllText(temporaryPath,
            JsonSerializer.Serialize(entries, JsonOptions),
            new UTF8Encoding(false));
        File.Move(temporaryPath, FilePath, true);
    }

    private static List<PromptTemplate>? TryRead(string path)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var entries = JsonSerializer.Deserialize<List<PromptDto>>(
                File.ReadAllText(path), JsonOptions);
            if (entries is null)
            {
                return null;
            }

            var prompts = new List<PromptTemplate>(entries.Count);
            var usedIds = new HashSet<string>(StringComparer.Ordinal);
            for (var index = 0; index < entries.Count; index++)
            {
                var entry = entries[index];
                var name = string.IsNullOrWhiteSpace(entry.Name)
                    ? $"未命名提示词 {index + 1}"
                    : entry.Name.Trim();
                var category = ParseCategory(entry.Category);
                var id = string.IsNullOrWhiteSpace(entry.Id)
                    ? CreateStableId(name, category, index)
                    : entry.Id.Trim();

                if (!usedIds.Add(id))
                {
                    id = $"{id}-{index}";
                    usedIds.Add(id);
                }

                prompts.Add(new PromptTemplate(id, name, category, entry.Content ?? string.Empty));
            }

            return prompts;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static List<PromptTemplate> CreateFallbackDefaults() => new()
    {
        new PromptTemplate("default-proofread", "默认纠错", PromptCategory.Proofread,
            CorrectionTranslationDefaults.ProofreadPrompt),
        new PromptTemplate("default-proofread-translate", "默认纠错+翻译",
            PromptCategory.ProofreadTranslate, CorrectionTranslationDefaults.TranslatePrompt)
    };

    private static string CreateStableId(string name, PromptCategory category, int index)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{name}|{category}|{index}"));
        return $"prompt-{Convert.ToHexString(hash)[..12].ToLowerInvariant()}";
    }

    private static string CategoryKey(PromptCategory category)
        => category == PromptCategory.ProofreadTranslate ? "proofreadTranslate" : "proofread";

    private static PromptCategory ParseCategory(string? category)
    {
        var value = category?.Trim();
        return string.Equals(value, "proofreadTranslate", StringComparison.OrdinalIgnoreCase)
               || string.Equals(value, "proofread+translate", StringComparison.OrdinalIgnoreCase)
               || string.Equals(value, "ProofreadTranslate", StringComparison.OrdinalIgnoreCase)
               || string.Equals(value, "纠错+翻译", StringComparison.OrdinalIgnoreCase)
            ? PromptCategory.ProofreadTranslate
            : PromptCategory.Proofread;
    }

    private sealed class PromptDto
    {
        public string? Id { get; set; }
        public string? Name { get; set; }
        public string? Category { get; set; }
        public string? Content { get; set; }
    }
}
