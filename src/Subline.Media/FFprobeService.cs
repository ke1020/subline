using System.Diagnostics;
using System.Globalization;
using System.Text.Json;

namespace Subline.Media;

public sealed record MediaProbeInfo(
    TimeSpan? Duration,
    long SizeBytes,
    int? Width,
    int? Height,
    string? VideoCodec,
    string? AudioCodec,
    int? SampleRate,
    int? Channels,
    int SubtitleStreams);

public interface IMediaProbe
{
    Task<MediaProbeInfo?> ProbeAsync(string path, CancellationToken cancellationToken = default);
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

    private static MediaProbeInfo Parse(string json, long sizeBytes)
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

        return new MediaProbeInfo(duration, sizeBytes, width, height,
            NormalizeCodec(videoCodec), NormalizeCodec(audioCodec), sampleRate, channels, subtitleStreams);
    }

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