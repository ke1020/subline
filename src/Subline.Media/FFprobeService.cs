using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Subline.Media;

/// <summary>
/// 探测结果。<see cref="Width"/>/<see cref="Height"/> 是<b>显示尺寸</b>（已按旋转与 SAR 修正），
/// 水印换、预览画布、字幕画幅都拿它当基准——用 coded 尺寸会让竖拍素材整体错位。
/// </summary>
public sealed record MediaProbeInfo(
    TimeSpan? Duration,
    long SizeBytes,
    int? Width,
    int? Height,
    string? VideoCodec,
    string? AudioCodec,
    int? SampleRate,
    int? Channels,
    int SubtitleStreams,
    int Rotation = 0,
    string? ColorPrimaries = null,
    string? ColorTransfer = null,
    string? ColorSpace = null,
    int? BitDepth = null)
{
    /// <summary>源是否 10bit 及以上：合并重编码要保住位深，否则 HDR 素材会掉成 8bit。</summary>
    public bool IsHighBitDepth => BitDepth is >= 10;
}

public interface IMediaProbe
{
    Task<MediaProbeInfo?> ProbeAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>
/// 显示尺寸的换算规则，单独抽出来便于单测：ffprobe 给的是 coded 尺寸，
/// 手机竖拍靠 rotation 元数据才转正，变形像素（SAR≠1）还要再修一次宽度。
/// </summary>
public static class ProbeGeometry
{
    /// <summary>把「编码尺寸 + 旋转 + SAR」换算成播放器真正看到的宽高。</summary>
    public static (int? Width, int? Height) DisplaySize(int? width, int? height, int rotation,
        string? sampleAspectRatio)
    {
        if (width is not > 0 || height is not > 0)
        {
            return (width, height);
        }

        var normalized = ((rotation % 360) + 360) % 360;
        var swapped = normalized is 90 or 270;

        var displayWidth = swapped ? height.Value : width.Value;
        var displayHeight = swapped ? width.Value : height.Value;

        var sar = ParseRatio(sampleAspectRatio);
        if (sar is > 0 && Math.Abs(sar.Value - 1) > 0.001)
        {
            displayWidth = Math.Max(1, (int)Math.Round(displayWidth * sar.Value));
        }

        return (displayWidth, displayHeight);
    }

    /// <summary>解析 <c>4:3</c> / <c>1:1</c> / <c>0:1</c> 这类宽高比；无法解析返回 <c>null</c>。</summary>
    public static double? ParseRatio(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var parts = value.Split(':', '/');
        if (parts.Length != 2 ||
            !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var numerator) ||
            !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var denominator) ||
            denominator <= 0 || numerator <= 0)
        {
            return null;
        }

        return numerator / denominator;
    }
}

public sealed class FFprobeService : IMediaProbe
{
    private readonly IFFmpegLocator _locator;

    public FFprobeService(IFFmpegLocator locator)
    {
        _locator = locator;
    }

