namespace Subline.Core;

/// <summary>
/// 路径约定：应用组件（引擎 / ffmpeg）只装在本应用目录的 <see cref="ApplicationToolsRoot"/> 下；
/// 用户数据与缓存仍放 <see cref="UserDataRoot"/>，由 <see cref="ResolveWritableRoot"/> 兼容旧安装目录。
/// </summary>
public static class AppPaths
{
    /// <summary>用户数据根目录：Windows <c>%AppData%\Subline</c>、macOS <c>~/Library/Application Support/Subline</c>、Linux <c>~/.config/Subline</c>。</summary>
    public static string UserDataRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Subline");

    /// <summary>本应用目录（可执行文件所在目录）。</summary>
    public static string ApplicationRoot => AppContext.BaseDirectory;

    /// <summary>应用组件唯一的安装根：<c>&lt;本应用目录&gt;/tools</c>。</summary>
    public static string ApplicationToolsRoot => Path.Combine(ApplicationRoot, "tools");

    /// <summary>旧版本把应用组件装到用户数据目录时的位置，启动时由 <see cref="MigrateLegacyTools"/> 搬回本应用目录。</summary>
    public static string LegacyToolsRoot => Path.Combine(UserDataRoot, "tools");

    /// <summary>
    /// 解析一个用户数据目录：老位置（安装目录下的同名目录）存在时继续沿用，避免升级后「模型 / 输出不见了」；
    /// 否则落到用户数据目录。返回值不做创建，由调用方按需创建。
    /// <para>应用组件（引擎 / ffmpeg）不适用本方法：它们固定装在本应用目录，见 <see cref="ApplicationToolsRoot"/>。</para>
    /// </summary>
    public static string ResolveWritableRoot(string legacyDirectory, params string[] userSegments)
    {
        if (!string.IsNullOrWhiteSpace(legacyDirectory) && Directory.Exists(legacyDirectory))
        {
            return legacyDirectory;
        }

        var segments = new string[userSegments.Length + 1];
        segments[0] = UserDataRoot;
        userSegments.CopyTo(segments, 1);
        return Path.Combine(segments);
    }

    /// <summary>把旧版装在用户数据目录 tools/ 下的应用组件搬回本应用目录 tools/。</summary>
    public static void MigrateLegacyTools()
        => MigrateLegacyTools(ApplicationToolsRoot, LegacyToolsRoot);

    /// <summary>
    /// 单测可注入两个根目录。目标已存在时只补齐缺失文件、绝不覆盖；搬完删空目录。
    /// 单个子目录失败只跳过并留痕，迁移本身不能阻塞应用启动。
    /// </summary>
    public static void MigrateLegacyTools(string applicationToolsRoot, string legacyToolsRoot)
    {
        if (string.IsNullOrWhiteSpace(applicationToolsRoot) || string.IsNullOrWhiteSpace(legacyToolsRoot)
            || !Directory.Exists(legacyToolsRoot))
        {
            return;
        }

        try
        {
            if (string.Equals(
                    Path.GetFullPath(applicationToolsRoot).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(legacyToolsRoot).TrimEnd(Path.DirectorySeparatorChar),
                    PathComparison.Comparison))
            {
                return;
            }

            Directory.CreateDirectory(applicationToolsRoot);

            foreach (var source in Directory.EnumerateDirectories(legacyToolsRoot))
            {
                var name = Path.GetFileName(source);
                if (string.IsNullOrEmpty(name) || name is "." or "..")
                {
                    continue;
                }

                MigrateEntry(source, Path.Combine(applicationToolsRoot, name));
            }

            foreach (var file in Directory.EnumerateFiles(legacyToolsRoot))
            {
                var destination = Path.Combine(applicationToolsRoot, Path.GetFileName(file));
                if (!File.Exists(destination))
                {
                    MigrateEntry(file, destination);
                }
            }

            DeleteEmptyTree(legacyToolsRoot);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            Log($"枚举旧 tools 目录失败：{ex.Message}");
        }
    }

    private static void MigrateEntry(string source, string target)
    {
        try
        {
            if (Directory.Exists(target) && Directory.Exists(source))
            {
                MergeDirectory(source, target);
            }
            else if (!Directory.Exists(target) && !File.Exists(target))
            {
                MoveOrCopy(source, target);
            }

            DeleteEmptyTree(source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"迁移旧组件失败：{source} → {target}：{ex.Message}");
        }
    }

    private static void MergeDirectory(string source, string target)
    {
        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            var child = Path.Combine(target, Path.GetFileName(directory));
            if (Directory.Exists(child))
            {
                MergeDirectory(directory, child);
            }
            else
            {
                MoveOrCopy(directory, child);
            }
        }

        foreach (var file in Directory.EnumerateFiles(source))
        {
            var destination = Path.Combine(target, Path.GetFileName(file));
            if (!File.Exists(destination))
            {
                MoveOrCopy(file, destination);
            }
        }
    }

    /// <summary>优先同卷 Move；跨卷时退回复制，成功后删源，保证下一次启动不会重复搬。</summary>
    private static void MoveOrCopy(string source, string destination)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var isDirectory = Directory.Exists(source);
        try
        {
            if (isDirectory)
            {
                Directory.Move(source, destination);
            }
            else
            {
                File.Move(source, destination, overwrite: false);
            }

            return;
        }
        catch (IOException)
        {
            // 跨卷 Directory.Move / File.Move 会失败，退化成复制。
        }

        if (isDirectory)
        {
            CopyDirectory(source, destination);
            Directory.Delete(source, recursive: true);
        }
        else
        {
            File.Copy(source, destination, overwrite: false);
            File.Delete(source);
        }
    }

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            File.Copy(file, Path.Combine(destination, Path.GetFileName(file)), overwrite: false);
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            CopyDirectory(directory, Path.Combine(destination, Path.GetFileName(directory)));
        }
    }

    private static void DeleteEmptyTree(string root)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        foreach (var directory in Directory.EnumerateDirectories(root))
        {
            DeleteEmptyTree(directory);
        }

        if (!Directory.EnumerateFileSystemEntries(root).Any())
        {
            Directory.Delete(root);
        }
    }

    private static void Log(string message) => System.Diagnostics.Debug.WriteLine($"[Subline] {message}");
}
