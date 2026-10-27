using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Tts;

/// <summary>
/// qwen3-tts 的 codec 在 24 kHz 下训练：参考音频不是 24 kHz 时引擎会在合成阶段直接失败
/// （<c>voice prompt must be 24kHz, got 16000 Hz</c> → HTTP 500「backend returned empty audio」）。
/// 这里在启动服务前把参考音频统一转成 24 kHz / 单声道 / 16-bit WAV，并缓存转换结果。
/// </summary>
public static class TtsVoiceNormalizer
{
    public const int RequiredSampleRate = 24000;
    private const int RequiredChannels = 1;
    private const int RequiredBitsPerSample = 16;

    /// <summary>
    /// 返回满足引擎要求、且路径可用于 <c>--voice</c> 的参考音频。
    /// 后端不需要 24 kHz、或参考音频不是 WAV 时原样返回。
    /// </summary>
    public static async Task<string> EnsureCompatibleAsync(string voicePath, string backend, string? ffmpegPath,
        IDebugTrace? trace, CancellationToken cancellationToken)
    {
        if (!TtsModelLocator.Requires24kVoice(backend)
            || !voicePath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
        {
            return voicePath;
        }

        var readable = TryReadWavFormat(voicePath, out var sampleRate, out var channels, out var bitsPerSample);
        if (readable
            && sampleRate == RequiredSampleRate
            && channels == RequiredChannels
            && bitsPerSample == RequiredBitsPerSample)
        {
            return voicePath;
        }

        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath))
        {
            if (readable)
            {
                throw new InvalidOperationException(
                    $"参考音色为 {sampleRate} Hz / {channels} 声道，{backend} 需要 24 kHz 单声道参考音频；"
                    + "请先在首选项配置 ffmpeg，以便自动转换参考音色。");
            }

            trace?.Write($"未能读取参考音色格式且未配置 ffmpeg，跳过 24 kHz 转换：{voicePath}");
            return voicePath;
        }

        var converted = await ConvertAsync(voicePath, ffmpegPath, trace, cancellationToken).ConfigureAwait(false);
        if (readable)
        {
            trace?.Write($"参考音色 {sampleRate} Hz → {RequiredSampleRate} Hz（缓存：{converted}）");
        }
        else
        {
            trace?.Write($"参考音色格式未知，已按 {RequiredSampleRate} Hz 重新编码：{converted}");
        }

        return converted;
    }

    private static async Task<string> ConvertAsync(string voicePath, string ffmpegPath, IDebugTrace? trace,
        CancellationToken cancellationToken)
    {
        var info = new FileInfo(voicePath);
        var fingerprint = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}"
                          + $"|{RequiredSampleRate}|{RequiredChannels}|{RequiredBitsPerSample}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprint)))[..16]
            .ToLowerInvariant();

        var directory = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Subline", "cache", "tts-voice");
        Directory.CreateDirectory(directory);

        var target = Path.Combine(directory, hash + ".wav");
        if (File.Exists(target) && new FileInfo(target).Length > 44)
        {
            return target;
        }

        var temporary = target + "." + Guid.NewGuid().ToString("N") + ".part";
        var arguments = new[]
        {
            "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
            "-i", voicePath,
            "-vn",
            "-ac", RequiredChannels.ToString(),
            "-ar", RequiredSampleRate.ToString(),
            "-c:a", "pcm_s16le",
            "-f", "wav", temporary
        };

        var startInfo = new ProcessStartInfo(ffmpegPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        trace?.Write($"参考音色转换：{ffmpegPath} {string.Join(' ', arguments.Select(Quote))}");

        try
        {
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("无法启动 ffmpeg 转换参考音色。");

            var error = await process.StandardError.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            if (process.ExitCode != 0 || !File.Exists(temporary))
            {
                throw new InvalidOperationException(
                    $"参考音色转换失败（退出码 {process.ExitCode}）：{error.Trim()}");
            }

            File.Move(temporary, target, overwrite: true);
            return target;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception)
        {
            throw new InvalidOperationException($"无法启动 ffmpeg 转换参考音色：{ex.Message}", ex);
        }
        finally
        {
            TryDelete(temporary);
        }
    }

    /// <summary>只读取 <c>fmt </c> 块，不加载 PCM，避免为了看一眼采样率把整段音频读进内存。</summary>
    private static bool TryReadWavFormat(string path, out int sampleRate, out int channels, out int bitsPerSample)
    {
        sampleRate = 0;
        channels = 0;
        bitsPerSample = 0;

        try
        {
            using var stream = File.OpenRead(path);
            using var reader = new BinaryReader(stream, Encoding.ASCII, leaveOpen: false);

            if (stream.Length < 44
                || new string(reader.ReadChars(4)) != "RIFF")
            {
                return false;
            }

            reader.ReadInt32();
            if (new string(reader.ReadChars(4)) != "WAVE")
            {
                return false;
            }

            while (stream.Position + 8 <= stream.Length)
            {
                var chunkId = new string(reader.ReadChars(4));
                var chunkSize = reader.ReadInt32();
                var next = stream.Position + chunkSize + (chunkSize % 2);

                if (chunkId == "fmt ")
                {
                    var format = reader.ReadInt16();
                    channels = reader.ReadInt16();
                    sampleRate = reader.ReadInt32();
                    reader.ReadInt32();
                    reader.ReadInt16();
                    bitsPerSample = reader.ReadInt16();
                    return format == 1 && sampleRate > 0 && channels > 0 && bitsPerSample > 0;
                }

                if (next > stream.Length)
                {
                    return false;
                }

                stream.Position = next;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException)
        {
        }

        return false;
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

    private static string Quote(string value)
        => value.Length == 0 || value.IndexOfAny(new[] { ' ', '\t', '"' }) >= 0
            ? "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : value;
}
