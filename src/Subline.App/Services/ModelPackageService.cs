using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Subline.Ai.Models;
using Subline.Core;

namespace Subline.Services;

/// <summary>模型包处理结果码：与界面文案解耦，由 VM 映射到本地化字符串。</summary>
public enum ModelPackageErrorCode
{
    None,
    ModelNotInstalled,
    PackageNotFound,
    InvalidManifest,
    UnsupportedVersion,
    BatchNotSupported,
    UnknownModel,
    IntegrityMismatch,
    UnsafePath,
    IoFailure
}

public enum ModelPackageStage
{
    Scanning,
    Exporting,
    Verifying,
    Importing,
    Done
}

public sealed record ModelPackageProgress(
    ModelPackageStage Stage, string Current, int Done, int Total, double Percent);

/// <summary>一次导出 / 导入只对应一个模型，结果里带上模型名供界面提示。</summary>
public sealed record ModelPackageResult(
    bool Success,
    ModelPackageErrorCode Error,
    string ModelName,
    long Bytes,
    string? Detail = null)
{
    public static ModelPackageResult Ok(string modelName, long bytes)
        => new(true, ModelPackageErrorCode.None, modelName, bytes);

    public static ModelPackageResult Fail(ModelPackageErrorCode code, string? detail = null)
        => new(false, code, string.Empty, 0, detail);
}

