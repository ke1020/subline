using Subline.Core;

namespace Subline.Media;

/// <summary>
/// 把「全局输出目录 + 源文件路径」解析成具体的任务输出目录：
/// 所有产物统一落在输出根目录下，每个任务占一个以源文件主名命名的子目录。
/// </summary>
public static class OutputDirectoryResolver
{
    /// <summary>未配置全局输出目录时使用的默认子目录名（位于用户数据目录下）。</summary>
    public const string DefaultRootFolderName = "output";

    private static readonly char[] InvalidChars =
        Path.GetInvalidFileNameChars().Concat(new[] { '\\', '/', ':', '*', '?', '"', '<', '>', '|' })
            .Distinct()
            .ToArray();

    /// <summary>
    /// 全局输出目录的默认值：老位置（安装目录下的 <c>output</c>）存在就沿用，否则用用户数据目录。
    /// 安装目录在 macOS / Linux 上可能只读，写不进去会让所有导出任务直接失败。
    /// </summary>
    public static string DefaultRoot => AppPaths.ResolveWritableRoot(
        Path.Combine(AppContext.BaseDirectory, DefaultRootFolderName), DefaultRootFolderName);

    /// <summary>把用户配置的全局输出目录（可为空）解析成绝对路径，无效时回落到默认值。</summary>
    public static string ResolveRoot(string? configuredRoot)
    {
        if (string.IsNullOrWhiteSpace(configuredRoot))
        {
            return DefaultRoot;
        }

        try
        {
            return Path.GetFullPath(configuredRoot.Trim());
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return DefaultRoot;
        }
    }

    /// <summary>解析某个源文件对应的任务输出目录：<c>{输出根}/{源文件主名}</c>。</summary>
    public static string ResolveTaskDirectory(string sourcePath, string? configuredRoot)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            throw new ArgumentException("源文件路径不能为空。", nameof(sourcePath));
        }

        return Path.Combine(ResolveRoot(configuredRoot), BuildTaskFolderName(sourcePath));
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
