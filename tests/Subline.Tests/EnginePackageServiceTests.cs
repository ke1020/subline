using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Subline.Ai.Engine;
using Subline.Services;
using Xunit;

namespace Subline.Tests;

/// <summary>引擎包只做本机文件搬运：用临时目录 + 自定义 RID，不联网也不碰真实引擎目录。</summary>
public sealed class EnginePackageServiceTests : IDisposable
{
    private const string Rid = "test-rid";
    private const string Variant = "cpu";

    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "subline-engine-package-" + Guid.NewGuid().ToString("N"));

    public EnginePackageServiceTests() => Directory.CreateDirectory(_root);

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

    [Fact]
    public async Task ExportThenImportRestoresSingleEngine()
    {
        var (runtime, exePath) = CreateInstalledEngine();
        var service = CreateService();
        var package = Path.Combine(_root, "engine.zip");

        var exported = await service.ExportAsync(runtime, package);
        Assert.True(exported.Success, exported.Detail);
        Assert.Equal(runtime.Spec.DisplayName, exported.EngineName);
        Assert.Equal(Variant, exported.Variant);
        await AssertManifestAsync(package, runtime.Spec);

        Directory.Delete(runtime.Directory, recursive: true);
        var imported = await service.ImportAsync(package);

        Assert.True(imported.Success, imported.Detail);
        Assert.Equal(Variant, imported.Variant);
        Assert.True(File.Exists(exePath));
        Assert.Equal("engine binary", await File.ReadAllTextAsync(exePath));
        Assert.Equal("helper", await File.ReadAllTextAsync(Path.Combine(runtime.Directory, "lib", "helper.txt")));
    }

    [Fact]
    public async Task ImportReplacesExistingInstallation()
    {
        var (runtime, exePath) = CreateInstalledEngine();
        var service = CreateService();
        var package = Path.Combine(_root, "engine.zip");
        Assert.True((await service.ExportAsync(runtime, package)).Success);

        Directory.Delete(runtime.Directory, recursive: true);
        Directory.CreateDirectory(runtime.Directory);
        await File.WriteAllTextAsync(exePath, "old binary");

        var imported = await service.ImportAsync(package);

        Assert.True(imported.Success, imported.Detail);
        Assert.Equal("engine binary", await File.ReadAllTextAsync(exePath));
    }

    [Fact]
    public async Task ImportRejectsUnknownEngine()
    {
        var (runtime, _) = CreateInstalledEngine();
        var exporter = CreateService();
        var package = Path.Combine(_root, "engine.zip");
        Assert.True((await exporter.ExportAsync(runtime, package)).Success);

        var importer = new EnginePackageService(ToolsRootFor, new[] { EngineSpecs.AudioCpp }, Rid);
        var result = await importer.ImportAsync(package);

        Assert.False(result.Success);
        Assert.Equal(EnginePackageErrorCode.UnknownEngine, result.Error);
    }

    [Fact]
    public async Task ImportRejectsPackageForAnotherPlatform()
    {
        var (runtime, _) = CreateInstalledEngine();
        var exporter = CreateService();
        var package = Path.Combine(_root, "engine.zip");
        Assert.True((await exporter.ExportAsync(runtime, package)).Success);

        var importer = new EnginePackageService(ToolsRootFor, new[] { EngineSpecs.CrispAsr }, "linux-x64");
        var result = await importer.ImportAsync(package);

        Assert.False(result.Success);
        Assert.Equal(EnginePackageErrorCode.PlatformMismatch, result.Error);
    }

    [Fact]
    public async Task ImportRejectsTamperedPayload()
    {
        var (runtime, exePath) = CreateInstalledEngine();
        var service = CreateService();
        var package = Path.Combine(_root, "engine.zip");
        Assert.True((await service.ExportAsync(runtime, package)).Success);

        var entryName = $"{EnginePackageService.EngineFolder}/{runtime.Spec.ExecutableName}";
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Update))
        {
            archive.GetEntry(entryName)!.Delete();
            var entry = archive.CreateEntry(entryName, CompressionLevel.NoCompression);
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write("tampered");
        }

        Directory.Delete(runtime.Directory, recursive: true);
        var result = await service.ImportAsync(package);

        Assert.False(result.Success);
        Assert.Equal(EnginePackageErrorCode.IntegrityMismatch, result.Error);
        Assert.False(File.Exists(exePath));
    }

    [Fact]
    public async Task ImportRejectsUnrecognizedArchive()
    {
        var package = Path.Combine(_root, "plain.zip");
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            archive.CreateEntry("readme.txt");
        }

        var result = await CreateService().ImportAsync(package);

        Assert.False(result.Success);
        Assert.Equal(EnginePackageErrorCode.UnrecognizedArchive, result.Error);
    }

    [Fact]
    public async Task ImportRejectsUnsupportedArchiveFormat()
    {
        var package = Path.Combine(_root, "engine.7z");
        await File.WriteAllTextAsync(package, "not an archive");

        var result = await CreateService().ImportAsync(package);

        Assert.False(result.Success);
        Assert.Equal(EnginePackageErrorCode.UnsupportedArchive, result.Error);
    }

    [Fact]
    public async Task ImportOfficialZipInstallsEngineFromNestedDirectory()
    {
        var spec = EngineSpecs.CrispAsr;
        var package = Path.Combine(_root, "crispasr-test-rid-cpu.zip");
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            // 官方 Windows 包：一层根目录 + bin/ 放可执行文件和同目录依赖。
            WriteEntry(archive, $"crispasr-0.8.59/bin/{spec.ExecutableName}", "official binary");
            WriteEntry(archive, "crispasr-0.8.59/bin/ggml.dll", "dll");
            WriteEntry(archive, "crispasr-0.8.59/README.txt", "readme");
        }

        var result = await CreateService().ImportAsync(package);

        Assert.True(result.Success, result.Detail);
        Assert.Equal(Variant, result.Variant);
        var target = Path.Combine(ToolsRootFor(spec), Rid, Variant);
        Assert.Equal("official binary", await File.ReadAllTextAsync(Path.Combine(target, spec.ExecutableName)));
        Assert.Equal("dll", await File.ReadAllTextAsync(Path.Combine(target, "ggml.dll")));
        Assert.Equal("readme", await File.ReadAllTextAsync(Path.Combine(target, "README.txt")));
        Assert.False(Directory.Exists(Path.Combine(target, "bin")));
    }

    [Fact]
    public async Task ImportOfficialTarGzInstallsEngineAndMaterializesLinks()
    {
        var spec = EngineSpecs.CrispAsr;
        var package = Path.Combine(_root, "crispasr-test-rid-vulkan.tar.gz");
        using (var file = File.Create(package))
        using (var gzip = new GZipStream(file, CompressionMode.Compress))
        using (var writer = new TarWriter(gzip))
        {
            WriteTarEntry(writer, $"crispasr-0.8.59/{spec.ExecutableName}", "official binary");
            WriteTarEntry(writer, "crispasr-0.8.59/libggml.so.0", "library");
            writer.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "crispasr-0.8.59/libggml.so")
            {
                LinkName = "libggml.so.0"
            });
        }

        var result = await CreateService().ImportAsync(package);

        Assert.True(result.Success, result.Detail);
        Assert.Equal("vulkan", result.Variant);
        var target = Path.Combine(ToolsRootFor(spec), Rid, "vulkan");
        Assert.True(File.Exists(Path.Combine(target, spec.ExecutableName)));
        // zip / tar 的软链接不能留到安装目录：导入端必须落成实体文件。
        Assert.Equal("library", await File.ReadAllTextAsync(Path.Combine(target, "libggml.so")));
    }

    [Fact]
    public async Task ImportOfficialArchiveForAnotherPlatformIsRejected()
    {
        var spec = EngineSpecs.CrispAsr;
        var otherPlatformName = spec.ExecutableName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? spec.ExecutableName[..^4]
            : spec.ExecutableName + ".exe";
        var package = Path.Combine(_root, "crispasr-test-rid-cpu.tar.gz");
        using (var file = File.Create(package))
        using (var gzip = new GZipStream(file, CompressionMode.Compress))
        using (var writer = new TarWriter(gzip))
        {
            WriteTarEntry(writer, $"crispasr-0.8.59/{otherPlatformName}", "binary for another OS");
        }

        var result = await CreateService().ImportAsync(package);

        Assert.False(result.Success);
        Assert.Equal(EnginePackageErrorCode.PlatformMismatch, result.Error);
    }

    [Fact]
    public void LooksLikeEngineBuildOnlyAcceptsKnownExecutables()
    {
        var spec = EngineSpecs.CrispAsr;
        var official = Path.Combine(_root, "crispasr-test-rid-cpu.zip");
        using (var archive = ZipFile.Open(official, ZipArchiveMode.Create))
        {
            WriteEntry(archive, $"crispasr/{spec.ExecutableName}", "binary");
        }

        var plain = Path.Combine(_root, "plain.zip");
        using (var archive = ZipFile.Open(plain, ZipArchiveMode.Create))
        {
            archive.CreateEntry("readme.txt");
        }

        var service = CreateService();
        Assert.True(service.LooksLikeEngineBuild(official));
        Assert.False(service.LooksLikeEngineBuild(plain));
        Assert.False(service.LooksLikeEngineBuild(Path.Combine(_root, "missing.zip")));
    }

    [Fact]
    public async Task ExportMissingEngineFails()
    {
        var spec = EngineSpecs.CrispAsr;
        var directory = Path.Combine(ToolsRootFor(spec), Rid, Variant);
        var runtime = new EngineRuntime(spec, Path.Combine(directory, spec.ExecutableName),
            directory, Variant, null, false);
        var package = Path.Combine(_root, "engine.zip");

        var result = await CreateService().ExportAsync(runtime, package);

        Assert.False(result.Success);
        Assert.Equal(EnginePackageErrorCode.EngineNotInstalled, result.Error);
        Assert.False(File.Exists(package));
    }

    [Fact]
    public void SuggestedFileNameContainsEngineAndVariant()
    {
        var (runtime, _) = CreateInstalledEngine();
        var name = EnginePackageService.SuggestedFileName(runtime);

        Assert.EndsWith(".zip", name);
        Assert.Contains(runtime.Spec.Id, name);
        Assert.Contains(Variant, name);
    }

    private EnginePackageService CreateService()
        => new(ToolsRootFor, new[] { EngineSpecs.CrispAsr }, Rid);

    private string ToolsRootFor(EngineSpec spec) => Path.Combine(_root, "tools", spec.ToolsDirectory);

    private (EngineRuntime Runtime, string ExecutablePath) CreateInstalledEngine()
    {
        var spec = EngineSpecs.CrispAsr;
        var directory = Path.Combine(ToolsRootFor(spec), Rid, Variant);
        Directory.CreateDirectory(Path.Combine(directory, "lib"));
        var exePath = Path.Combine(directory, spec.ExecutableName);
        File.WriteAllText(exePath, "engine binary");
        File.WriteAllText(Path.Combine(directory, "lib", "helper.txt"), "helper");
        return (new EngineRuntime(spec, exePath, directory, Variant, "1.2.3", false), exePath);
    }

    private static void WriteEntry(ZipArchive archive, string name, string content)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
        using var stream = entry.Open();
        using var writer = new StreamWriter(stream, Encoding.UTF8);
        writer.Write(content);
    }

    private static void WriteTarEntry(TarWriter writer, string name, string content)
    {
        writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name)
        {
            DataStream = new MemoryStream(Encoding.UTF8.GetBytes(content))
        });
    }

    private static async Task AssertManifestAsync(string package, EngineSpec spec)
    {
        using var archive = ZipFile.OpenRead(package);
        using var reader = new StreamReader(archive.GetEntry(EnginePackageService.ManifestName)!.Open());
        using var document = JsonDocument.Parse(await reader.ReadToEndAsync());

        Assert.Equal(EnginePackageService.FormatId, document.RootElement.GetProperty("format").GetString());
        Assert.Equal(spec.Id, document.RootElement.GetProperty("engineId").GetString());
        Assert.Equal(Rid, document.RootElement.GetProperty("rid").GetString());
        Assert.Equal(Variant, document.RootElement.GetProperty("variant").GetString());

        var files = document.RootElement.GetProperty("files");
        Assert.Contains(files.EnumerateArray(), file =>
            file.GetProperty("path").GetString() == $"{EnginePackageService.EngineFolder}/{spec.ExecutableName}"
            && !string.IsNullOrWhiteSpace(file.GetProperty("sha256").GetString()));
    }
}
