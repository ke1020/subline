using Downloader;
using Subline.Core;

namespace Subline.Ai.Downloads;

/// <summary>
/// 下载参数按文件体积分档：小文件多线程只会多付握手成本，大文件单连接又跑不满带宽。
/// 模型（几百 MB ~ 数 GB）与引擎（几十 ~ 几百 MB）共用这套规划。
/// </summary>
public static class DownloadTuning
{
    /// <summary>
    /// 单块读写缓冲。<c>DownloadConfiguration.BufferBlockSize</c> 默认只有 1 KB，
    /// 1.6 GB 的模型光拷贝就要上百万次；1 MB 后次数降到千级。
    /// </summary>
    private const int BufferBlockSize = 1024 * 1024;

    public static DownloadConfiguration Create(long expectedSize, NetworkOptions network,
        string userAgent = "Subline/1.0")
    {
        var (chunks, parallel) = Plan(expectedSize);

        return new DownloadConfiguration
        {
            ChunkCount = chunks,
            ParallelDownload = parallel > 1,
            ParallelCount = parallel,
            MaxTryAgainOnFailure = 3,
            EnableAutoResumeDownload = true,
            DownloadFileExtension = ".part",
            FileExistPolicy = FileExistPolicy.IgnoreDownload,
            CheckDiskSizeBeforeDownload = true,
            BufferBlockSize = BufferBlockSize,
            MinimumSizeOfChunking = 8L * 1024 * 1024,
            MinimumChunkSize = 4L * 1024 * 1024,
            MaximumMemoryBufferBytes = 32L * 1024 * 1024,
            // 默认 100 秒的客户端超时会掐断慢速大文件；分块 5 秒超时也偏激进，一起放宽。
            HttpClientTimeout = (int)TimeSpan.FromHours(12).TotalMilliseconds,
            BlockTimeout = (int)TimeSpan.FromSeconds(60).TotalMilliseconds,
            // 自建处理器：连接数 8（够 6 个分片并发）、15 秒连接超时、走用户配置的代理。
            CustomHttpMessageHandlerFactory = () => ProxyFactory.CreateSocketsHandler(network),
            RequestConfiguration = new RequestConfiguration
            {
                UserAgent = userAgent,
                Proxy = ProxyFactory.Create(network)
            }
        };
    }

    /// <summary>
    /// 分片数 / 并发数。分片数刻意大于并发数，避免某个分片先跑完后其余连接空转；
    /// 并发上限压在 6，HuggingFace 与 GitHub 的 CDN 对单 IP 连接数有软限制，开太多反而掉速。
    /// </summary>
    public static (int Chunks, int Parallel) Plan(long expectedSize) => expectedSize switch
    {
        >= 1L * 1024 * 1024 * 1024 => (16, 6),
        >= 400L * 1024 * 1024 => (12, 5),
        >= 100L * 1024 * 1024 => (8, 4),
        >= 20L * 1024 * 1024 => (4, 2),
        >= 4L * 1024 * 1024 => (2, 2),
        _ => (1, 1),
    };
}
