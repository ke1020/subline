using Subline.Core;

namespace Subline.Media;

/// <summary>
/// 把「全局输出目录 + 源文件路径」解析成具体的任务输出目录：
/// 所有产物统一落在输出根目录下，每个任务占一个以源文件主名命名的子目录。
/// </summary>
public static class OutputDirectoryResolver
{
    private static readonly char[] InvalidChars =
        Path.GetInvalidFileNameChars().Concat(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' })
            .Distinct()
            .ToArray();

    /// <summary>输出根目录固定为数据目录下的 <c>output</c>，不再允许用户改路径。</summary>
    public static string DefaultRoot => AppPaths.OutputRoot;

    /// <summary>
    /// 解析某个源文件对应的任务输出目录：<c>{输出根}/{源文件主名}</c>。
    /// <paramref name="outputRoot"/> 只供单测注入临时目录，正常调用传 <c>null</c>。
    /// </summary>
    public static string ResolveTaskDirectory(string sourcePath, string? outputRoot = null)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            throw new ArgumentException("源文件路径不能为空。", nameof(sourcePath));
        }

        var root = string.IsNullOrWhiteSpace(outputRoot) ? DefaultRoot : Path.GetFullPath(outputRoot.Trim());
        return Path.Combine(root, BuildTaskFolderName(sourcePath));
    }

    /// <summary>构造任务子目录名：取源文件主名并剔除非法文件名字符。</summary>
    public static string BuildTaskFolderName(string sourcePath)
    {
        var stem = Path.GetFileNameWithoutExtension(sourcePath);
        var safe = new string(stem.Select(ch => InvalidChars.Contains(ch) ? '_' : ch).ToArray()).Trim();
        safe = safe.TrimEnd('.', ' ');

        if (safe.Length == 0)
        {
            return "task";
        }

        return safe.Length > 96 ? safe[..96] : safe;
    }
}
