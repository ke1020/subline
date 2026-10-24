using System.Text;

namespace Subline.Services;

/// <summary>
/// 任务调试日志的落盘助手：调试模式下每个任务在自身输出目录写一份 <c>{stem}.debug.log</c>。
/// </summary>
public static class TaskDebugLog
{
    /// <summary>调试日志的固定后缀，与产物文件（srt/txt/视频）区分。</summary>
    public const string FileExtension = ".debug.log";

    /// <summary>任务调试日志的落盘路径：与任务产物同目录，文件名取源文件主名。</summary>
    public static string ResolvePath(string outputDirectory, string sourcePath)
        => Path.Combine(outputDirectory, Path.GetFileNameWithoutExtension(sourcePath) + FileExtension);

    /// <summary>写盘失败返回 <c>null</c>，调试日志不允许影响任务本身。</summary>
    public static async Task<string?> SaveAsync(string path, string content)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            await File.WriteAllTextAsync(path, content, new UTF8Encoding(false)).ConfigureAwait(false);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException
            or ArgumentException or PathTooLongException)
        {
            return null;
        }
    }
}
