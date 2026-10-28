using System.Security.Cryptography;
using System.Text;

namespace Subline.Media;

/// <summary>
/// 为播放器准备可解码的音频：音频文件直接返回原路径；视频或不常见容器先用 ffmpeg 提取音轨为 wav 缓存。
/// </summary>
public interface IAudioTrackExtractor
{
    /// <summary>该扩展名是否可交给 NAudio / Media Foundation 直接解码。</summary>
    bool IsDirectlyPlayable(string path);

    /// <summary>返回可播放的音频文件路径；无法提取（无 ffmpeg / 无音轨）时返回 <c>null</c>。</summary>
    Task<string?> EnsurePlayableAsync(string mediaPath, CancellationToken cancellationToken = default);
}

public sealed class FfmpegAudioTrackExtractor : IAudioTrackExtractor
{
    private const string CacheFolder = "audio";

    /// <summary>
    /// 播放后端能直接解码的容器。Windows 走 Media Foundation，m4a/aac/wma 都能直读；
    /// 其它平台的后端只认裸 PCM / MP3，其余一律先经 ffmpeg 转 48k PCM，
    /// 否则会拿一个解不开的文件去初始化输出设备。
    /// </summary>
    private static readonly HashSet<string> WindowsDirectlyPlayable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".mp3", ".m4a", ".aac", ".wma"
    };

    private static readonly HashSet<string> PortableDirectlyPlayable = new(StringComparer.OrdinalIgnoreCase)
    {
        ".wav", ".mp3"
    };

    private readonly IFFmpegLocator _locator;
    private readonly IFFmpegRunner _runner;

    public FfmpegAudioTrackExtractor(IFFmpegLocator locator, IFFmpegRunner runner)
    {
        _locator = locator;
        _runner = runner;
    }

    public bool IsDirectlyPlayable(string path)
    {
        var playable = OperatingSystem.IsWindows() ? WindowsDirectlyPlayable : PortableDirectlyPlayable;
        return playable.Contains(Path.GetExtension(path));
    }

    public async Task<string?> EnsurePlayableAsync(string mediaPath, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(mediaPath) || !File.Exists(mediaPath))
        {
            return null;
        }

        if (IsDirectlyPlayable(mediaPath))
        {
            return mediaPath;
        }

        var cached = BuildCachePath(mediaPath);
        if (File.Exists(cached) && new FileInfo(cached).Length > 44)
        {
            return cached;
        }

        var toolchain = await _locator.ResolveAsync(cancellationToken).ConfigureAwait(false);
        if (toolchain is null)
        {
            return null;
        }

        var directory = Path.GetDirectoryName(cached);
        if (string.IsNullOrEmpty(directory))
        {
            return null;
        }

        Directory.CreateDirectory(directory);
        var temporary = cached + ".part";

        var arguments = new List<string>
        {
            "-nostdin", "-y", "-hide_banner", "-loglevel", "error",
            "-i", mediaPath,
            "-vn", "-map", "0:a:0",
            "-acodec", "pcm_s16le", "-ar", "48000", "-ac", "2",
            "-f", "wav", temporary
        };

        FFmpegRunResult result;
        try
        {
            result = await _runner
                .RunAsync(new FFmpegRequest(toolchain.FfmpegPath, arguments), null, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            TryDelete(temporary);
            return null;
        }

        if (!result.Succeeded)
        {
            TryDelete(temporary);
            return null;
        }

        try
        {
            File.Move(temporary, cached, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporary);
            return null;
        }

        return cached;
    }

    /// <summary>缓存键 = 路径 + 大小 + 最后修改时间，源文件变化后自动重新提取。</summary>
    private static string BuildCachePath(string mediaPath)
    {
        var info = new FileInfo(mediaPath);
        var key = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..16];

        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Subline", "cache", CacheFolder);

        return Path.Combine(directory, hash + ".wav");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // 缓存文件被占用时忽略：下次仍会重新提取。
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
