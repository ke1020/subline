using Subline.Ai.Engine;
using Subline.Core;
using Subline.Media;
using Xunit;

namespace Subline.Tests;

/// <summary>应用组件的安装位置只允许落在本应用目录的 tools 下，不随目录是否已存在而漂移。</summary>
public sealed class EngineInstallLocationTests
{
    [Fact]
    public void EngineToolsRootIsAlwaysUnderApplicationDirectory()
    {
        // 故意不创建目录：旧实现在 tools/<id> 不存在时会回落到用户数据目录。
        var baseDirectory = Path.Combine(Path.GetTempPath(),
            "subline-app-root-" + Guid.NewGuid().ToString("N"));

        foreach (var spec in EngineSpecs.All)
        {
            var root = spec.ResolveToolsRoot(baseDirectory);

            Assert.Equal(Path.Combine(baseDirectory, "tools", spec.ToolsDirectory), root);
            Assert.True(PathComparison.IsUnder(baseDirectory, root));
        }
    }

    [Fact]
    public void LlamaCppInstallerAndLocatorShareApplicationToolsRoot()
    {
        var baseDirectory = Path.Combine(Path.GetTempPath(),
            "subline-llamacpp-root-" + Guid.NewGuid().ToString("N"));
        var catalog = new EngineCatalog(new NetworkOptions(), baseDirectory);
        var spec = EngineSpecs.LlamaCpp;
        var expected = spec.ResolveToolsRoot(baseDirectory);

        Assert.Equal(expected, catalog.Installer(spec).ToolsRoot);
        Assert.Equal(expected, catalog.Locator(spec).ToolsRoot);
        Assert.True(PathComparison.IsUnder(baseDirectory,
            catalog.Locator(spec).GetInstallDirectory("cpu")));
    }

    [Fact]
    public void FfmpegManagedDirectoryIsUnderApplicationDirectory()
    {
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg"),
            FFmpegLocator.ManagedDirectory);
        Assert.True(PathComparison.IsUnder(AppContext.BaseDirectory, FFmpegLocator.ManagedDirectory));
    }

    [Fact]
    public void ApplicationToolsRootIsUnderApplicationDirectory()
    {
        Assert.Equal(Path.Combine(AppContext.BaseDirectory, "tools"), AppPaths.ApplicationToolsRoot);
        Assert.True(PathComparison.IsUnder(AppPaths.ApplicationRoot, AppPaths.ApplicationToolsRoot));
    }
}
