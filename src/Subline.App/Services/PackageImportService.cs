using System.IO.Compression;
using System.Text.Json;

namespace Subline.Services;

/// <summary>统一导入时识别出的包类别。</summary>
public enum PackageKind
{
    Unknown,
    Model,
    Engine
}

/// <summary>统一导入错误码：与界面文案解耦，由 ViewModel 映射到本地化字符串。</summary>
public enum PackageImportError
{
    None,
    PackageNotFound,
    InvalidManifest,
    UnsupportedVersion,
    BatchNotSupported,
    UnknownPackage,
    ModelNotInstalled,
    EngineNotInstalled,
    UnknownModel,
    UnknownEngine,
    PlatformMismatch,
    ExecutableMissing,
    IntegrityMismatch,
    UnsafePath,
    UnsupportedArchive,
    UnrecognizedArchive,
    IoFailure
}

public enum PackageImportStage
{
    Scanning,
    Verifying,
    Importing,
    Done
}

public sealed record PackageImportProgress(
    PackageImportStage Stage, string Current, int Done, int Total, double Percent);

/// <summary>一次统一导入的结果；<see cref="Variant"/> / <see cref="Version"/> 只对引擎包有意义。</summary>
public sealed record PackageImportResult(
    bool Success,
    PackageKind Kind,
    string Name,
    string Variant,
    PackageImportError Error,
    string? Detail = null,
    string? Version = null)
{
    public static PackageImportResult Ok(PackageKind kind, string name, string variant = "",
        string? version = null)
        => new(true, kind, name, variant, PackageImportError.None, null, version);

    public static PackageImportResult Fail(PackageKind kind, PackageImportError error, string? detail = null)
        => new(false, kind, string.Empty, string.Empty, error, detail);
}

public interface IPackageImportService
{
    /// <summary>按包内 <c>manifest.json</c> 的 format 判断是模型包还是引擎包。</summary>
    PackageKind Detect(string packagePath);

    /// <summary>是否是离线包文件（.zip）；拖拽入口用它区分媒体文件。</summary>
    bool IsPackageFile(string path);

    /// <summary>自动识别类别并导入：模型包走模型服务，引擎包走引擎服务。</summary>
    Task<PackageImportResult> ImportAsync(string packagePath,
        IProgress<PackageImportProgress>? progress = null, CancellationToken cancellationToken = default);
}

/// <summary>
/// 模型包与引擎包共用同一个入口：先读 zip 里的清单判断类别，再分派给对应服务。
/// 识别与导入都不联网，包路径也不由界面决定要导入哪一类。
/// </summary>
public sealed class PackageImportService : IPackageImportService
{
    public const string PackageExtension = ".zip";

    private readonly IModelPackageService _models;
    private readonly IEnginePackageService _engines;

    public PackageImportService(IModelPackageService models, IEnginePackageService engines)
    {
        _models = models;
        _engines = engines;
    }

    public bool IsPackageFile(string path)
        => !string.IsNullOrWhiteSpace(path)
           && (string.Equals(Path.GetExtension(path), PackageExtension, StringComparison.OrdinalIgnoreCase)
               || EngineArchive.IsTarGz(path));

    public PackageKind Detect(string packagePath)
    {
        if (!File.Exists(packagePath))
        {
            return PackageKind.Unknown;
        }

        // 官方发布包（zip / tar.gz）没有清单：按归档内是否带引擎可执行文件识别。
        if (EngineArchive.IsTarGz(packagePath))
        {
            return _engines.LooksLikeEngineBuild(packagePath) ? PackageKind.Engine : PackageKind.Unknown;
        }

        try
        {
            using var archive = ZipFile.OpenRead(packagePath);
            var entry = archive.GetEntry(ModelPackageService.ManifestName);
            if (entry is null)
            {
                return _engines.LooksLikeEngineBuild(packagePath) ? PackageKind.Engine : PackageKind.Unknown;
            }

            using var stream = entry.Open();
            using var document = JsonDocument.Parse(stream);
            if (!document.RootElement.TryGetProperty("format", out var format)
                || format.ValueKind != JsonValueKind.String)
            {
                return PackageKind.Unknown;
            }

            return format.GetString() switch
            {
                ModelPackageService.FormatId => PackageKind.Model,
                EnginePackageService.FormatId => PackageKind.Engine,
                _ => PackageKind.Unknown
            };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException
                                       or UnauthorizedAccessException)
        {
            return PackageKind.Unknown;
        }
    }

    public async Task<PackageImportResult> ImportAsync(string packagePath,
        IProgress<PackageImportProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(packagePath))
        {
            return PackageImportResult.Fail(PackageKind.Unknown, PackageImportError.PackageNotFound);
        }

