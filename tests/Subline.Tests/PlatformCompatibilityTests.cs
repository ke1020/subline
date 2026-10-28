using Subline.Core;
using Subline.Media;
using Xunit;

namespace Subline.Tests;

/// <summary>
/// 平台相关的纯函数：路径比较规则（TASK-022）、发行版附件匹配（TASK-019）、
/// macOS 显卡型号解析（TASK-018）。三者都只在非开发平台上暴露问题，用单测钉住分支。
/// </summary>
public sealed class PlatformCompatibilityTests
{
    // ===== 路径比较：越界校验 =====

    [Fact]
    public void 子目录与根目录本身都算在根下()
    {
        var root = Path.Combine("data", "models");

        Assert.True(PathComparison.IsUnder(root, root, StringComparison.OrdinalIgnoreCase));
        Assert.True(PathComparison.IsUnder(root, Path.Combine(root, "whisper", "large"), StringComparison.Ordinal));
    }

    [Fact]
    public void 前缀相同但不是同一层目录时判为越界()
    {
        var root = Path.Combine("data", "models");
        var sibling = Path.Combine("data", "models-extra", "x");

        Assert.False(PathComparison.IsUnder(root, sibling, StringComparison.Ordinal));
        Assert.False(PathComparison.IsUnder(root, sibling, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void 大小写敏感规则下Models与models是两个目录()
    {
        var root = Path.Combine("data", "models");
        var other = Path.Combine("data", "Models", "x");

        Assert.False(PathComparison.IsUnder(root, other, StringComparison.Ordinal));
        Assert.True(PathComparison.IsUnder(root, other, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void 当前平台的比较规则与操作系统一致()
    {
        // Linux 默认大小写敏感，Windows / macOS 默认不敏感。
        var expected = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;

        Assert.Equal(expected, PathComparison.Comparison);
        Assert.Equal(expected == StringComparison.OrdinalIgnoreCase, PathComparison.Comparer.Equals("models", "MODELS"));
    }

    // ===== 发行版附件匹配 =====

    private static readonly ReleaseAsset[] MixedAssets =
    [
        new("Subline-win-x64.zip", "https://example.test/win-x64.zip"),
        new("Subline-win-arm64.zip", "https://example.test/win-arm64.zip"),
        new("Subline-macos-arm64.dmg", "https://example.test/macos-arm64.dmg"),
        new("Subline-linux-x86_64.AppImage", "https://example.test/linux-x64.AppImage")
    ];

    [Theory]
    [InlineData("windows", "x64", "Subline-win-x64.zip")]
    [InlineData("windows", "arm64", "Subline-win-arm64.zip")]
    [InlineData("macos", "arm64", "Subline-macos-arm64.dmg")]
    [InlineData("linux", "x64", "Subline-linux-x86_64.AppImage")]
    public void 按系统与架构挑出唯一匹配的附件(string os, string architecture, string expected)
    {
        var picked = ReleaseAssetPicker.Pick(MixedAssets, os, architecture);

        Assert.NotNull(picked);
        Assert.Equal(expected, picked.Name);
    }

    [Fact]
    public void darwin里的win不会被当成Windows包()
    {
        ReleaseAsset[] assets = [new("Subline-darwin-arm64.tar.gz", "https://example.test/darwin.tar.gz")];

        Assert.Null(ReleaseAssetPicker.Pick(assets, "windows", "arm64"));
        Assert.NotNull(ReleaseAssetPicker.Pick(assets, "macos", "arm64"));
    }

    [Fact]
    public void 没有系统匹配的附件时返回空()
    {
        ReleaseAsset[] assets = [new("Subline-win-x64.zip", null), new("Subline-win-x86.zip", null)];

        Assert.Null(ReleaseAssetPicker.Pick(assets, "linux", "x64"));
    }

    [Fact]
    public void 只有系统匹配时退而取该包()
    {
        // 架构对不上也不装错系统：macOS arm64 机器只有 x64 包时仍应选到 macOS 包。
        ReleaseAsset[] assets = [new("Subline-macos-x64.dmg", null), new("Subline-win-x64.zip", null)];

        var picked = ReleaseAssetPicker.Pick(assets, "macos", "arm64");

        Assert.NotNull(picked);
        Assert.Equal("Subline-macos-x64.dmg", picked.Name);
    }

    [Fact]
    public void 同分时取先出现的附件()
    {
        ReleaseAsset[] assets =
        [
            new("Subline-win-x64.zip", "https://example.test/first.zip"),
            new("Subline-win-x64-portable.zip", "https://example.test/second.zip")
        ];

        Assert.Equal("https://example.test/first.zip", ReleaseAssetPicker.Pick(assets, "windows", "x64")?.Url);
    }

    [Fact]
    public void 空文件名被跳过()
    {
        ReleaseAsset[] assets = [new("", "https://example.test/empty"), new("   ", null)];

        Assert.Null(ReleaseAssetPicker.Pick(assets, "windows", "x64"));
    }

    // ===== macOS 显卡型号解析 =====

    [Fact]
    public void 解析AppleSilicon的ChipsetModel()
    {
        const string output = """
                              Graphics/Displays:

                                  Apple M2 Pro:

                                    Chipset Model: Apple M2 Pro
                                    Type: GPU
                                    Bus: Built-In
                                    Total Number of Cores: 16
                              """;

        Assert.Equal("Apple M2 Pro", GpuProbe.ParseSystemProfiler(output));
    }

    [Fact]
    public void 解析IntelMac的独立显卡型号()
    {
        const string output = """
                              Graphics/Displays:

                                  AMD Radeon Pro 5500M:

                                    Chipset Model: AMD Radeon Pro 5500M
                                    Type: GPU
                                    VRAM (Total): 4 GB
                              """;

        Assert.Equal("AMD Radeon Pro 5500M", GpuProbe.ParseSystemProfiler(output));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Graphics/Displays:\n\n    Apple M2 Pro:\n\n      Type: GPU\n      Bus: Built-In")]
    public void 没有型号字段时返回空(string? output)
    {
        Assert.Null(GpuProbe.ParseSystemProfiler(output));
    }

    [Fact]
    public void 型号字段为空值时返回空()
    {
        Assert.Null(GpuProbe.ParseSystemProfiler("      Chipset Model:  \n      Type: GPU"));
    }
}