    public async Task<MediaProbeInfo?> ProbeAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        var toolchain = await _locator.ResolveAsync(cancellationToken).ConfigureAwait(false);
        if (toolchain is null)
        {
            return null;
        }

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = toolchain.FfprobePath,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };

            process.StartInfo.ArgumentList.Add("-v");
            process.StartInfo.ArgumentList.Add("error");
            process.StartInfo.ArgumentList.Add("-print_format");
            process.StartInfo.ArgumentList.Add("json");
            process.StartInfo.ArgumentList.Add("-show_format");
            process.StartInfo.ArgumentList.Add("-show_streams");
            process.StartInfo.ArgumentList.Add(path);

            process.Start();
            var stdout = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            _ = process.StandardError.ReadToEndAsync(cancellationToken);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            if (process.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                return null;
            }

            return Parse(stdout, new FileInfo(path).Length);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>解析 ffprobe 的 JSON 输出（public 只为单测，不要在产品代码里直接调）。</summary>
    public static MediaProbeInfo Parse(string json, long sizeBytes)
    {
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        TimeSpan? duration = null;
        if (root.TryGetProperty("format", out var format))
        {
            if (format.TryGetProperty("duration", out var durationElement) &&
                double.TryParse(durationElement.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds))
            {
                duration = TimeSpan.FromSeconds(seconds);
            }

            if (format.TryGetProperty("size", out var sizeElement) &&
                long.TryParse(sizeElement.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var probedSize) &&
                probedSize > 0)
            {
                sizeBytes = probedSize;
            }
        }

        int? width = null;
        int? height = null;
        string? videoCodec = null;
        string? audioCodec = null;
        int? sampleRate = null;
        int? channels = null;
        var subtitleStreams = 0;
        var videoStreamSeen = false;
        var rotation = 0;
        string? sampleAspectRatio = null;
        string? colorPrimaries = null;
        string? colorTransfer = null;
        string? colorSpace = null;
        int? bitDepth = null;

        if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array)
        {
            foreach (var stream in streams.EnumerateArray())
            {
                var type = stream.TryGetProperty("codec_type", out var typeElement) ? typeElement.GetString() : null;
                switch (type)
                {
                    case "video":
                        videoCodec ??= stream.TryGetProperty("codec_name", out var vc) ? vc.GetString() : null;
                        if (width is null && stream.TryGetProperty("width", out var w) && w.TryGetInt32(out var valueW))
                        {
                            width = valueW;
                        }

                        if (height is null && stream.TryGetProperty("height", out var h) && h.TryGetInt32(out var valueH))
                        {
                            height = valueH;
                        }

                        // 只有第一路视频流决定方向与色彩：后续封面图之类的流不该覆盖它。
                        if (!videoStreamSeen)
                        {
                            videoStreamSeen = true;
                            rotation = ReadRotation(stream);
                        }

                        sampleAspectRatio ??= ReadString(stream, "sample_aspect_ratio");
                        colorPrimaries ??= ReadString(stream, "color_primaries");
                        colorTransfer ??= ReadString(stream, "color_transfer");
                        colorSpace ??= ReadString(stream, "color_space");
                        bitDepth ??= ReadBitDepth(stream);
                        break;

                    case "audio":
                        audioCodec ??= stream.TryGetProperty("codec_name", out var ac) ? ac.GetString() : null;
                        if (sampleRate is null && stream.TryGetProperty("sample_rate", out var sr) &&
                            int.TryParse(sr.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rate))
                        {
                            sampleRate = rate;
                        }

                        if (channels is null && stream.TryGetProperty("channels", out var ch) && ch.TryGetInt32(out var valueCh))
                        {
                            channels = valueCh;
                        }

                        break;

                    case "subtitle":
                        subtitleStreams++;
                        break;
                }
            }
        }

        var (displayWidth, displayHeight) = ProbeGeometry.DisplaySize(width, height, rotation, sampleAspectRatio);

        return new MediaProbeInfo(duration, sizeBytes, displayWidth, displayHeight,
            NormalizeCodec(videoCodec), NormalizeCodec(audioCodec), sampleRate, channels, subtitleStreams,
            rotation, colorPrimaries, colorTransfer, colorSpace, bitDepth);
    }

    /// <summary>旋转有两种写法：新版本在 <c>side_data_list[].rotation</c>，老版本在 <c>tags.rotate</c>。</summary>
    private static int ReadRotation(JsonElement stream)
    {
        if (stream.TryGetProperty("side_data_list", out var sideData) && sideData.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in sideData.EnumerateArray())
            {
                if (!item.TryGetProperty("rotation", out var rotationElement))
                {
                    continue;
                }

                if (rotationElement.ValueKind == JsonValueKind.Number && rotationElement.TryGetDouble(out var value))
                {
                    return (int)Math.Round(value);
                }
            }
        }

        return int.TryParse(ReadString(stream, "tags", "rotate"), NumberStyles.Integer, CultureInfo.InvariantCulture,
            out var legacy)
            ? legacy
            : 0;
    }

    private static int? ReadBitDepth(JsonElement stream)
    {
        if (int.TryParse(ReadString(stream, "bits_per_raw_sample"), NumberStyles.Integer, CultureInfo.InvariantCulture,
                out var raw) && raw > 0)
        {
            return raw;
        }

        // pix_fmt 兜底：p010/p016、yuv420p10le、yuv422p12be、gray16le…
        // 注意不能取第一个数字（yuv420 里的 420 会骗人），只认常见的位深后缀。
        var pixelFormat = ReadString(stream, "pix_fmt")?.ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(pixelFormat))
        {
            return null;
        }

        if (pixelFormat.Contains("p016", StringComparison.Ordinal))
        {
            return 16;
        }

        if (pixelFormat.Contains("p010", StringComparison.Ordinal))
        {
            return 10;
        }

        foreach (var depth in new[] { 16, 12, 10 })
        {
            if (pixelFormat.Contains($"{depth}le", StringComparison.Ordinal) ||
                pixelFormat.Contains($"{depth}be", StringComparison.Ordinal))
            {
                return depth;
            }
        }

        return 8;
    }

    private static string? ReadString(JsonElement element, string name)
        => element.TryGetProperty(name, out var value) ? value.GetString() : null;

    private static string? ReadString(JsonElement element, string parent, string name)
        => element.TryGetProperty(parent, out var nested) &&
           nested.ValueKind == JsonValueKind.Object &&
           nested.TryGetProperty(name, out var value)
            ? value.GetString()
            : null;

    private static string? NormalizeCodec(string? codec) => codec?.ToLowerInvariant() switch
    {
        "h264" => "H.264",
        "hevc" => "HEVC",
        "prores" => "ProRes",
        "vp9" => "VP9",
        "av1" => "AV1",
        "aac" => "AAC",
        "mp3" => "MP3",
        "flac" => "FLAC",
        "opus" => "Opus",
        "vorbis" => "Vorbis",
        "pcm_s16le" => "PCM",
        "pcm_s24le" => "PCM",
        "pcm_s16be" => "PCM",
        "pcm_f32le" => "PCM",
        null or "" => null,
        var other => other.ToUpperInvariant()
    };
}