        var kind = Detect(packagePath);
        switch (kind)
        {
            case PackageKind.Model:
            {
                var result = await _models
                    .ImportAsync(packagePath, Relay<ModelPackageProgress>(progress, MapModelStage), cancellationToken)
                    .ConfigureAwait(false);
                return new PackageImportResult(result.Success, PackageKind.Model, result.ModelName,
                    string.Empty, MapModelError(result.Error), result.Detail);
            }

            case PackageKind.Engine:
            {
                var result = await _engines
                    .ImportAsync(packagePath, Relay<EnginePackageProgress>(progress, MapEngineStage), cancellationToken)
                    .ConfigureAwait(false);
                return new PackageImportResult(result.Success, PackageKind.Engine, result.EngineName,
                    result.Variant, MapEngineError(result.Error), result.Detail, result.Version);
            }

            default:
                // 不支持的扩展名 → 提示可用格式；支持的归档里认不出引擎 → 提示不是可导入的发布包。
                if (!EngineArchive.IsSupported(packagePath))
                {
                    return PackageImportResult.Fail(PackageKind.Unknown, PackageImportError.UnsupportedArchive,
                        Path.GetExtension(packagePath));
                }

                if (!EngineArchive.IsTarGz(packagePath) && HasManifest(packagePath))
                {
                    // 有清单但不是模型 / 引擎格式（或清单损坏）：按「不是有效的离线包」提示。
                    return PackageImportResult.Fail(PackageKind.Unknown, PackageImportError.InvalidManifest);
                }

                return PackageImportResult.Fail(PackageKind.Unknown, PackageImportError.UnrecognizedArchive,
                    Path.GetFileName(packagePath));
        }
    }

    /// <summary>zip 里是否带清单（用来区分「格式未知的离线包」与「完全不认识的归档」）。</summary>
    private static bool HasManifest(string packagePath)
    {
        try
        {
            using var archive = ZipFile.OpenRead(packagePath);
            return archive.GetEntry(ModelPackageService.ManifestName) is not null;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>把两类包各自的分阶段进度折算成统一阶段；外层 progress 自己在 UI 线程收敛。</summary>
    private static IProgress<T>? Relay<T>(IProgress<PackageImportProgress>? progress,
        Func<T, (PackageImportStage Stage, string Current, int Done, int Total, double Percent)> map)
    {
        if (progress is null)
        {
            return null;
        }

        return new RelayProgress<T>(value =>
        {
            var (stage, current, done, total, percent) = map(value);
            progress.Report(new PackageImportProgress(stage, current, done, total, percent));
        });
    }

    private static (PackageImportStage, string, int, int, double) MapModelStage(ModelPackageProgress value)
        => (value.Stage switch
        {
            ModelPackageStage.Scanning => PackageImportStage.Scanning,
            ModelPackageStage.Verifying => PackageImportStage.Verifying,
            ModelPackageStage.Done => PackageImportStage.Done,
            _ => PackageImportStage.Importing
        }, value.Current, value.Done, value.Total, value.Percent);

    private static (PackageImportStage, string, int, int, double) MapEngineStage(EnginePackageProgress value)
        => (value.Stage switch
        {
            EnginePackageStage.Scanning => PackageImportStage.Scanning,
            EnginePackageStage.Verifying => PackageImportStage.Verifying,
            EnginePackageStage.Done => PackageImportStage.Done,
            _ => PackageImportStage.Importing
        }, value.Current, value.Done, value.Total, value.Percent);

    private static PackageImportError MapModelError(ModelPackageErrorCode code) => code switch
    {
        ModelPackageErrorCode.PackageNotFound => PackageImportError.PackageNotFound,
        ModelPackageErrorCode.InvalidManifest => PackageImportError.InvalidManifest,
        ModelPackageErrorCode.UnsupportedVersion => PackageImportError.UnsupportedVersion,
        ModelPackageErrorCode.BatchNotSupported => PackageImportError.BatchNotSupported,
        ModelPackageErrorCode.ModelNotInstalled => PackageImportError.ModelNotInstalled,
        ModelPackageErrorCode.UnknownModel => PackageImportError.UnknownModel,
        ModelPackageErrorCode.IntegrityMismatch => PackageImportError.IntegrityMismatch,
        ModelPackageErrorCode.UnsafePath => PackageImportError.UnsafePath,
        ModelPackageErrorCode.IoFailure => PackageImportError.IoFailure,
        _ => PackageImportError.None
    };

    private static PackageImportError MapEngineError(EnginePackageErrorCode code) => code switch
    {
        EnginePackageErrorCode.PackageNotFound => PackageImportError.PackageNotFound,
        EnginePackageErrorCode.InvalidManifest => PackageImportError.InvalidManifest,
        EnginePackageErrorCode.UnsupportedVersion => PackageImportError.UnsupportedVersion,
        EnginePackageErrorCode.EngineNotInstalled => PackageImportError.EngineNotInstalled,
        EnginePackageErrorCode.UnknownEngine => PackageImportError.UnknownEngine,
        EnginePackageErrorCode.PlatformMismatch => PackageImportError.PlatformMismatch,
        EnginePackageErrorCode.ExecutableMissing => PackageImportError.ExecutableMissing,
        EnginePackageErrorCode.IntegrityMismatch => PackageImportError.IntegrityMismatch,
        EnginePackageErrorCode.UnsafePath => PackageImportError.UnsafePath,
        EnginePackageErrorCode.UnsupportedArchive => PackageImportError.UnsupportedArchive,
        EnginePackageErrorCode.UnrecognizedArchive => PackageImportError.UnrecognizedArchive,
        EnginePackageErrorCode.IoFailure => PackageImportError.IoFailure,
        _ => PackageImportError.None
    };

    /// <summary>同步转发，避免内层 <see cref="Progress{T}"/> 再排一次 UI 队列。</summary>
    private sealed class RelayProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;

        public RelayProgress(Action<T> handler) => _handler = handler;

        public void Report(T value) => _handler(value);
    }
}