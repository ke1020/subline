using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Subline.Ai.Models;
using Subline.Services;
using Xunit;

namespace Subline.Tests;

/// <summary>模型包服务只做本机单模型文件搬运，用例用临时目录 + 假安装器，不联网也不碰真实模型。</summary>
public sealed class ModelPackageServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "subline-model-package-" + Guid.NewGuid().ToString("N"));

    public ModelPackageServiceTests()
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

    [Fact]
    public async Task ExportThenImportRestoresSingleModel()
    {
        var model = Descriptor("model-a");
        var installer = new FakeInstaller(Path.Combine(_root, "models"));
        var source = CreateWeights(installer, model, "offline weights");

        var package = Path.Combine(_root, "model-a.zip");
        var service = new ModelPackageService(installer, new[] { model });

        var exported = await service.ExportAsync(model, package);
        Assert.True(exported.Success, exported.Detail);
        Assert.Equal(model.Name, exported.ModelName);
        Assert.True(File.Exists(package));
        await AssertManifestAsync(package, model);

        Directory.Delete(installer.GetModelPath(model), recursive: true);
        var imported = await service.ImportAsync(package);

        Assert.True(imported.Success, imported.Detail);
        Assert.Equal(model.Name, imported.ModelName);
        Assert.Equal("offline weights", await File.ReadAllTextAsync(source));
    }

    /// <summary>导出以单个为单位：本机装了两个模型，包里只能有指定的那一个。</summary>
    [Fact]
    public async Task ExportOnlyPacksTheRequestedModel()
    {
        var first = Descriptor("model-a");
        var second = Descriptor("model-b");
        var installer = new FakeInstaller(Path.Combine(_root, "models"));
        CreateWeights(installer, first, "a");
        CreateWeights(installer, second, "b");

        var package = Path.Combine(_root, "model-a.zip");
        var service = new ModelPackageService(installer, new[] { first, second });
        var result = await service.ExportAsync(first, package);

        Assert.True(result.Success, result.Detail);
        await AssertManifestAsync(package, first);
        using var archive = ZipFile.OpenRead(package);
        Assert.NotNull(archive.GetEntry($"models/{first.Id}/weights.bin"));
        Assert.Null(archive.GetEntry($"models/{second.Id}/weights.bin"));
    }

    [Fact]
    public async Task ExportUninstalledModelFails()
    {
        var model = Descriptor("model-a");
        var installer = new FakeInstaller(Path.Combine(_root, "models"));
        var service = new ModelPackageService(installer, new[] { model });

        var result = await service.ExportAsync(model, Path.Combine(_root, "package.zip"));

        Assert.False(result.Success);
        Assert.Equal(ModelPackageErrorCode.ModelNotInstalled, result.Error);
        Assert.False(File.Exists(Path.Combine(_root, "package.zip")));
    }

    [Fact]
    public async Task ImportRejectsTamperedPayload()
    {
        var model = Descriptor("model-a");
        var installer = new FakeInstaller(Path.Combine(_root, "models"));
        var source = CreateWeights(installer, model, "original");

        var package = Path.Combine(_root, "package.zip");
        var service = new ModelPackageService(installer, new[] { model });
        Assert.True((await service.ExportAsync(model, package)).Success);

        using (var archive = ZipFile.Open(package, ZipArchiveMode.Update))
        {
            archive.GetEntry($"models/{model.Id}/weights.bin")!.Delete();
            var entry = archive.CreateEntry($"models/{model.Id}/weights.bin", CompressionLevel.NoCompression);
            using var writer = new StreamWriter(entry.Open(), Encoding.UTF8);
            writer.Write("tampered");
        }

        Directory.Delete(installer.GetModelPath(model), recursive: true);
        var imported = await service.ImportAsync(package);

        Assert.False(imported.Success);
        Assert.Equal(ModelPackageErrorCode.IntegrityMismatch, imported.Error);
        Assert.False(File.Exists(source));
    }

    /// <summary>清单外模型不再静默跳过，而是明确报错，避免用户以为导入成功。</summary>
    [Fact]
    public async Task ImportRejectsUnknownModel()
    {
        var model = Descriptor("model-a");
        var exporter = new FakeInstaller(Path.Combine(_root, "models"));
        CreateWeights(exporter, model, "payload");

        var package = Path.Combine(_root, "package.zip");
        Assert.True((await new ModelPackageService(exporter, new[] { model }).ExportAsync(model, package)).Success);

        var importer = new FakeInstaller(Path.Combine(_root, "models-other"));
        var result = await new ModelPackageService(importer, new[] { Descriptor("model-b") })
            .ImportAsync(package);

        Assert.False(result.Success);
        Assert.Equal(ModelPackageErrorCode.UnknownModel, result.Error);
        Assert.False(File.Exists(Path.Combine(importer.GetModelPath(model), "weights.bin")));
    }

    /// <summary>批量包（manifest 含多个模型）必须拒绝，不能只取第一个悄悄导入。</summary>
    [Fact]
    public async Task ImportRejectsBatchPackage()
    {
        var installer = new FakeInstaller(Path.Combine(_root, "models"));
        var package = Path.Combine(_root, "batch.zip");
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            var manifest = JsonSerializer.Serialize(new
            {
                format = ModelPackageService.FormatId,
                version = ModelPackageService.FormatVersion,
                createdUtc = string.Empty,
                models = new[]
                {
                    new { id = "model-a", name = "model-a", files = Array.Empty<object>() },
                    new { id = "model-b", name = "model-b", files = Array.Empty<object>() }
                }
            });

            using var writer = new StreamWriter(archive.CreateEntry(ModelPackageService.ManifestName).Open(),
                Encoding.UTF8);
            await writer.WriteAsync(manifest);
        }

        var result = await new ModelPackageService(installer,
            new[] { Descriptor("model-a"), Descriptor("model-b") }).ImportAsync(package);

        Assert.False(result.Success);
        Assert.Equal(ModelPackageErrorCode.BatchNotSupported, result.Error);
    }

    [Fact]
    public async Task ImportRejectsPackageWithoutManifest()
    {
        var installer = new FakeInstaller(Path.Combine(_root, "models"));
        var package = Path.Combine(_root, "plain.zip");
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Create))
        {
            archive.CreateEntry("readme.txt");
        }

        var result = await new ModelPackageService(installer, Array.Empty<ModelDescriptor>())
            .ImportAsync(package);

        Assert.False(result.Success);
        Assert.Equal(ModelPackageErrorCode.InvalidManifest, result.Error);
    }

    [Fact]
    public void SuggestedFileNameUsesModelId()
    {
        Assert.Equal("model-a.zip", ModelPackageService.SuggestedFileName(Descriptor("model-a")));
    }

    private static string CreateWeights(FakeInstaller installer, ModelDescriptor model, string content)
    {
        var path = Path.Combine(installer.GetModelPath(model), "weights.bin");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    /// <summary>单模型包：manifest 恰好一个模型，且每个文件带 sha256。</summary>
    private static async Task AssertManifestAsync(string package, ModelDescriptor model)
    {
        using var archive = ZipFile.OpenRead(package);
        using var reader = new StreamReader(archive.GetEntry(ModelPackageService.ManifestName)!.Open());
        var json = await reader.ReadToEndAsync();
        using var document = JsonDocument.Parse(json);
        var models = document.RootElement.GetProperty("models");
        Assert.Equal(1, models.GetArrayLength());
        Assert.Equal(model.Id, models[0].GetProperty("id").GetString());

        var file = models[0].GetProperty("files")[0];
        Assert.Equal($"models/{model.Id}/weights.bin", file.GetProperty("path").GetString());
        Assert.False(string.IsNullOrWhiteSpace(file.GetProperty("sha256").GetString()));
    }

    private static ModelDescriptor Descriptor(string id) => new(
        id, id, "auto", new[] { "zh", "en" }, false, "Q4",
        1, "weights.bin", ModelArchiveKind.Gguf,
        Array.Empty<string>(), new Dictionary<string, string>(),
        Kind: ModelKind.Asr);

    private sealed class FakeInstaller : IModelInstaller
    {
        public FakeInstaller(string root) => ModelsRoot = root;

        public string ModelsRoot { get; }

        public bool IsInstalled(ModelDescriptor model)
            => Directory.Exists(GetModelPath(model))
               && Directory.EnumerateFiles(GetModelPath(model), "*", SearchOption.AllDirectories).Any();

        public string GetModelPath(ModelDescriptor model)
            => string.IsNullOrWhiteSpace(model.Subdirectory)
                ? Path.Combine(ModelsRoot, model.Id)
                : Path.Combine(ModelsRoot, model.Subdirectory, model.Id);

        public long GetInstalledSize() => 0;

        public Task InstallAsync(ModelDescriptor model, IProgress<ModelInstallProgress>? progress,
            CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteAsync(ModelDescriptor model, CancellationToken cancellationToken)
        {
            var path = GetModelPath(model);
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }

            return Task.CompletedTask;
        }
    }
}
