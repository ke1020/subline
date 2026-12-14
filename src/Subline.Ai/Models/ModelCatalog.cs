using System.Diagnostics;
using System.Text.Json;
using Subline.Ai.Engine;

namespace Subline.Ai.Models;

public static class ModelCatalog
{
    private const string ResourceName = "Subline.Ai.Models.models.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly Lazy<IReadOnlyList<ModelDescriptor>> LazyAll = new(Load);

    public static IReadOnlyList<ModelDescriptor> All => LazyAll.Value;

    private static readonly Lazy<IReadOnlyList<ModelDescriptor>> LazyVisible =
        new(() => All.Where(model => !model.Hidden).ToArray());

    /// <summary>可展示 / 可下载的条目：带 <c>hidden</c> 的旧版模型不在此列，但仍留在 <see cref="All"/> 里。</summary>
    public static IReadOnlyList<ModelDescriptor> Visible => LazyVisible.Value;

    public static string UserCatalogPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Subline", "models.json");

    public static ModelDescriptor? Find(string id) =>
        All.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.Ordinal));

    private static IReadOnlyList<ModelDescriptor> Load()
    {
        try
        {
            if (File.Exists(UserCatalogPath))
            {
                using var stream = File.OpenRead(UserCatalogPath);
                var custom = Parse(stream, UserCatalogPath);
                if (custom.Count > 0)
                {
                    return custom;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or
                                       InvalidOperationException)
        {
            Debug.WriteLine($"读取自定义模型清单失败，回退内置清单：{ex.Message}");
        }

        using var builtin = typeof(ModelCatalog).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"缺少内嵌模型清单：{ResourceName}");
        return Parse(builtin, ResourceName);
    }

    private static IReadOnlyList<ModelDescriptor> Parse(Stream stream, string source)
    {
        var file = JsonSerializer.Deserialize<ModelFile>(stream, JsonOptions)
            ?? throw new InvalidOperationException($"模型清单为空：{source}");

        var models = new List<ModelDescriptor>(file.Models.Count);
        var ids = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in file.Models)
        {
            if (string.IsNullOrWhiteSpace(entry.Id) || string.IsNullOrWhiteSpace(entry.FileName))
            {
                throw new InvalidOperationException($"模型清单条目缺少 id 或 fileName：{source}");
            }

            if (!ids.Add(entry.Id))
            {
                throw new InvalidOperationException($"模型清单存在重复 id：{entry.Id}");
            }

            if (entry.DownloadUrls.Count == 0 ||
                entry.DownloadUrls.Any(url => !Uri.TryCreate(url, UriKind.Absolute, out _)))
            {
                throw new InvalidOperationException($"模型 {entry.Id} 的 downloadUrls 无效：{source}");
            }

            var archiveName = entry.Archive.Replace(".", string.Empty, StringComparison.Ordinal)
                .Replace("-", string.Empty, StringComparison.Ordinal);
            if (!Enum.TryParse<ModelArchiveKind>(archiveName, ignoreCase: true, out var archive))
            {
                throw new InvalidOperationException($"模型 {entry.Id} 的 archive 无效：{entry.Archive}");
            }

            var kindName = entry.Kind.Replace("-", string.Empty, StringComparison.Ordinal)
                .Replace("_", string.Empty, StringComparison.Ordinal);
            if (!Enum.TryParse<ModelKind>(kindName, ignoreCase: true, out var kind)
                || !Enum.IsDefined(kind))
            {
                throw new InvalidOperationException($"模型 {entry.Id} 的 kind 无效：{entry.Kind}");
            }

            var requiredFiles = entry.RequiredFiles
                .Where(file => !string.IsNullOrWhiteSpace(file))
                .Select(file => file.Trim())
                .ToArray();

            var extraFiles = new List<ModelFileRef>(entry.Files.Count);
            foreach (var extra in entry.Files)
            {
                if (string.IsNullOrWhiteSpace(extra.Name))
                {
                    throw new InvalidOperationException($"模型 {entry.Id} 的 files 条目缺少 name：{source}");
                }

                if (extra.DownloadUrls.Count == 0 ||
                    extra.DownloadUrls.Any(url => !Uri.TryCreate(url, UriKind.Absolute, out _)))
                {
                    throw new InvalidOperationException($"模型 {entry.Id} 的文件 {extra.Name} 下载地址无效：{source}");
                }

                extraFiles.Add(new ModelFileRef(extra.Name.Trim(), extra.SizeBytes, extra.DownloadUrls));
            }

            models.Add(new ModelDescriptor(
                entry.Id,
                entry.Name,
                entry.Priority,
                entry.Languages,
                entry.IsStreaming,
                entry.Quantization,
                entry.SizeBytes,
                entry.FileName,
                archive,
                entry.DownloadUrls,
                entry.Description,
                kind,
                requiredFiles,
                extraFiles,
                string.IsNullOrWhiteSpace(entry.Subdirectory) ? null : entry.Subdirectory.Trim(),
                string.IsNullOrWhiteSpace(entry.Backend) ? null : entry.Backend.Trim(),
                NormalizeEngine(entry.Engine, entry.Id),
                entry.Hidden));
        }

        return models;
    }

    /// <summary>校验 engine 字段；写了但应用不认识时直接报错，避免模型装好了却没人能跑。</summary>
    private static string NormalizeEngine(string? engine, string id)
    {
        if (string.IsNullOrWhiteSpace(engine))
        {
            return EngineSpecs.CrispAsrId;
        }

        var spec = EngineSpecs.Find(engine)
            ?? throw new InvalidOperationException($"模型 {id} 的 engine 未知：{engine}");

        return spec.Id;
    }

    private sealed class ModelFile
    {
        public List<ModelEntry> Models { get; set; } = new();
    }

    private sealed class ModelEntry
    {
        public string Id { get; set; } = string.Empty;

        public string Name { get; set; } = string.Empty;

        public string Priority { get; set; } = "P2";

        public List<string> Languages { get; set; } = new();

        public bool IsStreaming { get; set; }

        public string Quantization { get; set; } = string.Empty;

        public long SizeBytes { get; set; }

        public string FileName { get; set; } = string.Empty;

        public string Archive { get; set; } = nameof(ModelArchiveKind.TarBz2);

        public string Kind { get; set; } = nameof(ModelKind.Asr);

        /// <summary>相对模型根目录的下载子目录；为空表示直接放在根目录下的 <c>&lt;id&gt;/</c>。</summary>
        public string? Subdirectory { get; set; }

        /// <summary>引擎后端 id；配音模型用它决定 <c>--backend</c> / <c>--family</c>，识别模型不需要。</summary>
        public string? Backend { get; set; }

        /// <summary>运行该模型需要的引擎 id；省略时按 crispasr。</summary>
        public string? Engine { get; set; }

        /// <summary>旧版模型标记：不在下载列表里展示，已安装的副本仍可使用，便于平滑换代。</summary>
        public bool Hidden { get; set; }

        public List<string> RequiredFiles { get; set; } = new();

        public List<string> DownloadUrls { get; set; } = new();

        public List<ModelFileEntry> Files { get; set; } = new();

        public Dictionary<string, string> Description { get; set; } = new();
    }

    private sealed class ModelFileEntry
    {
        public string Name { get; set; } = string.Empty;

        public long SizeBytes { get; set; }

        public List<string> DownloadUrls { get; set; } = new();
    }
}