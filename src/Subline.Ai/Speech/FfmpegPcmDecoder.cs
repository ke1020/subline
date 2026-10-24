using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Subline.Core.Diagnostics;

namespace Subline.Ai.Speech;

public sealed record DecodedAudio(float[] Samples, int SampleRate)
{
    public TimeSpan Duration => TimeSpan.FromSeconds((double)Samples.Length / SampleRate);
}

public static class FfmpegPcmDecoder
{
    public const int TargetSampleRate = 16000;

    public static async Task<DecodedAudio> DecodeAsync(string sourcePath, string ffmpegPath,
        IProgress<double>? progress, CancellationToken cancellationToken, IDebugTrace? trace = null)
    {
        var startInfo = new ProcessStartInfo(ffmpegPath)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        var arguments = new[]
        {
            "-hide_banner", "-nostdin", "-progress", "pipe:2", "-nostats",
            "-i", sourcePath, "-vn", "-ac", "1", "-ar", TargetSampleRate.ToString(CultureInfo.InvariantCulture),
            "-f", "f32le", "-"
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        if (trace is not null)
        {
            trace.Section("音频解码");
            trace.Write($"command: {ffmpegPath} {string.Join(' ', arguments.Select(QuoteArgument))}");
        }

        var stopwatch = Stopwatch.StartNew();

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException("无法启动 ffmpeg 解码音频。");
        }

        var errorTail = new List<string>();
        var durationSeconds = 0d;

        var errorPump = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync(cancellationToken).ConfigureAwait(false) is { } line)
            {
                if (durationSeconds <= 0)
                {
                    var index = line.IndexOf("Duration: ", StringComparison.Ordinal);
                    if (index >= 0)
                    {
                        var text = line[(index + 10)..].Split(',')[0].Trim();
                        if (TimeSpan.TryParse(text, CultureInfo.InvariantCulture, out var parsed))
                        {
                            durationSeconds = parsed.TotalSeconds;
                        }
                    }
                }

                if (line.StartsWith("out_time_us=", StringComparison.Ordinal)
                    && durationSeconds > 0
                    && long.TryParse(line[12..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var microseconds)
                    && microseconds >= 0)
                {
                    progress?.Report(Math.Clamp(microseconds / 1_000_000d / durationSeconds, 0, 1));
                }
                else if (line.Contains("rror", StringComparison.OrdinalIgnoreCase))
                {
                    errorTail.Add(line);
                }

                if (line.StartsWith("out_time", StringComparison.Ordinal)
                    || line.StartsWith("progress=", StringComparison.Ordinal)
                    || line.StartsWith("speed=", StringComparison.Ordinal)
                    || line.StartsWith("bitrate=", StringComparison.Ordinal)
                    || line.StartsWith("total_size=", StringComparison.Ordinal))
                {
                    continue;
                }

                trace?.Write("[ffmpeg] " + line);
            }
        }, cancellationToken);

        using var buffer = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        await errorPump.ConfigureAwait(false);

        stopwatch.Stop();
        trace?.Write($"exit={process.ExitCode} elapsed={stopwatch.Elapsed.TotalSeconds:0.00}s");

        if (process.ExitCode != 0)
        {
            var detail = errorTail.Count > 0 ? string.Join(" / ", errorTail.TakeLast(2)) : $"退出码 {process.ExitCode}";
            throw new InvalidOperationException($"音频解码失败：{detail}");
        }

        if (buffer.Length < sizeof(float))
        {
            throw new InvalidOperationException("音频解码结果为空，请确认源文件包含可识别的音轨。");
        }

        var bytes = buffer.GetBuffer().AsSpan(0, (int)buffer.Length);
        var samples = MemoryMarshal.Cast<byte, float>(bytes).ToArray();
        progress?.Report(1d);

        var decoded = new DecodedAudio(samples, TargetSampleRate);
        trace?.Write($"解码结果：{decoded.Duration} / {TargetSampleRate} Hz");
        return decoded;
    }

    private static string QuoteArgument(string value)
        => value.Length == 0 || value.IndexOfAny(new[] { ' ', '\t', '"' }) >= 0
            ? "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : value;
}