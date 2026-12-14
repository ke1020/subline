using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Subline.Ai.Engine;
using Subline.Core;

namespace Subline.Services;

/// <summary>引擎包处理结果码：与界面文案解耦，由 VM 映射到本地化字符串。</summary>
public enum EnginePackageErrorCode
{
    None,
    EngineNotInstalled,
    PackageNotFound,
    InvalidManifest,
    UnsupportedVersion,
    UnknownEngine,
    PlatformMismatch,
    ExecutableMissing,
    IntegrityMismatch,
    UnsafePath,
    UnsupportedArchive,
    UnrecognizedArchive,
    IoFailure
}

public enum EnginePackageStage
{
    Scanning,
    Exporting,
    Verifying,
    Importing,
    Done
}

public sealed record EnginePackageProgress(
    EnginePackageStage Stage, string Current, int Done, int Total, double Percent);

/// <summary>一次导出 / 导入只对应一个引擎的一个变体，结果带上引擎名与变体供界面提示。</summary>
public sealed record EnginePackageResult(
    bool Success,
    EnginePackageErrorCode Error,
    string EngineName,
    string Variant,
    long Bytes,
    string? Detail = null,
    string? Version = null)
{
    public static EnginePackageResult Ok(string engineName, string variant, long bytes, string? version = null)
        => new(true, EnginePackageErrorCode.None, engineName, variant, bytes, null, version);

    public static EnginePackageResult Fail(EnginePackageErrorCode code, string? detail = null)
        => new(false, code, string.Empty, string.Empty, 0, detail);
}

public interface IEnginePackageService
{
    /// <summary>
    /// 归档里是否带本应用已知引擎的可执行文件。统一导入据此判断它是不是官方发布包，
    /// 从而把「官方原始 zip / tar.gz」也交给引擎导入，而不是当成未知包。
    /// </summary>
    bool LooksLikeEngineBuild(string archivePath);

    /// <summary>把当前定位到的引擎目录打包成 zip（含 manifest.json 与逐文件 sha256）。</summary>
    Task<EnginePackageResult> ExportAsync(EngineRuntime runtime, string destinationPath,
        IProgress<EnginePackageProgress>? progress = null, CancellationToken cancellationToken = default);

