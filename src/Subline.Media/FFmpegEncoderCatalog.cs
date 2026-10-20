using System.Diagnostics;
using System.Text;

namespace Subline.Media;

public interface IFFmpegEncoderCatalog
{
    Task<IReadOnlySet<string>> GetAsync(CancellationToken cancellationToken = default);

    void Reset();
}

public sealed class FFmpegEncoderCatalog : IFFmpegEncoderCatalog
{
    private readonly IFFmpegLocator _locator;
    private IReadOnlySet<string>? _cached;

    public FFmpegEncoderCatalog(IFFmpegLocator locator)
    {
        _locator = locator;
    }

    public void Reset() => _cached = null;

    public async Task<IReadOnlySet<string>> GetAsync(CancellationToken cancellationToken = default)
    {
        if (_cached is not null)
        {
            return _cached;
        }

        var toolchain = await _locator.ResolveAsync(cancellationToken).ConfigureAwait(false);
        if (toolchain is null)
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = toolchain.FfmpegPath,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            foreach (var argument in FFmpegArgumentBuilder.BuildEncoderList())
            {
                startInfo.ArgumentList.Add(argument);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return names;
            }

            var output = await process.StandardOutput.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);

            foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("Encoders:", StringComparison.Ordinal) ||
                    trimmed.StartsWith("---", StringComparison.Ordinal) ||
                    trimmed.StartsWith("V.....", StringComparison.Ordinal))
                {
                    continue;
                }

                var columns = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (columns.Length >= 2 && columns[0].Length == 6)
                {
                    names.Add(columns[1]);
                }
            }

            _cached = names;
            return names;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return names;
        }
    }
}