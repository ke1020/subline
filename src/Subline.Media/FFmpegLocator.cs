using System.Diagnostics;
using Subline.Core;

namespace Subline.Media;

public sealed record FFmpegToolchain(string FfmpegPath, string FfprobePath, string? Version);

public interface IFFmpegLocator
{
    Task<FFmpegToolchain?> ResolveAsync(CancellationToken cancellationToken = default);

    void Reset();
}

public sealed class FFmpegLocator : IFFmpegLocator
{
    /// <summary>「导入 ffmpeg」的托管目录：实际可写的 tools/ffmpeg，与导入服务共用。</summary>
    public static string ManagedDirectory { get; } = Path.Combine(AppPaths.WritableToolsRoot, "ffmpeg");

    private readonly FfmpegOptions _options;
    private FFmpegToolchain? _cached;

    public FFmpegLocator(FfmpegOptions options)
    {
        _options = options;
    }

    public void Reset() => _cached = null;

    public async Task<FFmpegToolchain?> ResolveAsync(CancellationToken cancellationToken = default)
    {
        if (_cached is not null)
        {
            return _cached;
        }

        foreach (var candidate in EnumerateCandidates())
        {
            if (!File.Exists(candidate))
            {
                continue;
            }

            var version = await ProbeVersionAsync(candidate, cancellationToken).ConfigureAwait(false);
            if (version is null)
            {
                continue;
            }

            var ffprobe = !string.IsNullOrWhiteSpace(_options.FfprobePath) && File.Exists(_options.FfprobePath)
                ? _options.FfprobePath
                : Path.Combine(Path.GetDirectoryName(candidate)!, FfprobeFileName);
            _cached = new FFmpegToolchain(candidate, File.Exists(ffprobe) ? ffprobe : candidate, version);
            return _cached;
        }

        return null;
    }

    private IEnumerable<string> EnumerateCandidates()
    {
        if (!string.IsNullOrWhiteSpace(_options.FfmpegPath))
        {
            yield return _options.FfmpegPath;
        }

        var fromEnvironment = Environment.GetEnvironmentVariable("SUBLINE_FFMPEG_PATH");
        if (!string.IsNullOrWhiteSpace(fromEnvironment))
        {
            yield return fromEnvironment;
        }

        yield return Path.Combine(ManagedDirectory, FfmpegFileName);

        // 只读安装（Linux 包管理器装到 /opt）时，随包内置的 ffmpeg 仍可用。
        var bundledDirectory = Path.Combine(AppContext.BaseDirectory, "tools", "ffmpeg");
        if (!string.Equals(ManagedDirectory, bundledDirectory, PathComparison.Comparison))
        {
            yield return Path.Combine(bundledDirectory, FfmpegFileName);
        }

        yield return Path.Combine(AppContext.BaseDirectory, FfmpegFileName);

        var searchPaths = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var segment in searchPaths.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            yield return Path.Combine(segment.Trim('"'), FfmpegFileName);
        }

        if (OperatingSystem.IsWindows())
        {
            yield return @"C:\ffmpeg\bin\ffmpeg.exe";
            yield return @"C:\Program Files\ffmpeg\bin\ffmpeg.exe";
        }
        else
        {
            yield return "/usr/bin/ffmpeg";
            yield return "/usr/local/bin/ffmpeg";
            yield return "/opt/homebrew/bin/ffmpeg";
        }
    }

    private async Task<string?> ProbeVersionAsync(string executablePath, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executablePath,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.ArgumentList.Add("-version");

        try
        {
            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return null;
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(_options.VersionProbeTimeout);

            var firstLine = await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(firstLine) ? null : firstLine.Trim();
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static string FfmpegFileName => OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";

    public static string FfprobeFileName => OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";
}