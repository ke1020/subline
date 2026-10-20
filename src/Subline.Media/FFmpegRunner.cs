using System.Diagnostics;
using System.Text;
using Subline.Core;

namespace Subline.Media;

public sealed record FFmpegRequest(string ExecutablePath, IReadOnlyList<string> Arguments, long TotalMicroseconds = 0);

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

        return new FFmpegRunResult(process.HasExited ? process.ExitCode : -1, canceled,
            string.Join(Environment.NewLine, errorTail), stopwatch.Elapsed);
    }
}