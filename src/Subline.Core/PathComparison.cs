namespace Subline.Core;

/// <summary>
/// 路径比较的平台规则：Windows 与 macOS 的默认文件系统大小写不敏感，Linux 敏感。
/// 越界校验、去重、缓存命中都用它，避免 Linux 上把 <c>models</c> 与 <c>Models</c> 当成同一个目录。
/// </summary>
public static class PathComparison
{
    /// <summary>当前平台的文件路径比较方式。</summary>
    public static StringComparison Comparison => OperatingSystem.IsLinux()
        ? StringComparison.Ordinal
        : StringComparison.OrdinalIgnoreCase;

    /// <summary>当前平台的文件路径比较器（字典 / 集合用）。</summary>
    public static StringComparer Comparer => OperatingSystem.IsLinux()
        ? StringComparer.Ordinal
        : StringComparer.OrdinalIgnoreCase;

    /// <summary><paramref name="target"/> 是否等于 <paramref name="root"/> 或位于其下（按当前平台规则）。</summary>
    public static bool IsUnder(string root, string target) => IsUnder(root, target, Comparison);

    /// <summary>指定比较规则的 <see cref="IsUnder"/> 重载，便于单测两个分支。</summary>
    public static bool IsUnder(string root, string target, StringComparison comparison)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        var targetFull = Path.GetFullPath(target).TrimEnd(Path.DirectorySeparatorChar);

        return targetFull.Equals(rootFull, comparison)
               || targetFull.StartsWith(rootFull + Path.DirectorySeparatorChar, comparison);
    }
}
