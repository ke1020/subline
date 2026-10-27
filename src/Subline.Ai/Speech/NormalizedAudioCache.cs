using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Subline.Ai.Speech;

/// <summary>
/// 规整音频缓存的键：源文件指纹 + 规整变体（原始解码 / 语音增强）+ 目标采样率。
/// 源文件被替换或增强模型更新后键随之变化，旧缓存自然失效。
/// </summary>
public sealed record NormalizedAudioKey(
    string Variant, string SourcePath, long Length, long LastWriteTicks, int SampleRate)
{
    /// <summary>仅 ffmpeg 解码、未做语音增强的变体。</summary>
    public const string RawVariant = "raw";

    public static NormalizedAudioKey Create(string sourcePath, int sampleRate, string variant)
    {
        var info = new FileInfo(sourcePath);
        return new NormalizedAudioKey(
            variant,
            info.FullName,
            info.Exists ? info.Length : 0,
            info.Exists ? info.LastWriteTimeUtc.Ticks : 0,
            sampleRate);
    }

    public override string ToString()
        => $"{Variant}|{SourcePath}|{Length}|{LastWriteTicks}|{SampleRate}";
}

public interface INormalizedAudioCache
{
    /// <summary>命中返回规整后的音频；未命中、文件损坏或 IO 失败一律返回 <c>null</c>。</summary>
    Task<DecodedAudio?> TryReadAsync(NormalizedAudioKey key, CancellationToken cancellationToken);

    /// <summary>写入缓存。失败只影响下次是否重算，不向调用方抛错。</summary>
    Task WriteAsync(NormalizedAudioKey key, DecodedAudio audio, CancellationToken cancellationToken);
}

/// <summary>
/// 把规整后的 float32 PCM 落到本地缓存目录，避免同一文件重复解码/增强。
/// 文件格式：magic(4) + version(4) + sampleRate(4) + sampleCount(8) + PCM(f32le)。
/// </summary>
public sealed class FileNormalizedAudioCache : INormalizedAudioCache
{
    private const int HeaderSize = 20;
    private const int FormatVersion = 1;
    private const int ChunkBytes = 64 * 1024;
    private const string FileExtension = ".f32";
    private const string FolderName = "asr";

    /// <summary>缓存上限；超出后按写入时间从旧到新删除。</summary>
    private const long BudgetBytes = 4L * 1024 * 1024 * 1024;

    private static readonly byte[] Magic = "SLNA"u8.ToArray();

    private readonly string _directory;
    private int _pruned;

    public FileNormalizedAudioCache()
        : this(DefaultDirectory())
    {
    }

    public FileNormalizedAudioCache(string directory)
    {
        _directory = directory;
    }

    public string CacheDirectory => _directory;

    private static string DefaultDirectory() => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Subline", "cache", FolderName);

    public async Task<DecodedAudio?> TryReadAsync(NormalizedAudioKey key, CancellationToken cancellationToken)
    {
        var path = BuildPath(key);

        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
                64 * 1024, useAsync: true);

            var header = new byte[HeaderSize];
            if (await stream.ReadAtLeastAsync(header, HeaderSize, throwOnEndOfStream: false, cancellationToken)
                    .ConfigureAwait(false) < HeaderSize)
            {
                return null;
            }

            if (!header.AsSpan(0, Magic.Length).SequenceEqual(Magic)
                || BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4)) != FormatVersion)
            {
                return null;
            }

            var sampleRate = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(8));
            var sampleCount = BinaryPrimitives.ReadInt64LittleEndian(header.AsSpan(12));
            if (sampleRate <= 0 || sampleCount <= 0 || sampleCount > int.MaxValue
                || stream.Length - HeaderSize != sampleCount * sizeof(float))
            {
                return null;
            }

            var samples = new float[sampleCount];
            var buffer = new byte[ChunkBytes];
            var totalBytes = samples.Length * sizeof(float);

            // Span 不能跨 await，按块读进字节缓冲再拷回 float 数组。
            for (var offset = 0; offset < totalBytes;)
            {
                var count = Math.Min(buffer.Length, totalBytes - offset);
                await stream.ReadExactlyAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                Buffer.BlockCopy(buffer, 0, samples, offset, count);
                offset += count;
            }

            return new DecodedAudio(samples, sampleRate);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            // 缓存不可用（被占用/权限不足/磁盘错误）时退化为重新解码。
            return null;
        }
    }

    public async Task WriteAsync(NormalizedAudioKey key, DecodedAudio audio, CancellationToken cancellationToken)
    {
        if (audio.Samples.Length == 0)
        {
            return;
        }

        var path = BuildPath(key);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".part";

        try
        {
            Directory.CreateDirectory(_directory);

            await using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write,
                             FileShare.None, 64 * 1024, useAsync: true))
            {
                var header = new byte[HeaderSize];
                Magic.CopyTo(header, 0);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), FormatVersion);
                BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), audio.SampleRate);
                BinaryPrimitives.WriteInt64LittleEndian(header.AsSpan(12), audio.Samples.LongLength);

                await stream.WriteAsync(header, cancellationToken).ConfigureAwait(false);

                var buffer = new byte[ChunkBytes];
                var totalBytes = audio.Samples.Length * sizeof(float);
                for (var offset = 0; offset < totalBytes;)
                {
                    var count = Math.Min(buffer.Length, totalBytes - offset);
                    Buffer.BlockCopy(audio.Samples, offset, buffer, 0, count);
                    await stream.WriteAsync(buffer.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                    offset += count;
                }
            }

            // 先写临时文件再移动，避免中断留下半截缓存。
            File.Move(temporary, path, overwrite: true);
        }
        catch (OperationCanceledException)
        {
            // 用户取消时放弃写缓存，不影响识别流程本身。
            return;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return;
        }
        finally
        {
            TryDelete(temporary);
        }

        Prune();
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
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    /// <summary>缓存目录超出预算时按写入时间从旧到新删除；进程内只执行一次。</summary>
    private void Prune()
    {
        if (Interlocked.Exchange(ref _pruned, 1) == 1)
        {
            return;
        }

        try
        {
            var directory = new DirectoryInfo(_directory);
            if (!directory.Exists)
            {
                return;
            }

            var files = directory.GetFiles("*" + FileExtension).OrderBy(file => file.LastWriteTimeUtc).ToList();
            var total = files.Sum(file => file.Length);
            if (total <= BudgetBytes)
            {
                return;
            }

            foreach (var file in files)
            {
                if (total <= BudgetBytes)
                {
                    break;
                }

                try
                {
                    var length = file.Length;
                    file.Delete();
                    total -= length;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // 被占用的缓存跳过，下次启动再清理。
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }

    private string BuildPath(NormalizedAudioKey key)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.ToString())))[..16];
        return Path.Combine(_directory, hash + FileExtension);
    }
}