    /// <summary>
    /// 从引擎包还原一个引擎：先验完整性再整体替换目标目录。
    /// 除本应用导出的 zip 外，也接受官方发布包（zip / tar.gz）：按可执行文件名识别引擎，
    /// 按归档文件名推断变体；识别不到或平台不符时返回对应错误码供界面提示。
    /// </summary>
    Task<EnginePackageResult> ImportAsync(string packagePath,
        IProgress<EnginePackageProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// 本地引擎的离线导入 / 导出，一次只处理一个引擎的一个构建。导出的是定位器实际使用的目录，
/// 导入落回 <c>tools/&lt;engine&gt;/&lt;rid&gt;/&lt;variant&gt;/</c>，与 <see cref="EngineLocator"/> 共用根。
/// 包内路径一律先校验再写；本应用导出的包全部文件通过 sha256 校验后才替换目录，失败保留原安装
/// （下载最佳实践 §4 / §8）。<para>
/// 导入同时接受官方发布包（zip / tar.gz）：官方包没有清单与逐文件哈希，按归档内的可执行文件识别引擎、
/// 按文件名推断变体，路径与平台校验规则与安装器一致；识别不到时返回错误码供界面提示，不做猜测。
/// </para>
/// </summary>
public sealed class EnginePackageService : IEnginePackageService
{
    public const string ManifestName = "manifest.json";
    public const string EngineFolder = "engine";
    public const string FormatId = "subline-engine-package";
    public const int FormatVersion = 1;
    public const string PackageExtension = ".zip";

    /// <summary>另存对话框的默认文件名：带上引擎、平台、变体与版本，避免不同构建互相覆盖。</summary>
    public static string SuggestedFileName(EngineRuntime runtime)
    {
        var invalid = Path.GetInvalidFileNameChars();
        string Sanitize(string value) => new string(value
            .Select(character => invalid.Contains(character) || character is '/' or '\\' ? '-' : character)
            .ToArray()).Trim();
        var version = string.IsNullOrWhiteSpace(runtime.Version)
            ? string.Empty
            : $"-{Sanitize(runtime.Version)}";
        return $"{Sanitize(runtime.Spec.Id)}-{Sanitize(runtime.Spec.Rid)}-{Sanitize(runtime.Variant)}{version}{PackageExtension}";
    }

    private const string PartSuffix = ".part";
    private const int BufferSize = 64 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true
    };

    private readonly Func<EngineSpec, string> _toolsRoot;
    private readonly IReadOnlyList<EngineSpec> _specs;
    private readonly string _rid;

    /// <summary>DI 用：安装根与定位器共用，避免「导入完成却仍显示未安装」。</summary>
    public EnginePackageService(EngineCatalog engines)
        : this(spec => engines.Locator(spec).ToolsRoot, EngineSpecs.All, EnginePlatform.Rid)
    {
    }

    /// <summary>单测用：注入临时根目录与平台 RID，不触碰真实用户数据目录。</summary>
    public EnginePackageService(Func<EngineSpec, string> toolsRoot, IReadOnlyList<EngineSpec> specs, string rid)
    {
        _toolsRoot = toolsRoot;
        _specs = specs;
        _rid = rid;
    }

    public async Task<EnginePackageResult> ExportAsync(EngineRuntime runtime, string destinationPath,
        IProgress<EnginePackageProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        progress?.Report(new EnginePackageProgress(EnginePackageStage.Scanning, runtime.Spec.Id, 0, 0, 0));

        var directory = runtime.Directory;
        if (!Directory.Exists(directory) || !File.Exists(runtime.ExecutablePath))
        {
            return EnginePackageResult.Fail(EnginePackageErrorCode.EngineNotInstalled, runtime.Spec.Id);
        }

        var files = new List<ExportFile>();
        var manifest = new EnginePackageManifest
        {
            CreatedUtc = DateTimeOffset.UtcNow.ToString("O"),
            EngineId = runtime.Spec.Id,
            Rid = _rid,
            Variant = runtime.Variant,
            ExecutableName = runtime.Spec.ExecutableName,
            VersionText = runtime.Version
        };

        foreach (var path in Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            var relative = Path.GetRelativePath(directory, path).Replace('\\', '/');
            var archivePath = $"{EngineFolder}/{relative}";
            if (!IsSafeEntry(archivePath))
            {
                return EnginePackageResult.Fail(EnginePackageErrorCode.UnsafePath, relative);
            }

            var size = new FileInfo(path).Length;
            files.Add(new ExportFile(path, archivePath, size));
            manifest.Files.Add(new EnginePackageFile { Path = archivePath, Size = size });
        }

        if (files.Count == 0 || !manifest.Files.Any(file => file.Path == $"{EngineFolder}/{runtime.Spec.ExecutableName}"))
        {
            return EnginePackageResult.Fail(EnginePackageErrorCode.ExecutableMissing, runtime.Spec.ExecutableName);
        }

        var part = destinationPath + PartSuffix;
        DeleteFileIfExists(part);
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

                    manifest.Files[index].Sha256 = hash;
                    written += file.Size;
                    progress?.Report(new EnginePackageProgress(EnginePackageStage.Exporting, file.ArchivePath,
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
            progress?.Report(new EnginePackageProgress(EnginePackageStage.Done, runtime.Spec.Id,
                files.Count, files.Count, 100));
            return EnginePackageResult.Ok(runtime.Spec.DisplayName, runtime.Variant, totalBytes,
                runtime.Version);
        }
        catch (OperationCanceledException)
        {
            DeleteFileIfExists(part);
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                       or PathTooLongException)
        {
            DeleteFileIfExists(part);
            return EnginePackageResult.Fail(EnginePackageErrorCode.IoFailure, ex.Message);
        }
    }

    public bool LooksLikeEngineBuild(string archivePath)
        => EngineArchive.TryResolveEngine(archivePath, _specs, out _, out _);

    public async Task<EnginePackageResult> ImportAsync(string packagePath,
        IProgress<EnginePackageProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(packagePath))
        {
            return EnginePackageResult.Fail(EnginePackageErrorCode.PackageNotFound);
        }

        if (!EngineArchive.IsSupported(packagePath))
        {
            return EnginePackageResult.Fail(EnginePackageErrorCode.UnsupportedArchive,
                Path.GetExtension(packagePath));
        }

        // 官方发布包没有清单：只有 zip 里存在本应用的 manifest.json 时才按 Subline 引擎包处理，
        // 其余 zip / tar.gz 一律走官方包直导（识别不到会返回 UnrecognizedArchive 提示）。
        EnginePackageManifest? manifest = null;
        if (!EngineArchive.IsTarGz(packagePath)
            && !TryReadManifest(packagePath, out manifest, out var manifestError))
        {
            return EnginePackageResult.Fail(EnginePackageErrorCode.InvalidManifest, manifestError);
        }

        return manifest is null
            ? await ImportOfficialArchiveAsync(packagePath, progress, cancellationToken).ConfigureAwait(false)
            : await ImportPackageAsync(manifest, packagePath, progress, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>读取 zip 内的引擎清单：没有清单返回 true + null，清单损坏或格式不符返回 false。</summary>
    private static bool TryReadManifest(string packagePath, out EnginePackageManifest? manifest,
        out string? detail)
    {
        manifest = null;
        detail = null;
        try
        {
            using var archive = ZipFile.OpenRead(packagePath);
            var entry = archive.GetEntry(ManifestName);
            if (entry is null)
            {
                return true;
            }

            using var stream = entry.Open();
            var parsed = JsonSerializer.Deserialize<EnginePackageManifest>(stream, JsonOptions);
            if (parsed is null || !string.Equals(parsed.Format, FormatId, StringComparison.Ordinal))
            {
                detail = ManifestName;
                return false;
            }

            manifest = parsed;
            return true;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException
                                       or UnauthorizedAccessException)
        {
            detail = ex.Message;
            return false;
        }
    }

    /// <summary>导入本应用导出的引擎包：逐文件校验 sha256 后整体替换目标目录。</summary>
    private async Task<EnginePackageResult> ImportPackageAsync(EnginePackageManifest manifest,
        string packagePath, IProgress<EnginePackageProgress>? progress, CancellationToken cancellationToken)
    {
        // staging / backup 都放在 toolsRoot 下而不是 <rid> 下：定位器会枚举 <rid> 的一级子目录，
        // 把中间目录放在那里会被误当成已安装的变体。
        var token = Guid.NewGuid().ToString("N");
        string? stagingRoot = null;

        try
        {
            using var archive = ZipFile.OpenRead(packagePath);

            if (manifest.Version != FormatVersion)
            {
                return EnginePackageResult.Fail(EnginePackageErrorCode.UnsupportedVersion,
                    manifest.Version.ToString());
            }

            if (!string.Equals(manifest.Rid, _rid, StringComparison.Ordinal))
            {
                return EnginePackageResult.Fail(EnginePackageErrorCode.PlatformMismatch, manifest.Rid);
            }

            var spec = _specs.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, manifest.EngineId, StringComparison.OrdinalIgnoreCase));
            if (spec is null)
            {
                return EnginePackageResult.Fail(EnginePackageErrorCode.UnknownEngine, manifest.EngineId);
            }

            if (!string.Equals(manifest.ExecutableName, spec.ExecutableName, StringComparison.Ordinal)
                || !IsSafeVariant(manifest.Variant)
                || manifest.Files is null || manifest.Files.Count == 0)
            {
                return EnginePackageResult.Fail(EnginePackageErrorCode.InvalidManifest, manifest.EngineId);
            }

            var toolsRoot = _toolsRoot(spec);
            var target = Path.Combine(toolsRoot, _rid, manifest.Variant);
            var prefix = $"{EngineFolder}/";
            stagingRoot = Path.Combine(toolsRoot, ".import", token);
            var staging = Path.Combine(stagingRoot, EngineFolder);
            Directory.CreateDirectory(staging);

            var hasExecutable = false;
            long importedBytes = 0;
            for (var index = 0; index < manifest.Files.Count; index++)
            {
                var file = manifest.Files[index];
                var safe = IsSafeEntry(file.Path) && file.Path.StartsWith(prefix, StringComparison.Ordinal);
                var zipEntry = safe ? archive.GetEntry(file.Path) : null;
                if (zipEntry is null || file.Sha256 is null)
                {
                    return EnginePackageResult.Fail(EnginePackageErrorCode.InvalidManifest, file.Path);
                }

                var relative = file.Path[prefix.Length..];
                var staged = Path.Combine(staging, relative.Replace('/', Path.DirectorySeparatorChar));
                if (!PathComparison.IsUnder(staging, staged))
                {
                    return EnginePackageResult.Fail(EnginePackageErrorCode.UnsafePath, file.Path);
                }

                Directory.CreateDirectory(Path.GetDirectoryName(staged)!);
                string hash;
                await using (var source = zipEntry.Open())
                await using (var targetFile = new FileStream(staged, FileMode.Create, FileAccess.Write,
                                 FileShare.None, BufferSize, FileOptions.Asynchronous))
                {
                    hash = await CopyWithHashAsync(source, targetFile, cancellationToken).ConfigureAwait(false);
                }

                if (!string.Equals(hash, file.Sha256.Trim(), StringComparison.OrdinalIgnoreCase)
                    || new FileInfo(staged).Length != file.Size)
                {
                    return EnginePackageResult.Fail(EnginePackageErrorCode.IntegrityMismatch, file.Path);
                }

                hasExecutable |= string.Equals(relative, spec.ExecutableName, StringComparison.Ordinal);
                importedBytes += file.Size;
                progress?.Report(new EnginePackageProgress(EnginePackageStage.Verifying, file.Path,
                    index + 1, manifest.Files.Count, Percent(index + 1, manifest.Files.Count)));
            }

            if (!hasExecutable)
            {
                return EnginePackageResult.Fail(EnginePackageErrorCode.ExecutableMissing, spec.ExecutableName);
            }

            progress?.Report(new EnginePackageProgress(EnginePackageStage.Importing, spec.DisplayName,
                1, 1, 50));

            var backup = Path.Combine(toolsRoot, ".backup", token);
            ReplaceDirectory(staging, target, backup);
            // 旧目录已移出 <rid>，删掉释放空间；进程占用导致删不掉不影响新引擎被定位到。
            DeleteDirectoryIfExists(backup);
            EngineLocator.EnsureExecutable(Path.Combine(target, spec.ExecutableName));

            progress?.Report(new EnginePackageProgress(EnginePackageStage.Done, spec.DisplayName, 1, 1, 100));
            return EnginePackageResult.Ok(spec.DisplayName, manifest.Variant, importedBytes,
                manifest.VersionText);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException)
        {
            return EnginePackageResult.Fail(EnginePackageErrorCode.InvalidManifest, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                       or PathTooLongException)
        {
            return EnginePackageResult.Fail(EnginePackageErrorCode.IoFailure, ex.Message);
        }
        finally
        {
            if (stagingRoot is not null)
            {
                DeleteDirectoryIfExists(stagingRoot);
            }
        }
    }

    /// <summary>
    /// 直接导入官方发布包：按归档内的可执行文件识别引擎，按文件名推断变体，
    /// 解压后把可执行文件所在层上提到包根，再整体替换目标目录。
    /// 官方包没有清单与逐文件哈希，这里只保证路径安全与「装好即可执行」。
    /// </summary>
    private async Task<EnginePackageResult> ImportOfficialArchiveAsync(string packagePath,
        IProgress<EnginePackageProgress>? progress, CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(packagePath);
        progress?.Report(new EnginePackageProgress(EnginePackageStage.Scanning, fileName, 0, 0, 0));

        var token = Guid.NewGuid().ToString("N");
        string? stagingRoot = null;

        try
        {
            // 先解压到 tools 根下的暂存目录（与安装根同盘，可原子移动），再从解压结果识别引擎：
            // tar.gz 因此只需要解压一次。
            var anchor = _specs.FirstOrDefault();
            if (anchor is null)
            {
                // 没有可识别的引擎，解压也只是白写磁盘。
                return EnginePackageResult.Fail(EnginePackageErrorCode.UnrecognizedArchive, fileName);
            }

            var stagingParent = Path.GetDirectoryName(_toolsRoot(anchor));
            if (string.IsNullOrEmpty(stagingParent))
            {
                return EnginePackageResult.Fail(EnginePackageErrorCode.IoFailure, stagingParent);
            }

            stagingRoot = Path.Combine(stagingParent, ".import", token);
            var extractDirectory = Path.Combine(stagingRoot, "extract");
            Directory.CreateDirectory(extractDirectory);

            await Task.Run(
                    () => EngineArchive.Extract(packagePath, extractDirectory, progress, cancellationToken),
                    cancellationToken)
                .ConfigureAwait(false);

            if (!EngineArchive.TryResolveEngineInDirectory(extractDirectory, _specs, out var spec,
                    out var platformMatches)
                || spec is null)
            {
                return EnginePackageResult.Fail(EnginePackageErrorCode.UnrecognizedArchive, fileName);
            }

            if (!platformMatches)
            {
                return EnginePackageResult.Fail(EnginePackageErrorCode.PlatformMismatch, _rid);
            }

            var source = EngineArchive.NormalizeSingleRoot(extractDirectory);
            if (!EngineArchive.HoistExecutable(source, spec.ExecutableName))
            {
                return EnginePackageResult.Fail(EnginePackageErrorCode.ExecutableMissing, spec.ExecutableName);
            }

            var toolsRoot = _toolsRoot(spec);
            var variant = EngineArchive.InferVariant(packagePath, _rid);
            var target = Path.Combine(toolsRoot, _rid, variant);
            var backup = Path.Combine(toolsRoot, ".backup", token);
            var bytes = Directory
                .EnumerateFiles(source, "*", SearchOption.AllDirectories)
                .Sum(file => new FileInfo(file).Length);

            progress?.Report(new EnginePackageProgress(EnginePackageStage.Importing, spec.DisplayName,
                1, 1, 100));
            ReplaceDirectory(source, target, backup);
            // 旧目录已移出 <rid>，删掉释放空间；进程占用导致删不掉不影响新引擎被定位到。
            DeleteDirectoryIfExists(backup);
            EngineLocator.EnsureExecutable(Path.Combine(target, spec.ExecutableName));

            progress?.Report(new EnginePackageProgress(EnginePackageStage.Done, spec.DisplayName, 1, 1, 100));
            return EnginePackageResult.Ok(spec.DisplayName, variant, bytes);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (UnsafeArchiveEntryException ex)
        {
            return EnginePackageResult.Fail(EnginePackageErrorCode.UnsafePath, ex.Entry);
        }
        catch (Exception ex) when (ex is InvalidDataException or JsonException)
        {
            return EnginePackageResult.Fail(EnginePackageErrorCode.UnrecognizedArchive, ex.Message);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                       or PathTooLongException)
        {
            return EnginePackageResult.Fail(EnginePackageErrorCode.IoFailure, ex.Message);
        }
        finally
        {
            if (stagingRoot is not null)
            {
                DeleteDirectoryIfExists(stagingRoot);
            }
        }
    }

    /// <summary>先把旧目录挪出 <c>&lt;rid&gt;</c>，再整体移入新目录；移入失败则回滚，绝不留下「装了一半」。</summary>
    private static void ReplaceDirectory(string staging, string target, string backup)
    {
        var movedOld = false;
        if (Directory.Exists(target))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(backup)!);
            Directory.Move(target, backup);
            movedOld = true;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            Directory.Move(staging, target);
        }
        catch
        {
            if (movedOld && !Directory.Exists(target))
            {
                Directory.Move(backup, target);
            }

            throw;
        }
    }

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

        var parts = entry.Replace('\\', '/').Split('/');
        return parts.Length > 1 && parts.All(part =>
            part.Length > 0 && part is not "." and not ".." && !part.Contains(':'));
    }

