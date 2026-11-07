using Subline.Ai;
using Subline.Ai.Engine;
using Subline.Ai.Llm;
using Subline.Ai.Models;
using Xunit;

namespace Subline.Tests;

/// <summary>
/// 本地翻译模型接入：清单元数据、llama.cpp 引擎清单，以及「处理模型」下拉里
/// <c>local:&lt;id&gt;</c> 的解析与已安装模型定位。
/// </summary>
public sealed class LocalTranslateModelTests
{
    private const string ModelId = "hy-mt2-1.8b-q4_k_m";

    [Fact]
    public void 翻译模型按清单声明由_llamacpp_承载()
    {
        var descriptor = ModelCatalog.Find(ModelId);

        Assert.NotNull(descriptor);
        Assert.Equal(ModelKind.Translate, descriptor!.Kind);
        Assert.Equal(EngineSpecs.LlamaCppId, descriptor.EngineId);
        Assert.Equal("translate", descriptor.Subdirectory);
        Assert.Equal("Hy-MT2-1.8B-Q4_K_M.gguf", descriptor.FileName);
        Assert.Equal(1133080448, descriptor.SizeBytes);
        // 主源 + hf-mirror 镜像，下载器会按延迟择优。
        Assert.Equal(2, descriptor.DownloadUrls.Count);
        Assert.Contains(descriptor.DownloadUrls, url => url.Contains("huggingface.co", StringComparison.Ordinal));
        Assert.Contains(descriptor.DownloadUrls, url => url.Contains("hf-mirror.com", StringComparison.Ordinal));
    }

    [Fact]
    public void llamacpp_引擎清单可加载且带哈希校验()
    {
        var spec = EngineSpecs.Find(EngineSpecs.LlamaCppId);
        Assert.NotNull(spec);

        var manifest = EngineManifest.LoadDefault(spec!);
        Assert.True(manifest.CanDownload);

        if (spec!.Rid is not ("win-x64" or "win-arm64" or "linux-x64" or "linux-arm64" or "osx-arm64" or "osx-x64"))
        {
            return;
        }

        var assets = manifest.ForCurrentPlatform();
        Assert.NotEmpty(assets);
        Assert.All(assets, asset => Assert.Equal(64, asset.Sha256.Length));

        var url = manifest.ResolveUrl(assets[0]);
        Assert.NotNull(url);
        Assert.StartsWith("https://github.com/ggml-org/llama.cpp/releases/download/", url, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("local:hy-mt2-1.8b-q4_k_m", "hy-mt2-1.8b-q4_k_m")]
    [InlineData("LOCAL:foo", "foo")]
    public void 本地模型_id_前缀可解析(string profileId, string expected)
    {
        Assert.True(LlmClientRouter.TryGetLocalModelId(profileId, out var modelId));
        Assert.Equal(expected, modelId);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("openai")]
    [InlineData("local:")]
    public void 非本地取值不会被误判(string? profileId)
    {
        Assert.False(LlmClientRouter.TryGetLocalModelId(profileId, out var modelId));
        Assert.Equal(string.Empty, modelId);
    }

    [Fact]
    public void 只列出已安装且文件存在的翻译模型()
    {
        using var workspace = new TempDirectory();
        var installer = new FakeInstaller(workspace.Path);

        Directory.CreateDirectory(Path.Combine(workspace.Path, ModelId));
        File.WriteAllText(Path.Combine(workspace.Path, ModelId, "Hy-MT2-1.8B-Q4_K_M.gguf"), "stub");

        var installed = LocalTranslateModelLocator.ScanInstalled(installer);

        var model = Assert.Single(installed);
        Assert.Equal(ModelId, model.Id);
        Assert.Equal(EngineSpecs.LlamaCppId, model.EngineId);
        Assert.True(File.Exists(model.ModelPath));

        // 文件被删掉后不能再被选中，否则翻译时会以「未安装」失败。
        File.Delete(Path.Combine(workspace.Path, ModelId, "Hy-MT2-1.8B-Q4_K_M.gguf"));
        Assert.Empty(LocalTranslateModelLocator.ScanInstalled(installer));
        Assert.Null(LocalTranslateModelLocator.FindInstalled(installer, ModelId));
    }

    private sealed class FakeInstaller : IModelInstaller
    {
        public FakeInstaller(string modelsRoot) => ModelsRoot = modelsRoot;

        public string ModelsRoot { get; }

        /// <summary>只有翻译模型被视为已安装：其它条目与本用例无关，避免依赖清单顺序。</summary>
        public bool IsInstalled(ModelDescriptor model) => model.Kind == ModelKind.Translate;

        public string GetModelPath(ModelDescriptor model) => Path.Combine(ModelsRoot, model.Id);

        public long GetInstalledSize() => 0;

        public Task InstallAsync(ModelDescriptor model, IProgress<ModelInstallProgress>? progress,
            CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteAsync(ModelDescriptor model, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "subline-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }
}
