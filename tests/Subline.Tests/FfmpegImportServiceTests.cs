using Subline.Media;
using Subline.Services;
using Xunit;

namespace Subline.Tests;

/// <summary>ffmpeg 导入只做本机复制：目标目录注入临时目录，不碰用户数据目录。</summary>
public sealed class FfmpegImportServiceTests : IDisposable
{
    private readonly string _root =
        Path.Combine(Path.GetTempPath(), "subline-ffmpeg-import-" + Guid.NewGuid().ToString("N"));

    public FfmpegImportServiceTests() => Directory.CreateDirectory(_root);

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
    public async Task ImportCopiesFfmpegAndAdjacentFfprobe()
    {
        var source = CreateSource(withProbe: true);
        var service = CreateService();

        var result = await service.ImportAsync(Path.Combine(source, FFmpegLocator.FfmpegFileName));

        Assert.True(result.Success, result.Detail);
        Assert.True(result.ImportedProbe);
        Assert.Equal("ffmpeg payload", await File.ReadAllTextAsync(result.FfmpegPath!));
        Assert.Equal("ffprobe payload", await File.ReadAllTextAsync(result.FfprobePath!));
        Assert.Equal(Path.Combine(service.TargetDirectory, FFmpegLocator.FfmpegFileName), result.FfmpegPath);
        Assert.Equal("ffmpeg payload", await File.ReadAllTextAsync(Path.Combine(source, FFmpegLocator.FfmpegFileName)));
    }

    [Fact]
    public async Task ImportWithoutFfprobeLeavesProbePathEmpty()
    {
        var source = CreateSource(withProbe: false);
        var service = CreateService();

        var result = await service.ImportAsync(Path.Combine(source, FFmpegLocator.FfmpegFileName));

        Assert.True(result.Success, result.Detail);
        Assert.False(result.ImportedProbe);
        Assert.Null(result.FfprobePath);
        Assert.False(File.Exists(Path.Combine(service.TargetDirectory, FFmpegLocator.FfprobeFileName)));
    }

    [Fact]
    public async Task ImportOverwritesPreviouslyImportedBinary()
    {
        var source = CreateSource(withProbe: false);
        var service = CreateService();
        Directory.CreateDirectory(service.TargetDirectory);
        var target = Path.Combine(service.TargetDirectory, FFmpegLocator.FfmpegFileName);
        await File.WriteAllTextAsync(target, "old");

        var result = await service.ImportAsync(Path.Combine(source, FFmpegLocator.FfmpegFileName));

        Assert.True(result.Success, result.Detail);
        Assert.Equal("ffmpeg payload", await File.ReadAllTextAsync(target));
        Assert.False(File.Exists(target + ".part"));
    }

    [Fact]
    public async Task ImportMissingFileFails()
    {
        var result = await CreateService().ImportAsync(Path.Combine(_root, "missing.exe"));

        Assert.False(result.Success);
        Assert.Equal(FfmpegImportErrorCode.NotFound, result.Error);
    }

    [Fact]
    public async Task ImportEmptyFileFails()
    {
        var source = Path.Combine(_root, "empty");
        Directory.CreateDirectory(source);
        var path = Path.Combine(source, FFmpegLocator.FfmpegFileName);
        await File.WriteAllTextAsync(path, string.Empty);

        var result = await CreateService().ImportAsync(path);

        Assert.False(result.Success);
        Assert.Equal(FfmpegImportErrorCode.InvalidFile, result.Error);
    }

    private FfmpegImportService CreateService()
        => new(Path.Combine(_root, "managed"));

    private string CreateSource(bool withProbe)
    {
        var source = Path.Combine(_root, "source-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source, FFmpegLocator.FfmpegFileName), "ffmpeg payload");
        if (withProbe)
        {
            File.WriteAllText(Path.Combine(source, FFmpegLocator.FfprobeFileName), "ffprobe payload");
        }

        return source;
    }
}
