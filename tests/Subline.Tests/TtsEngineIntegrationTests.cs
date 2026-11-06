using System.IO.Compression;

using Subline.Ai.Engine;
using Subline.Ai.Models;
using Subline.Ai.Tts;
using Subline.Core;
using Xunit;

namespace Subline.Tests;

/// <summary>
/// 多引擎接入的约束：模型清单的 engine 字段、audio.cpp 清单的完整性、
/// 以及「哪些引擎允许不带参考音频」这类会影响配音链路的判定。
/// </summary>
public sealed class TtsEngineIntegrationTests
{
    private const string MingModelId = "ming-3.0-tts-0.5b-q8_0";

    [Fact]
    public void Ming_model_is_registered_as_audiocpp_tts()
    {
        var descriptor = ModelCatalog.Find(MingModelId);

        Assert.NotNull(descriptor);
        Assert.Equal(ModelKind.Tts, descriptor!.Kind);
        Assert.Equal(EngineSpecs.AudioCppId, descriptor.EngineId);
        Assert.Equal("ming3_tts", descriptor.Backend);
        Assert.Equal("tts", descriptor.Subdirectory);
        Assert.EndsWith(".gguf", descriptor.FileName, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(ModelArchiveKind.Gguf, descriptor.Archive);
    }

    [Fact]
    public void Ming_model_is_self_contained_and_covers_seven_languages()
    {
        var descriptor = ModelCatalog.Find(MingModelId);

        Assert.NotNull(descriptor);
        Assert.Equal(1742280896, descriptor!.SizeBytes);
        Assert.Equal(
            new[] { "de", "en", "es", "fr", "ja", "ko", "zh" },
            descriptor.Languages.OrderBy(code => code, StringComparer.Ordinal));

        // 上游把 backbone 与 codec 打进同一个 GGUF，清单里不该再要求额外的 codec 文件。
        Assert.Single(descriptor.Files);
        Assert.Empty(descriptor.RequiredFilePatterns);
        // 顺序由 MirrorSelector 在运行时按延迟决定，清单里只需两个源都在。
        Assert.Contains(descriptor.DownloadUrls, url =>
            url.Contains("huggingface.co", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(descriptor.DownloadUrls, url =>
            url.Contains("hf-mirror.com", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Unknown_engine_falls_back_to_crispasr()
    {
        Assert.Equal(EngineSpecs.CrispAsrId, EngineSpecs.Resolve(null).Id);
        Assert.Equal(EngineSpecs.CrispAsrId, EngineSpecs.Resolve(string.Empty).Id);
        Assert.Equal(EngineSpecs.CrispAsrId, EngineSpecs.Resolve("soprano").Id);
        Assert.Equal(EngineSpecs.AudioCppId, EngineSpecs.Resolve("AudioCpp").Id);
    }

    [Fact]
    public void Engines_are_isolated_by_tools_directory_and_executable()
    {
        Assert.Equal(Path.Combine("tools", "crispasr", EngineSpecs.CrispAsr.Rid, "cpu"),
            EngineSpecs.CrispAsr.GetInstallDirectory(".", "cpu").TrimStart('.', Path.DirectorySeparatorChar));
        Assert.Equal(Path.Combine("tools", "audiocpp", EngineSpecs.AudioCpp.Rid, "vulkan"),
            EngineSpecs.AudioCpp.GetInstallDirectory(".", "vulkan").TrimStart('.', Path.DirectorySeparatorChar));

        Assert.NotEqual(EngineSpecs.CrispAsr.ManifestResource, EngineSpecs.AudioCpp.ManifestResource);
        Assert.NotEqual(EngineSpecs.CrispAsr.ExecutableName, EngineSpecs.AudioCpp.ExecutableName);
    }

    [Fact]
    public void AudioCpp_manifest_covers_current_platform_with_verifiable_assets()
    {
        var manifest = EngineManifest.LoadDefault(EngineSpecs.AudioCpp);
        var assets = manifest.ForCurrentPlatform();

        Assert.True(manifest.CanDownload);
        Assert.NotEmpty(assets);

        foreach (var asset in assets)
        {
            Assert.InRange(asset.SizeBytes, 1, long.MaxValue);
            Assert.Equal(64, asset.Sha256.Length);
            Assert.Matches("^[0-9a-f]{64}$", asset.Sha256);
            Assert.True(asset.Archive is "zip" or "tar.gz");

            var url = manifest.ResolveUrl(asset);
            Assert.NotNull(url);
            Assert.Contains(manifest.Version, url!, StringComparison.Ordinal);
            Assert.EndsWith(asset.FileName, url!, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AudioCpp_variants_are_ranked_gpu_first()
    {
        var manifest = EngineManifest.LoadDefault(EngineSpecs.AudioCpp);
        var ranked = manifest.ForCurrentPlatform()
            .OrderBy(asset => EngineSpecs.AudioCpp.VariantRank(asset.Variant))
            .ToList();

        Assert.False(string.IsNullOrEmpty(ranked[0].Variant));
        Assert.True(EngineSpecs.AudioCpp.VariantRank(ranked[0].Variant)
                    <= EngineSpecs.AudioCpp.VariantRank(ranked[^1].Variant));
    }

    [Fact]
    public void Installer_and_locator_resolve_the_same_tools_root()
    {
        var baseDirectory = Path.Combine(Path.GetTempPath(), "subline-engine-root-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(baseDirectory);

        try
        {
            foreach (var spec in EngineSpecs.All)
            {
                var installer = new EngineInstaller(spec, EngineManifest.LoadDefault(spec),
                    new NetworkOptions(), baseDirectory);
                var locator = new EngineLocator(spec, baseDirectory);

                // 安装写哪里、查找就必须查哪里：历史上两者各算一次「可写根」，
                // 安装目录下没有 tools/<id> 时会装到用户数据目录，定位器却只看安装目录。
                Assert.Equal(installer.ToolsRoot, locator.ToolsRoot);

                var asset = EngineManifest.LoadDefault(spec).ForCurrentPlatform().First();
                var target = installer.GetTargetDirectory(asset);
                Assert.StartsWith(locator.GetInstallDirectory(asset.Variant), target,
                    StringComparison.OrdinalIgnoreCase);
            }
        }
        finally
        {
            TryDeleteDirectory(baseDirectory);
        }
    }

    [Fact]
    public async Task Installed_audio_cpp_package_is_visible_to_locator()
    {
        var baseDirectory = Path.Combine(Path.GetTempPath(), "subline-engine-install-" + Guid.NewGuid().ToString("N"));
        var legacyTools = Path.Combine(baseDirectory, "tools", "audiocpp");
        Directory.CreateDirectory(legacyTools);

        var zipPath = Path.Combine(baseDirectory, "engine.zip");
        var spec = EngineSpecs.AudioCpp;
        var asset = new EngineAsset("cpu", "engine.zip", "zip", string.Empty, 0);

        try
        {
            // 模拟 audio.cpp 便携包：顶层文件夹 + bin/ 放可执行文件与同目录依赖。
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                WriteEntry(archive, "audio-v0.9.4-bin-windows-x64-cpu-portable/README.txt", "readme");
                WriteEntry(archive, "audio-v0.9.4-bin-windows-x64-cpu-portable/bin/audiocpp_server.exe", "exe");
                WriteEntry(archive, "audio-v0.9.4-bin-windows-x64-cpu-portable/bin/ggml.dll", "dll");
            }

            var installer = new EngineInstaller(spec, EngineManifest.LoadDefault(spec),
                new NetworkOptions(), baseDirectory);
            var runtime = await installer.InstallFromArchiveAsync(asset, zipPath, null, CancellationToken.None);

            var target = installer.GetTargetDirectory(asset);
            Assert.True(File.Exists(Path.Combine(target, spec.ExecutableName)), "可执行文件应被上提到变体目录根");
            Assert.True(File.Exists(Path.Combine(target, "ggml.dll")), "同目录依赖应一并上提");
            Assert.Equal(spec.ExecutableName, Path.GetFileName(runtime.ExecutablePath));

            var locator = new EngineLocator(spec, baseDirectory);
            var found = locator.Resolve(null, EngineVariantPreference.Auto, managedOnly: true);
            Assert.NotNull(found);
            Assert.Equal("cpu", found!.Variant);
            Assert.Equal(target, found.Directory, ignoreCase: true);
        }
        finally
        {
            TryDeleteDirectory(baseDirectory);
        }
    }

    private static void WriteEntry(ZipArchive archive, string entryName, string content)
    {
        var entry = archive.CreateEntry(entryName);
        using var writer = new StreamWriter(entry.Open());
        writer.Write(content);
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public void Reference_voice_is_optional_only_for_audiocpp()
    {
        Assert.True(TtsModelLocator.UsesOptionalReferenceVoice(EngineSpecs.AudioCppId));
        Assert.False(TtsModelLocator.UsesOptionalReferenceVoice(EngineSpecs.CrispAsrId));
        Assert.False(TtsModelLocator.UsesOptionalReferenceVoice(null));
    }

    [Fact]
    public void Language_option_is_advertised_only_for_audiocpp()
    {
        Assert.True(TtsModelLocator.SupportsLanguageOption(EngineSpecs.AudioCppId));
        Assert.False(TtsModelLocator.SupportsLanguageOption(EngineSpecs.CrispAsrId));

        // Ming 走 audio.cpp，因此不该被当成「必须给参考文本」的克隆后端。
        var ming = ModelCatalog.Find(MingModelId);
        Assert.NotNull(ming);
        Assert.False(TtsModelLocator.RequiresReferenceText(ming!.Backend!));
    }
}
