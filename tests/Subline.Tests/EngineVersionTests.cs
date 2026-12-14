using Subline.Ai.Engine;
using Xunit;

namespace Subline.Tests;

/// <summary>
/// 引擎升级提示的版本判定：只有清单版本比已装版本新才提示；
/// 语义化版本（crispasr / audio.cpp）与构建号（llama.cpp）都按数值比较，
/// 缺失或 <c>unknown</c> 时不下结论，避免误报升级。
/// </summary>
public sealed class EngineVersionTests
{
    [Theory]
    [InlineData("0.8.44", "0.8.59", true)]
    [InlineData("0.8.59", "0.8.44", false)]
    [InlineData("0.8.59", "0.8.59", false)]
    [InlineData("v0.8.44", "0.8.59", true)]
    [InlineData("0.8.44", "0.8.5", false)]
    [InlineData("0.8.5", "0.8.44", true)]
    [InlineData("0.9.4", "0.9.8-mr3-acemusic", true)]
    [InlineData("0.9.8-mr3-acemusic", "0.9.4", false)]
    [InlineData("b12182", "b13171", true)]
    [InlineData("b13171", "b12182", false)]
    [InlineData("b13171", "b13171", false)]
    [InlineData(null, "0.8.59", false)]
    [InlineData("0.8.44", null, false)]
    [InlineData("unknown", "0.8.59", false)]
    [InlineData("0.8.44", "unknown", false)]
    [InlineData("custom build", "0.8.59", true)]
    public void IsNewer_compares_installed_with_manifest_version(string? installed, string? candidate, bool expected)
        => Assert.Equal(expected, EngineVersion.IsNewer(installed, candidate));
}
