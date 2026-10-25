using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Subline.Ai.Engine;

/// <summary>某个平台上可下载的一个 crispasr 构建。</summary>
public sealed record CrispAsrAsset(
    string Variant,
    string FileName,
    string Archive,
    string Sha256,
    long SizeBytes);

/// <summary>
/// 引擎清单：版本、下载源模板（<c>{version}</c> / <c>{file}</c>）与各 RID 的可用构建。
/// 默认清单以嵌入资源随程序发布；应用目录下的 <c>engines.crispasr.json</c> 可覆盖。
/// </summary>
public sealed class CrispAsrManifest
{
    private const string ResourceName = "Subline.Ai.Engine.engines.crispasr.json";
    private const string OverrideFileName = "engines.crispasr.json";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    private readonly Dictionary<string, IReadOnlyList<CrispAsrAsset>> _assets;

    private CrispAsrManifest(string version, string baseUrl,
        Dictionary<string, IReadOnlyList<CrispAsrAsset>> assets, string? source)
    {
        Version = version;
        BaseUrl = baseUrl;
        _assets = assets;
        Source = source;
    }

    public string Version { get; }

    /// <summary>下载源模板；为空表示未配置，只能手动放置二进制。</summary>
    public string BaseUrl { get; }

    /// <summary>清单来源（嵌入资源或覆盖文件路径），用于日志。</summary>
    public string? Source { get; }

    public bool CanDownload => !string.IsNullOrWhiteSpace(BaseUrl);

    public IReadOnlyList<CrispAsrAsset> ForPlatform(string rid)
        => _assets.TryGetValue(rid, out var list) ? list : [];

    public IReadOnlyList<CrispAsrAsset> ForCurrentPlatform() => ForPlatform(CrispAsrPlatform.Rid);

    /// <summary>拼出下载地址；未配置下载源时返回 null。</summary>
    public string? ResolveUrl(CrispAsrAsset asset)
    {
        if (!CanDownload)
        {
            return null;
        }

        return BaseUrl
            .Replace("{version}", Version, StringComparison.Ordinal)
            .Replace("{file}", asset.FileName, StringComparison.Ordinal);
    }

    /// <summary>优先读取应用目录下的覆盖清单，其次读取嵌入的默认清单。</summary>
    public static CrispAsrManifest LoadDefault(string? baseDirectory = null)
    {
        var root = baseDirectory ?? AppContext.BaseDirectory;
        var overridePath = Path.Combine(root, OverrideFileName);
        if (File.Exists(overridePath))
        {
            try
            {
                return LoadFromFile(overridePath);
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // 覆盖清单损坏时退回嵌入清单，避免影响启动。
            }
        }

        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"缺少嵌入清单 {ResourceName}");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd(), "embedded");
    }

    public static CrispAsrManifest LoadFromFile(string path)
        => Parse(File.ReadAllText(path), path);

    private static CrispAsrManifest Parse(string json, string source)
    {
        var document = JsonSerializer.Deserialize<ManifestDocument>(json, SerializerOptions)
            ?? throw new JsonException($"无法解析引擎清单：{source}");

        var assets = new Dictionary<string, IReadOnlyList<CrispAsrAsset>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (rid, list) in document.Assets ?? [])
        {
            assets[rid] = (list ?? [])
                .Where(item => !string.IsNullOrWhiteSpace(item.File))
                .Select(item => new CrispAsrAsset(
                    string.IsNullOrWhiteSpace(item.Variant) ? "default" : item.Variant,
                    item.File!,
                    string.IsNullOrWhiteSpace(item.Archive) ? GuessArchive(item.File!) : item.Archive!,
                    item.Sha256 ?? string.Empty,
                    item.Size))
                .ToList();
        }

        return new CrispAsrManifest(
            string.IsNullOrWhiteSpace(document.Version) ? "unknown" : document.Version,
            document.BaseUrl ?? string.Empty,
            assets,
            source);
    }

    private static string GuessArchive(string fileName)
        => fileName.EndsWith(".tar.gz", StringComparison.OrdinalIgnoreCase)
           || fileName.EndsWith(".tgz", StringComparison.OrdinalIgnoreCase)
            ? "tar.gz"
            : "zip";

    private sealed class ManifestDocument
    {
        public string? Version { get; set; }

        public string? BaseUrl { get; set; }

        public Dictionary<string, List<AssetDocument>?>? Assets { get; set; }
    }

    private sealed class AssetDocument
    {
        public string? Variant { get; set; }

        public string? File { get; set; }

        public string? Archive { get; set; }

        public string? Sha256 { get; set; }

        public long Size { get; set; }
    }
}