    /// <summary>变体名会拼进目标路径，禁止任何分隔符与保留字符。</summary>
    private static bool IsSafeVariant(string? variant)
        => !string.IsNullOrWhiteSpace(variant)
           && variant is not "." and not ".."
           && variant.IndexOfAny(Path.GetInvalidFileNameChars()) < 0
           && !variant.Contains('/') && !variant.Contains('\\') && !variant.Contains(':');

    private static double Percent(long done, long total)
        => total <= 0 ? 0 : Math.Round(done * 100d / total, 1);

    private static void DeleteFileIfExists(string path)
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

    // DTO 必须 public：System.Text.Json 反射序列化需要可访问的公共无参构造。
    public sealed class EnginePackageManifest
    {
        public string Format { get; set; } = FormatId;
        public int Version { get; set; } = FormatVersion;
        public string CreatedUtc { get; set; } = string.Empty;
        public string EngineId { get; set; } = string.Empty;
        public string Rid { get; set; } = string.Empty;
        public string Variant { get; set; } = string.Empty;
        public string ExecutableName { get; set; } = string.Empty;
        public string? VersionText { get; set; }
        public List<EnginePackageFile> Files { get; set; } = new();
    }

    public sealed class EnginePackageFile
    {
        public string Path { get; set; } = string.Empty;
        public long Size { get; set; }
        public string? Sha256 { get; set; }
    }
}