public interface IModelPackageService
{
    /// <summary>把指定的一个已安装模型打包成 zip（含 manifest.json 与逐文件 sha256）。</summary>
    Task<ModelPackageResult> ExportAsync(ModelDescriptor model, string destinationPath,
        IProgress<ModelPackageProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>从单模型包还原一个模型：先验完整性再落盘。</summary>
    Task<ModelPackageResult> ImportAsync(string packagePath,
        IProgress<ModelPackageProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// 本地模型的离线导入 / 导出，一次只处理一个模型。只搬运「清单里已声明、且本机已安装」的模型文件，
/// 不联网、不改模型清单：导入等价于把另一台机器下载好的权重放回规范目录。
/// 包内路径一律先校验再写，临时文件写 .part / staging，成功后原子替换（下载最佳实践 §4 / §8）。
/// </summary>
public sealed class ModelPackageService : IModelPackageService
{
    public const string ManifestName = "manifest.json";
    public const string ModelsFolder = "models";
    public const string FormatId = "subline-model-package";
    public const int FormatVersion = 1;
    public const string PackageExtension = ".zip";

    /// <summary>另存对话框的默认文件名：用模型 id，避免「全部模型一个包」的歧义。</summary>
    public static string SuggestedFileName(ModelDescriptor model)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var id = new string(model.Id
            .Select(character => invalid.Contains(character) || character is '/' or '\\' ? '-' : character)
            .ToArray()).Trim();
        return (id.Length == 0 ? "model" : id) + PackageExtension;
    }

    private const string PartSuffix = ".part";
    private const int BufferSize = 64 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly IModelInstaller _installer;
    private readonly IReadOnlyList<ModelDescriptor> _catalog;

    /// <summary>DI 用：清单取内置 ModelCatalog.All。</summary>
    public ModelPackageService(IModelInstaller installer)
        : this(installer, ModelCatalog.All)
    {
    }

    /// <summary>单测用：注入一份小清单，避免依赖真实模型目录。</summary>
    public ModelPackageService(IModelInstaller installer, IReadOnlyList<ModelDescriptor> catalog)
    {
        _installer = installer;
        _catalog = catalog;
    }

    public async Task<ModelPackageResult> ExportAsync(ModelDescriptor model, string destinationPath,
        IProgress<ModelPackageProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        progress?.Report(new ModelPackageProgress(ModelPackageStage.Scanning, model.Id, 0, 0, 0));

        var directory = _installer.GetModelPath(model);
        if (!_installer.IsInstalled(model) || !Directory.Exists(directory))
        {
            return ModelPackageResult.Fail(ModelPackageErrorCode.ModelNotInstalled, model.Id);
        }

        var entry = new PackageModel { Id = model.Id, Name = model.Name };
        var files = new List<ExportFile>();
        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
            var archivePath = $"{ModelsFolder}/{model.Id}/{relative}";
            if (!IsSafeEntry(archivePath))
            {
                return ModelPackageResult.Fail(ModelPackageErrorCode.UnsafePath, relative);
            }

            var size = new FileInfo(path).Length;
            files.Add(new ExportFile(path, archivePath, size));
            entry.Files.Add(new PackageFile { Path = archivePath, Size = size });
        }

        if (files.Count == 0)
        {
            return ModelPackageResult.Fail(ModelPackageErrorCode.ModelNotInstalled, model.Id);
        }

        var manifest = new PackageManifest
        {
            CreatedUtc = DateTimeOffset.UtcNow.ToString("O"),
            Models = new List<PackageModel> { entry }
        };

        var part = destinationPath + PartSuffix;
        DeleteIfExists(part);
        try
        {
            var totalBytes = files.Sum(file => file.Size);
            long written = 0;
            using (var archive = ZipFile.Open(part, ZipArchiveMode.Create))
            {
                for (var index = 0; index < files.Count; index++)
                {
                    var file = files[index];
                    cancellationToken.ThrowIfCancellationRequested();

                    var zipEntry = archive.CreateEntry(file.ArchivePath, CompressionLevel.NoCompression);
                    string hash;
                    await using (var source = new FileStream(file.Source, FileMode.Open, FileAccess.Read,
                                     FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
                    await using (var target = zipEntry.Open())
                    {
                        hash = await CopyWithHashAsync(source, target, cancellationToken).ConfigureAwait(false);
                    }

                    entry.Files[index].Sha256 = hash;
                    written += file.Size;

                    progress?.Report(new ModelPackageProgress(ModelPackageStage.Exporting, file.ArchivePath,
                        index + 1, files.Count, Percent(written, totalBytes)));
                }

                var manifestEntry = archive.CreateEntry(ManifestName, CompressionLevel.Optimal);
                await using (var stream = manifestEntry.Open())
                {
                    await JsonSerializer.SerializeAsync(stream, manifest, JsonOptions, cancellationToken)
                        .ConfigureAwait(false);
                }
            }

            File.Move(part, destinationPath, overwrite: true);
            progress?.Report(new ModelPackageProgress(ModelPackageStage.Done, model.Id,
                files.Count, files.Count, 100));

            return ModelPackageResult.Ok(model.Name, totalBytes);
        }
        catch (OperationCanceledException)
        {
            DeleteIfExists(part);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                       or PathTooLongException)
        {
            DeleteIfExists(part);
            return ModelPackageResult.Fail(ModelPackageErrorCode.IoFailure, ex.Message);
        }
    }

    public async Task<ModelPackageResult> ImportAsync(string packagePath,
        IProgress<ModelPackageProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(packagePath))
        {
            return ModelPackageResult.Fail(ModelPackageErrorCode.PackageNotFound);
        }

        var root = _installer.ModelsRoot;
        var staging = Path.Combine(root, ".import", Guid.NewGuid().ToString("N"));

        try
        {
            using var archive = ZipFile.OpenRead(packagePath);
            var manifestEntry = archive.GetEntry(ManifestName);
            if (manifestEntry is null)
            {
                return ModelPackageResult.Fail(ModelPackageErrorCode.InvalidManifest, ManifestName);
            }

            PackageManifest? manifest;
            await using (var stream = manifestEntry.Open())
            {
                manifest = await JsonSerializer.DeserializeAsync<PackageManifest>(stream, JsonOptions, cancellationToken)
                    .ConfigureAwait(false);
            }

            if (manifest is null || !string.Equals(manifest.Format, FormatId, StringComparison.Ordinal)
                || manifest.Models is null)
            {
                return ModelPackageResult.Fail(ModelPackageErrorCode.InvalidManifest);
            }

            // 单模型包：manifest 里必须恰好一个模型。含多个模型的是旧版批量包，
            // 明确拒绝而不是静默只取第一个，用户才知道要重新逐个导出。
            if (manifest.Models.Count != 1)
            {
                return ModelPackageResult.Fail(manifest.Models.Count > 1
                        ? ModelPackageErrorCode.BatchNotSupported
                        : ModelPackageErrorCode.InvalidManifest,
                    manifest.Models.Count.ToString());
            }

            if (manifest.Version != FormatVersion)
            {
                return ModelPackageResult.Fail(ModelPackageErrorCode.UnsupportedVersion,
                    manifest.Version.ToString());
            }

            var entry = manifest.Models[0];
            var model = _catalog.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, entry.Id, StringComparison.Ordinal));
            if (model is null)
            {
                return ModelPackageResult.Fail(ModelPackageErrorCode.UnknownModel, entry.Id);
            }

            if (entry.Files is null || entry.Files.Count == 0)
            {
                return ModelPackageResult.Fail(ModelPackageErrorCode.InvalidManifest, entry.Id);
            }

            var targetDirectory = _installer.GetModelPath(model);
            if (!PathComparison.IsUnder(root, targetDirectory))
            {
                return ModelPackageResult.Fail(ModelPackageErrorCode.UnsafePath, targetDirectory);
            }

            var prefix = $"{ModelsFolder}/{entry.Id}/";
            Directory.CreateDirectory(staging);
            var stagedFiles = new List<(string Staged, string Destination)>();

            for (var index = 0; index < entry.Files.Count; index++)
            {
                var file = entry.Files[index];
                var safe = IsSafeEntry(file.Path) &&
                           file.Path.StartsWith(prefix, StringComparison.Ordinal);
                var zipEntry = safe ? archive.GetEntry(file.Path) : null;
                if (zipEntry is null || file.Sha256 is null)
                {
                    return ModelPackageResult.Fail(ModelPackageErrorCode.InvalidManifest, file.Path);
                }

                var relative = file.Path[prefix.Length..];
                var staged = Path.Combine(staging, entry.Id, relative.Replace('/', Path.DirectorySeparatorChar));
                if (!PathComparison.IsUnder(staging, staged))
                {
                    return ModelPackageResult.Fail(ModelPackageErrorCode.UnsafePath, file.Path);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
                string hash;
                await using (var source = zipEntry.Open())
                await using (var sourceFile = new FileStream(staged, FileMode.Create, FileAccess.Write,
                                 FileShare.None, BufferSize, FileOptions.Asynchronous))
                {
                    hash = await CopyWithHashAsync(source, sourceFile, cancellationToken).ConfigureAwait(false);
                }

                if (!string.Equals(hash, file.Sha256.Trim(), StringComparison.OrdinalIgnoreCase)
                    || new FileInfo(staged).Length != file.Size)
                {
                    return ModelPackageResult.Fail(ModelPackageErrorCode.IntegrityMismatch, file.Path);
                }

                stagedFiles.Add((staged, Path.Combine(targetDirectory,
                    relative.Replace('/', Path.DirectorySeparatorChar))));
                progress?.Report(new ModelPackageProgress(ModelPackageStage.Verifying, file.Path,
                    index + 1, entry.Files.Count, Percent(index + 1, entry.Files.Count)));
            }

            // 整个模型都验完才落盘，避免把半套权重写进已安装目录。
            long importedBytes = 0;
            for (var index = 0; index < stagedFiles.Count; index++)
            {
                var (from, to) = stagedFiles[index];
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(from, to, overwrite: true);
                importedBytes += new FileInfo(to).Length;
                progress?.Report(new ModelPackageProgress(ModelPackageStage.Importing, model.Id,
                    index + 1, stagedFiles.Count, Percent(index + 1, stagedFiles.Count)));
            }

            progress?.Report(new ModelPackageProgress(ModelPackageStage.Done, model.Id, 1, 1, 100));
            return ModelPackageResult.Ok(model.Name, importedBytes);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            return ModelPackageResult.Fail(ModelPackageErrorCode.InvalidManifest, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                       or PathTooLongException)
        {
            return ModelPackageResult.Fail(ModelPackageErrorCode.IoFailure, ex.Message);
        }
        finally
        {
            DeleteDirectoryIfExists(staging);
        }
    }

    /// <summary>流式拷贝同时算 sha256：模型动辄几 GB，不重复读一遍文件。</summary>
    private static async Task<string> CopyWithHashAsync(Stream source, Stream target,
        CancellationToken cancellationToken)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        int read;
        while ((read = await source.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            hash.AppendData(buffer.AsSpan(0, read));
            await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
        }

        await target.FlushAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
    }

    /// <summary>包内相对路径：拒绝绝对路径、盘符、..、空段与反斜杠穿越。</summary>
    internal static bool IsSafeEntry(string? entry)
    {
        if (string.IsNullOrWhiteSpace(entry) || Path.IsPathRooted(entry) || entry.Contains('\0'))
        {
            return false;
        }

        var normalized = entry.Replace('\\', '/');
        var parts = normalized.Split('/');
        return parts.Length > 1 && parts.All(part =>
            part.Length > 0 && part is not "." and not ".." && !part.Contains(':'));
    }

    private static double Percent(long done, long total)
        => total <= 0 ? 0 : Math.Round(done * 100d / total, 1);

    private static void DeleteIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败不覆盖原始错误。
        }
    }

    private static void DeleteDirectoryIfExists(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 同上。
        }
    }

    private sealed record ExportFile(string Source, string ArchivePath, long Size);

    // DTO 必须是 public：System.Text.Json 反射序列化需要可访问的公共无参构造。
    // 单模型包：Models 恒为 1 项；保留列表结构只是为了兼容旧格式并明确拒绝批量包。
    public sealed class PackageManifest
    {
        public string Format { get; set; } = FormatId;
        public int Version { get; set; } = FormatVersion;
        public string CreatedUtc { get; set; } = string.Empty;
        public List<PackageModel> Models { get; set; } = new();
    }

    public sealed class PackageModel
    {
        public string Id { get; set; } = string.Empty;
        public string? Name { get; set; }
        public List<PackageFile> Files { get; set; } = new();
    }

    public sealed class PackageFile
    {
        public string Path { get; set; } = string.Empty;
        public long Size { get; set; }
        public string? Sha256 { get; set; }
    }
}
