using System.Diagnostics;
using System.Text;
using Subline.Core;
using Subline.Core.Diagnostics;

namespace Subline.Media;

public sealed record FFmpegRequest(
    string ExecutablePath,
    IReadOnlyList<string> Arguments,
    long TotalMicroseconds = 0,
    IDebugTrace? Trace = null);

public sealed record FFmpegRunResult(int ExitCode, bool Canceled, string ErrorTail, TimeSpan Elapsed)
{
    public bool Succeeded => !Canceled && ExitCode == 0;
}

public interface IFFmpegRunner
{
    Task<FFmpegRunResult> RunAsync(FFmpegRequest request, IProgress<FFmpegProgress>? progress = null,
        CancellationToken cancellationToken = default);
}

public sealed class FFmpegRunner : IFFmpegRunner
{
    private readonly FfmpegOptions _options;

    public FFmpegRunner(FfmpegOptions options)
    {
        _options = options;
    }

    public async Task<FFmpegRunResult> RunAsync(FFmpegRequest request, IProgress<FFmpegProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = request.ExecutablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var argument in request.Arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var errorTail = new Queue<string>(_options.ErrorTailLines);
        var parser = new FFmpegProgressParser();
        var stopwatch = Stopwatch.StartNew();
        var canceled = false;

        var trace = request.Trace;
        trace?.Write("command: " + FormatCommandLine(request.ExecutablePath, request.Arguments));

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        process.StandardInput.Close();

        var errorTask = Task.Run(async () =>
        {
            while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (errorTail.Count == _options.ErrorTailLines)
                {
                    errorTail.Dequeue();
                }

                errorTail.Enqueue(line);
                trace?.Write("[stderr] " + line);
            }
        }, CancellationToken.None);

        var outputTask = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
            {
                if (parser.TryAccept(line, out var parsed))
                {
                    progress?.Report(parsed);
                }
            }
        }, CancellationToken.None);

        using var registration = cancellationToken.Register(() =>
        {
            canceled = true;
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch (InvalidOperationException)
            {
            }
            catch (NotSupportedException)
            {
            }
        });

        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            canceled = true;
        }

        await Task.WhenAll(errorTask, outputTask).ConfigureAwait(false);
        stopwatch.Stop();

        var exitCode = process.HasExited ? process.ExitCode : -1;
        trace?.Write($"exit={exitCode} canceled={canceled} elapsed={stopwatch.Elapsed.TotalSeconds:0.00}s");

        return new FFmpegRunResult(exitCode, canceled,
            string.Join(Environment.NewLine, errorTail), stopwatch.Elapsed);
    }

    /// <summary>把参数拼成可直接复制到终端复现的命令行。</summary>
    private static string FormatCommandLine(string executablePath, IReadOnlyList<string> arguments)
        => Quote(executablePath) + " " + string.Join(' ', arguments.Select(Quote));

    private static string Quote(string value)
        => value.Length == 0 || value.IndexOfAny(new[] { ' ', '\t', '"' }) >= 0
            ? "\"" + value.Replace("\"", "\\\"", StringComparison.Ordinal) + "\""
            : value;
}