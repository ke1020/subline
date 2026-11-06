using System.Security.Cryptography;
using Downloader;
using Subline.Ai.Downloads;
using Subline.Ai.Engine;
using Subline.Core;
using Xunit;

namespace Subline.Tests;

/// <summary>
/// 下载速度相关的配置与选源逻辑：分档规划、镜像排序、以及「按调优参数走真实 HTTP 分片下载」。
/// </summary>
public sealed class DownloadPerformanceTests
{
    [Fact]
    public void Plan_scales_connections_with_file_size()
    {
        // 小文件不值得分片：握手与合并的开销比省下的时间还多。
        Assert.Equal((1, 1), DownloadTuning.Plan(1024));
        Assert.Equal((2, 2), DownloadTuning.Plan(8L * 1024 * 1024));
        Assert.Equal((4, 2), DownloadTuning.Plan(50L * 1024 * 1024));
        Assert.Equal((8, 4), DownloadTuning.Plan(200L * 1024 * 1024));
        Assert.Equal((12, 5), DownloadTuning.Plan(600L * 1024 * 1024));
        Assert.Equal((16, 6), DownloadTuning.Plan(1742280896));

        // 并发永不超过分片数，否则 bezzad 会报「并行数大于分片数」。
        foreach (var size in new long[] { 0, 1024, 8 << 20, 50 << 20, 200 << 20, 600 << 20, 2L << 30 })
        {
            var (chunks, parallel) = DownloadTuning.Plan(size);
            Assert.InRange(parallel, 1, chunks);
        }
    }

    [Fact]
    public void Config_raises_buffer_and_relaxes_timeouts()
    {
        var config = DownloadTuning.Create(200L * 1024 * 1024, new NetworkOptions());

        Assert.True(config.ParallelDownload);
        Assert.Equal(8, config.ChunkCount);
        Assert.Equal(4, config.ParallelCount);
        Assert.Equal(1024 * 1024, config.BufferBlockSize);           // 默认只有 1 KB
        Assert.True(config.HttpClientTimeout > 100_000);              // 默认 100 秒掐断大文件
        Assert.True(config.BlockTimeout > 5_000);                     // 默认 5 秒块超时
        Assert.True(config.EnableAutoResumeDownload);
        Assert.Equal(".part", config.DownloadFileExtension);
    }

    [Fact]
    public async Task Mirror_order_prefers_fastest_and_keeps_failures_last()
    {
        var urls = new[] { "https://huggingface.co/a", "https://hf-mirror.com/b", "https://broken/c" };

        var ordered = await MirrorSelector.OrderAsync(urls, new NetworkOptions(), CancellationToken.None,
            (url, _) => Task.FromResult<TimeSpan?>(url.Contains("broken")
                ? null
                : url.Contains("hf-mirror")
                    ? TimeSpan.FromMilliseconds(30)
                    : TimeSpan.FromMilliseconds(900)));

        Assert.Equal(new[] { "https://hf-mirror.com/b", "https://huggingface.co/a", "https://broken/c" },
            ordered);

        // 全部探测失败时保持清单顺序，绝不丢地址。
        var fallback = await MirrorSelector.OrderAsync(urls, new NetworkOptions(), CancellationToken.None,
            (_, _) => Task.FromResult<TimeSpan?>(null));
        Assert.Equal(urls, fallback);

        // 单个地址不探测，直接返回。
        var single = await MirrorSelector.OrderAsync(urls[..1], new NetworkOptions(), CancellationToken.None);
        Assert.Equal(urls[..1], single);
    }

    [Fact]
    public async Task Engine_download_goes_through_tuned_pipeline_and_verifies_sha256()
    {
        var payload = new byte[5 * 1024 * 1024];
        new Random(7).NextBytes(payload);
        var sha = Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

        using var server = new RangeHttpServer(payload);
        var baseDirectory = Path.Combine(Path.GetTempPath(), "subline-engine-dl-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(baseDirectory, "tools", "audiocpp"));

        try
        {
            var spec = EngineSpecs.AudioCpp;
            var manifestPath = Path.Combine(baseDirectory, "engines.audiocpp.json");
            await File.WriteAllTextAsync(manifestPath, $$"""
                {
                  "version": "test",
                  "baseUrl": "http://127.0.0.1:{{server.Port}}/{file}",
                  "assets": {
                    "{{spec.Rid}}": [
                      { "variant": "cpu", "file": "file.bin", "archive": "zip", "sha256": "{{sha}}", "size": {{payload.Length}} }
                    ]
                  }
                }
                """);

            var manifest = EngineManifest.LoadFromFile(spec, manifestPath);
            var asset = manifest.ForCurrentPlatform().Single();
            var installer = new EngineInstaller(spec, manifest, new NetworkOptions(), baseDirectory);
            var archive = Path.Combine(baseDirectory, "file.bin");

            await installer.DownloadAsync(asset, archive, null, CancellationToken.None);

            Assert.True(File.Exists(archive));
            var actual = Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(archive)));
            Assert.Equal(sha, actual.ToLowerInvariant());
        }
        finally
        {
            try
            {
                Directory.Delete(baseDirectory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public async Task Tuned_config_can_download_a_ranged_file_end_to_end()
    {
        var payload = new byte[6 * 1024 * 1024];
        new Random(42).NextBytes(payload);

        using var server = new RangeHttpServer(payload);
        var directory = Path.Combine(Path.GetTempPath(), "subline-download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var target = Path.Combine(directory, "payload.bin");

        try
        {
            var config = DownloadTuning.Create(payload.Length, new NetworkOptions());
            using var service = new DownloadService(config);

            await service.DownloadFileTaskAsync(server.Url, target, CancellationToken.None);

            Assert.True(File.Exists(target));
            var actual = await File.ReadAllBytesAsync(target);
            Assert.Equal(payload.Length, actual.Length);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(payload)), Convert.ToHexString(SHA256.HashData(actual)));
        }
        finally
        {
            try
            {
                Directory.Delete(directory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
