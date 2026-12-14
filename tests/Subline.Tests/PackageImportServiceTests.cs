using System.IO.Compression;

using Subline.Ai.Engine;
using Subline.Ai.Models;
using Subline.Services;
using Xunit;

namespace Subline.Tests;

/// <summary>统一导入只负责识别类别与分派；这里用临时 zip 验证识别，不依赖真实模型目录。</summary>
public sealed class PackageImportServiceTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "subline-package-import-" + Guid.NewGuid().ToString("N"));

    public PackageImportServiceTests()
    {
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
            // 清理失败不影响断言结果。
        }
    }

    [Theory]
    [InlineData(ModelPackageService.FormatId, PackageKind.Model)]
    [InlineData(EnginePackageService.FormatId, PackageKind.Engine)]
    [InlineData("subline-other-package", PackageKind.Unknown)]
    public void Detect_reads_manifest_format(string format, PackageKind expected)
    {
        var path = Path.Combine(_root, "package.zip");
        WritePackage(path, format);

        Assert.Equal(expected, CreateService().Detect(path));
    }

    [Fact]
    public void Detect_treats_missing_or_damaged_file_as_unknown()
    {
        var service = CreateService();
        Assert.Equal(PackageKind.Unknown, service.Detect(Path.Combine(_root, "missing.zip")));

        var damaged = Path.Combine(_root, "damaged.zip");
        File.WriteAllText(damaged, "not a zip");
        Assert.Equal(PackageKind.Unknown, service.Detect(damaged));
    }

    [Fact]
    public void IsPackageFile_accepts_zip_and_tarball()
    {
        var service = CreateService();
        Assert.True(service.IsPackageFile(Path.Combine(_root, "a.zip")));
        Assert.True(service.IsPackageFile(Path.Combine(_root, "a.ZIP")));
        Assert.True(service.IsPackageFile(Path.Combine(_root, "a.tar.gz")));
        Assert.True(service.IsPackageFile(Path.Combine(_root, "a.tgz")));
        Assert.False(service.IsPackageFile(Path.Combine(_root, "a.mp4")));
        Assert.False(service.IsPackageFile(string.Empty));
    }

    [Fact]
    public void Detect_recognizes_official_engine_archive_without_manifest()
    {
        var spec = EngineSpecs.CrispAsr;
        var path = Path.Combine(_root, "crispasr-win-x64-cpu.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            archive.CreateEntry($"crispasr-0.8.59/{spec.ExecutableName}");
        }

        var engines = new EnginePackageService(_ => _root, EngineSpecs.All, "test-rid");
        var service = new PackageImportService(new StubModelPackageService(), engines);

        Assert.Equal(PackageKind.Engine, service.Detect(path));
    }

    [Fact]
    public async Task Import_unsupported_extension_reports_unsupported_archive()
    {
        var path = Path.Combine(_root, "engine.7z");
        await File.WriteAllTextAsync(path, "not an archive");

        var result = await CreateService().ImportAsync(path);

        Assert.False(result.Success);
        Assert.Equal(PackageImportError.UnsupportedArchive, result.Error);
    }

    [Fact]
    public async Task Import_unrecognized_zip_reports_unrecognized_archive()
    {
        var path = Path.Combine(_root, "plain.zip");
        using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            archive.CreateEntry("readme.txt");
        }

        var result = await CreateService().ImportAsync(path);

        Assert.False(result.Success);
        Assert.Equal(PackageImportError.UnrecognizedArchive, result.Error);
    }

    [Fact]
    public async Task Import_unknown_package_reports_invalid_manifest()
    {
        var path = Path.Combine(_root, "other.zip");
        WritePackage(path, "subline-other-package");

        var result = await CreateService().ImportAsync(path);

        Assert.False(result.Success);
        Assert.Equal(PackageKind.Unknown, result.Kind);
        Assert.Equal(PackageImportError.InvalidManifest, result.Error);
    }

    [Fact]
    public async Task Import_missing_package_reports_not_found()
    {
        var result = await CreateService().ImportAsync(Path.Combine(_root, "missing.zip"));

        Assert.False(result.Success);
        Assert.Equal(PackageImportError.PackageNotFound, result.Error);
    }

    private static PackageImportService CreateService()
        => new(new StubModelPackageService(), new StubEnginePackageService());

    private static void WritePackage(string path, string format)
    {
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using var stream = archive.CreateEntry("manifest.json").Open();
        using var writer = new StreamWriter(stream);
        writer.Write($$"""{"format":"{{format}}"}""");
    }

    private sealed class StubModelPackageService : IModelPackageService
    {
        public Task<ModelPackageResult> ExportAsync(ModelDescriptor model, string destinationPath,
            IProgress<ModelPackageProgress>? progress = null, CancellationToken cancellationToken = default)
            => Task.FromResult(ModelPackageResult.Fail(ModelPackageErrorCode.IoFailure));

        public Task<ModelPackageResult> ImportAsync(string packagePath,
            IProgress<ModelPackageProgress>? progress = null, CancellationToken cancellationToken = default)
            => Task.FromResult(ModelPackageResult.Fail(ModelPackageErrorCode.IoFailure));
    }

    private sealed class StubEnginePackageService : IEnginePackageService
    {
        public bool LooksLikeEngineBuild(string archivePath) => false;

        public Task<EnginePackageResult> ExportAsync(EngineRuntime runtime, string destinationPath,
            IProgress<EnginePackageProgress>? progress = null, CancellationToken cancellationToken = default)
            => Task.FromResult(EnginePackageResult.Fail(EnginePackageErrorCode.IoFailure));

        public Task<EnginePackageResult> ImportAsync(string packagePath,
            IProgress<EnginePackageProgress>? progress = null, CancellationToken cancellationToken = default)
            => Task.FromResult(EnginePackageResult.Fail(EnginePackageErrorCode.IoFailure));
    }
}