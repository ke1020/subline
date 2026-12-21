using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Tts;

/// <summary>
/// 配音引擎只接受 WAV 作为参考音色（qwen3-tts 还要求 24 kHz / 单声道 / 16-bit）；
/// 用户选择 mp3、m4a、flac 等其它格式时引擎会在启动或合成阶段直接失败。
/// 这里在启动服务前把参考音频统一转成目标格式的 WAV，并缓存转换结果；.gguf 音色包原样返回。
/// </summary>
public static class TtsVoiceNormalizer
{
    public const int RequiredSampleRate = 24000;
    private const int RequiredChannels = 1;
    private const int RequiredBitsPerSample = 16;

    /// <summary>
    /// 返回满足引擎要求、且路径可用于 <c>--voice</c> 的参考音频。
    /// 非 WAV（如 mp3）或格式不匹配的 WAV 会用 ffmpeg 转成目标格式并缓存；
    /// 后端不需要 24 kHz 时保留原采样率。
    /// </summary>
    public static async Task<string> EnsureCompatibleAsync(string voicePath, string backend, string? ffmpegPath,
        IDebugTrace? trace, CancellationToken cancellationToken)
    {
        // .gguf 音色包不是可转码的音频，原样交给引擎。
        if (voicePath.EndsWith(".gguf", StringComparison.OrdinalIgnoreCase))
        {
            return voicePath;
        }

        var requires24k = TtsModelLocator.Requires24kVoice(backend);
        var readable = TryReadWavFormat(voicePath, out var sampleRate, out var channels, out var bitsPerSample);

        if (readable
            && channels == RequiredChannels
            && bitsPerSample == RequiredBitsPerSample
            && (!requires24k || sampleRate == RequiredSampleRate))
        {
            return voicePath;
        }

        // 0 表示交给 ffmpeg 保留输入采样率（只改容器/声道/位深）。
        var targetSampleRate = requires24k ? RequiredSampleRate : readable ? sampleRate : 0;
        var target = DescribeTarget(backend, requires24k);
        var extension = Path.GetExtension(voicePath);
        var sourceLabel = string.IsNullOrEmpty(extension) ? "未知格式" : extension.ToLowerInvariant();

        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath))
        {
            if (readable)
            {
                throw new InvalidOperationException(
                    $"参考音色为 {sampleRate} Hz / {channels} 声道 / {bitsPerSample} bit，{target}；"
                    + "请先在首选项配置 ffmpeg，以便自动转换参考音色。");
            }

            if (voicePath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase))
            {
                trace?.Write($"未能读取参考音色格式且未配置 ffmpeg，跳过转换：{voicePath}");
                return voicePath;
            }

            throw new InvalidOperationException(
                $"参考音色为 {sourceLabel} 格式，配音引擎只支持 WAV；"
                + "请先在首选项配置 ffmpeg，以便自动转换为 WAV。");
        }

        var converted = await ConvertAsync(voicePath, ffmpegPath, targetSampleRate, trace, cancellationToken)
            .ConfigureAwait(false);
        if (readable)
        {
            trace?.Write($"参考音色 {sampleRate} Hz / {channels} 声道 / {bitsPerSample} bit → {target}（缓存：{converted}）");
        }
        else
        {
            trace?.Write($"参考音色 {sourceLabel} → {target}（缓存：{converted}）");
        }

        return converted;
    }

    private static string DescribeTarget(string backend, bool requires24k)
        => requires24k
            ? $"{backend} 需要 {RequiredSampleRate} Hz 单声道 16-bit WAV"
            : "需要单声道 16-bit WAV";

    private static async Task<string> ConvertAsync(string voicePath, string ffmpegPath, int targetSampleRate,
        IDebugTrace? trace, CancellationToken cancellationToken)
    {
        var info = new FileInfo(voicePath);
        var fingerprint = $"{info.FullName}|{info.Length}|{info.LastWriteTimeUtc.Ticks}"
                          + $"|{targetSampleRate}|{RequiredChannels}|{RequiredBitsPerSample}";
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
        var arguments = new List<string>
        {
            "-hide_banner", "-nostdin", "-y", "-loglevel", "error",
            "-i", voicePath,
            "-vn",
            "-ac", RequiredChannels.ToString(CultureInfo.InvariantCulture)
        };

        if (targetSampleRate > 0)
        {
            arguments.Add("-ar");
            arguments.Add(targetSampleRate.ToString(CultureInfo.InvariantCulture));
        }

        arguments.AddRange(new[]
        {
            "-c:a", "pcm_s16le",
            "-f", "wav", temporary
        });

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
