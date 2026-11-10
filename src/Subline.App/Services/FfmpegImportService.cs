using Subline.Media;

namespace Subline.Services;

public enum FfmpegImportErrorCode
{
    None,
    NotFound,
    InvalidFile,
    IoFailure
}

public sealed record FfmpegImportResult(
    bool Success,
    FfmpegImportErrorCode Error,
    string? FfmpegPath,
    string? FfprobePath,
    bool ImportedProbe,
    string? Detail = null)
{
    public static FfmpegImportResult Ok(string ffmpegPath, string? ffprobePath, bool importedProbe)
        => new(true, FfmpegImportErrorCode.None, ffmpegPath, ffprobePath, importedProbe);

    public static FfmpegImportResult Fail(FfmpegImportErrorCode code, string? detail = null)
        => new(false, code, null, null, false, detail);
}

public interface IFfmpegImportService
{
    /// <summary>导入目标目录：与 <see cref="FFmpegLocator"/> 的托管候选目录一致。</summary>
    string TargetDirectory { get; }

    /// <summary>把选中的 ffmpeg（以及同目录的 ffprobe）复制进应用托管目录，不改用户原文件。</summary>
    Task<FfmpegImportResult> ImportAsync(string ffmpegPath, CancellationToken cancellationToken = default);
}

/// <summary>
/// 「导入 ffmpeg」不是只记一个路径：把二进制复制进应用自己的可写目录，卸载 / 移动原目录后仍可用。
/// 复制走 .part + 原子替换（下载最佳实践 §4 / §8）；同目录存在 ffprobe 时一并带入。
/// </summary>
public sealed class FfmpegImportService : IFfmpegImportService
{
    private const string PartSuffix = ".part";
    private const int BufferSize = 64 * 1024;

    /// <summary>单测用：注入临时目录，避免写真实用户数据目录。</summary>
    public FfmpegImportService(string? targetDirectory = null)
    {
        TargetDirectory = targetDirectory ?? FFmpegLocator.ManagedDirectory;
    }

    public string TargetDirectory { get; }

    public async Task<FfmpegImportResult> ImportAsync(string ffmpegPath,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(ffmpegPath) || !File.Exists(ffmpegPath))
        {
            return FfmpegImportResult.Fail(FfmpegImportErrorCode.NotFound, ffmpegPath);
        }

        try
        {
            if (new FileInfo(ffmpegPath).Length == 0)
            {
                return FfmpegImportResult.Fail(FfmpegImportErrorCode.InvalidFile, ffmpegPath);
            }

            Directory.CreateDirectory(TargetDirectory);
            var target = Path.Combine(TargetDirectory, FFmpegLocator.FfmpegFileName);
            await CopyAsync(ffmpegPath, target, cancellationToken).ConfigureAwait(false);
            EnsureExecutable(target);

            var sourceProbe = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(ffmpegPath))!,
                FFmpegLocator.FfprobeFileName);
            string? probePath = null;
            if (File.Exists(sourceProbe) && new FileInfo(sourceProbe).Length > 0)
            {
                probePath = Path.Combine(TargetDirectory, FFmpegLocator.FfprobeFileName);
                await CopyAsync(sourceProbe, probePath, cancellationToken).ConfigureAwait(false);
                EnsureExecutable(probePath);
            }

            return FfmpegImportResult.Ok(target, probePath, probePath is not null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
                                       or PathTooLongException)
        {
            return FfmpegImportResult.Fail(FfmpegImportErrorCode.IoFailure, ex.Message);
        }
    }

    private static async Task CopyAsync(string source, string destination,
        CancellationToken cancellationToken)
    {
        var part = destination + PartSuffix;
        try
        {
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read,
                             FileShare.Read, BufferSize, FileOptions.Asynchronous | FileOptions.SequentialScan))
            await using (var output = new FileStream(part, FileMode.Create, FileAccess.Write,
                             FileShare.None, BufferSize, FileOptions.Asynchronous))
            {
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                await output.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(part, destination, overwrite: true);
        }
        finally
        {
            TryDelete(part);
        }
    }

    /// <summary>zip / 网络下载的二进制常丢执行位；POSIX 上补回来，Windows 是空操作。</summary>
    private static void EnsureExecutable(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            var mode = File.GetUnixFileMode(path);
            File.SetUnixFileMode(path, mode | UnixFileMode.UserExecute | UnixFileMode.GroupExecute
                | UnixFileMode.OtherExecute);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            // 补位失败不覆盖导入结果：检测阶段会明确报「未检测到 ffmpeg」。
        }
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
            // 清理失败不覆盖原始错误。
        }
    }
}
