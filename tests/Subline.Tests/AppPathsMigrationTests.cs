using Subline.Core;
using Xunit;

namespace Subline.Tests;

/// <summary>旧版组件迁移：两个根目录都注入临时目录，不触碰真实用户数据目录。</summary>
public sealed class AppPathsMigrationTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "subline-tools-migration-" + Guid.NewGuid().ToString("N"));

    private string AppTools => Path.Combine(_root, "app", "tools");
    private string LegacyTools => Path.Combine(_root, "legacy", "tools");

    public AppPathsMigrationTests() => Directory.CreateDirectory(_root);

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
    public void MigratesLegacyEngineIntoApplicationTools()
    {
        var source = Path.Combine(LegacyTools, "llamacpp", "win-x64", "cpu");
        Directory.CreateDirectory(source);
        var fileName = OperatingSystem.IsWindows() ? "llama-server.exe" : "llama-server";
        File.WriteAllText(Path.Combine(source, fileName), "engine binary");
        Directory.CreateDirectory(Path.Combine(LegacyTools, "ffmpeg"));
        File.WriteAllText(Path.Combine(LegacyTools, "ffmpeg", "ffmpeg.exe"), "ffmpeg binary");

        AppPaths.MigrateLegacyTools(AppTools, LegacyTools);

        Assert.Equal("engine binary",
            File.ReadAllText(Path.Combine(AppTools, "llamacpp", "win-x64", "cpu", fileName)));
        Assert.Equal("ffmpeg binary", File.ReadAllText(Path.Combine(AppTools, "ffmpeg", "ffmpeg.exe")));
        Assert.False(Directory.Exists(LegacyTools));
    }

    [Fact]
    public void DoesNotOverwriteExistingApplicationInstallation()
    {
        var relative = Path.Combine("llamacpp", "win-x64", "cpu", "llama-server.exe");
        var sourceFile = Path.Combine(LegacyTools, relative);
        var targetFile = Path.Combine(AppTools, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(sourceFile)!);
        Directory.CreateDirectory(Path.GetDirectoryName(targetFile)!);
        File.WriteAllText(sourceFile, "old");
        File.WriteAllText(targetFile, "new");

        AppPaths.MigrateLegacyTools(AppTools, LegacyTools);

        Assert.Equal("new", File.ReadAllText(targetFile));
    }

    [Fact]
    public void RootLevelLegacyFilesAreMigrated()
    {
        Directory.CreateDirectory(LegacyTools);
        File.WriteAllText(Path.Combine(LegacyTools, "ffmpeg.exe"), "ffmpeg binary");

        AppPaths.MigrateLegacyTools(AppTools, LegacyTools);

        Assert.Equal("ffmpeg binary", File.ReadAllText(Path.Combine(AppTools, "ffmpeg.exe")));
        Assert.False(Directory.Exists(LegacyTools));
    }

    [Fact]
    public void MissingLegacyDirectoryIsNoop()
    {
        AppPaths.MigrateLegacyTools(AppTools, LegacyTools);

        Assert.False(Directory.Exists(AppTools));
    }

    [Fact]
    public void SameRootDoesNotDeleteAnything()
    {
        var path = Path.Combine(_root, "same-tools");
        Directory.CreateDirectory(path);
        var file = Path.Combine(path, "keep.txt");
        File.WriteAllText(file, "keep");

        AppPaths.MigrateLegacyTools(path, path);

        Assert.Equal("keep", File.ReadAllText(file));
    }

    [Fact]
    public void BundledModelsAreCopiedIntoUserDataWithoutRemovingSource()
    {
        var bundled = Path.Combine(_root, "app", "models");
        var target = Path.Combine(_root, "data", "models");
        var sourceFile = Path.Combine(bundled, "asr", "sensevoice", "model.gguf");
        Directory.CreateDirectory(Path.GetDirectoryName(sourceFile)!);
        File.WriteAllText(sourceFile, "bundled");

        AppPaths.SeedBundledModels(bundled, target);

        Assert.Equal("bundled", File.ReadAllText(Path.Combine(target, "asr", "sensevoice", "model.gguf")));
        Assert.True(File.Exists(sourceFile));
        Assert.True(File.Exists(Path.Combine(target, AppPaths.BundledModelsMarkerName)));
    }

    [Fact]
    public void BundledModelsDoNotOverwriteUserFiles()
    {
        var bundled = Path.Combine(_root, "app", "models");
        var target = Path.Combine(_root, "data", "models");
        Directory.CreateDirectory(Path.Combine(bundled, "asr"));
        Directory.CreateDirectory(Path.Combine(target, "asr"));
        File.WriteAllText(Path.Combine(bundled, "asr", "model.gguf"), "bundled");
        File.WriteAllText(Path.Combine(target, "asr", "model.gguf"), "user");

        AppPaths.SeedBundledModels(bundled, target);

        Assert.Equal("user", File.ReadAllText(Path.Combine(target, "asr", "model.gguf")));
    }

    [Fact]
    public void BundledModelsAreNotRestoredAfterFirstSeed()
    {
        var bundled = Path.Combine(_root, "app", "models");
        var target = Path.Combine(_root, "data", "models");
        var file = Path.Combine(target, "asr", "model.gguf");
        Directory.CreateDirectory(Path.Combine(bundled, "asr"));
        File.WriteAllText(Path.Combine(bundled, "asr", "model.gguf"), "bundled");

        AppPaths.SeedBundledModels(bundled, target);
        File.Delete(file);
        AppPaths.SeedBundledModels(bundled, target);

        Assert.False(File.Exists(file));
    }
}
