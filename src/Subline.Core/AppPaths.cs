namespace Subline.Core;

/// <summary>
/// 路径约定（按平台惯例）：
/// <list type="bullet">
/// <item>配置放 config 目录：Windows <c>%AppData%\Subline</c>、Linux <c>~/.config/Subline</c>。</item>
/// <item>数据放 data 目录：Windows <c>%LocalAppData%\Subline</c>、Linux <c>~/.local/share/Subline</c>；
/// 模型与输出固定落在这里。</item>
/// <item>应用组件（引擎 / ffmpeg）优先装在本应用目录的 <c>tools</c> 下；该目录不可写时
/// （典型是 Linux 包管理器装到 <c>/opt</c>）回落到数据目录下的 <c>tools</c>。</item>
/// </list>
/// 发布包内置的模型放在应用目录 <c>models</c> 下，首次启动复制到数据目录；
/// 旧版本把模型 / 输出 / 组件放在 config 或应用目录，启动时由迁移方法搬到新位置。
/// </summary>
public static class AppPaths
{
    /// <summary>配置根目录：Windows <c>%AppData%\Subline</c>、macOS <c>~/Library/Application Support/Subline</c>、Linux <c>~/.config/Subline</c>。</summary>
    public static string UserDataRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Subline");

    /// <summary>数据根目录：Windows <c>%LocalAppData%\Subline</c>、Linux <c>$XDG_DATA_HOME/Subline</c>（默认 <c>~/.local/share/Subline</c>）。</summary>
    public static string DataRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Subline");

    /// <summary>本应用目录（可执行文件所在目录）。</summary>
    public static string ApplicationRoot => AppContext.BaseDirectory;

    /// <summary>本应用目录下的组件根 <c>&lt;本应用目录&gt;/tools</c>；只读安装时可能不可写。</summary>
    public static string ApplicationToolsRoot => Path.Combine(ApplicationRoot, "tools");

    /// <summary>用户数据目录下的组件根，本应用目录不可写时使用。</summary>
    public static string UserToolsRoot => Path.Combine(DataRoot, "tools");

    /// <summary>模型固定安装目录：<c>&lt;数据根&gt;/models</c>。</summary>
    public static string ModelsRoot => Path.Combine(DataRoot, "models");

    /// <summary>产物固定输出目录：<c>&lt;数据根&gt;/output</c>。</summary>
    public static string OutputRoot => Path.Combine(DataRoot, "output");

    /// <summary>旧版本把应用组件装到 config 目录时的位置，启动时由 <see cref="MigrateLegacyTools()"/> 搬走。</summary>
    public static string LegacyToolsRoot => Path.Combine(UserDataRoot, "tools");

    private static readonly Lazy<string> WritableToolsRootValue = new(ResolveWritableToolsRoot);

    /// <summary>实际可写的组件根：优先本应用目录 <c>tools</c>，不可写时用 <see cref="UserToolsRoot"/>。</summary>
    public static string WritableToolsRoot => WritableToolsRootValue.Value;

    /// <summary>
    /// 目录是否可写；用于决定组件装到应用目录还是用户数据目录。
    /// 目录尚不存在时只探测父目录的可写性，避免仅为探测就创建出空的 <c>tools</c>。
    /// </summary>
    public static bool IsWritable(string directory)
    {
        try
        {
            var probeDirectory = directory;
            if (!Directory.Exists(directory))
            {
                var parent = Path.GetDirectoryName(Path.GetFullPath(directory));
                if (string.IsNullOrEmpty(parent))
                {
                    return false;
                }

                probeDirectory = parent;
            }

            var probe = Path.Combine(probeDirectory, ".subline-probe-" + Guid.NewGuid().ToString("N"));
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                                       or NotSupportedException or ArgumentException)
        {
            return false;
        }
    }

    private static string ResolveWritableToolsRoot()
        => IsWritable(ApplicationToolsRoot) ? ApplicationToolsRoot : UserToolsRoot;

    /// <summary>发布包内置模型的复制完成标记；存在时不再重复复制，用户删除后也不会自动恢复。</summary>
    public const string BundledModelsMarkerName = ".bundled-models";

    /// <summary>迁移旧数据并把发布包内置模型复制到数据目录；必须在模型 / 引擎服务解析路径前调用。</summary>
    public static void MigrateLegacyData()
    {
        // 先搬旧用户数据，再补内置模型：复制只补缺失文件，不会覆盖用户已有版本。
        MigrateDirectory(Path.Combine(UserDataRoot, "models"), ModelsRoot);
        SeedBundledModels();
        MigrateDirectory(Path.Combine(ApplicationRoot, "output"), OutputRoot);
        MigrateDirectory(Path.Combine(UserDataRoot, "output"), OutputRoot);
    }

    /// <summary>把发布包内置模型复制到数据目录（首次启动执行一次，只补缺失文件）。</summary>
    public static void SeedBundledModels()
        => SeedBundledModels(Path.Combine(ApplicationRoot, "models"), ModelsRoot);

    /// <summary>单测可注入两个根目录，验证复制与标记行为。</summary>
    public static void SeedBundledModels(string bundledModelsRoot, string modelsRoot)
    {
        if (!Directory.Exists(bundledModelsRoot) || SamePath(bundledModelsRoot, modelsRoot))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(modelsRoot);
            var marker = Path.Combine(modelsRoot, BundledModelsMarkerName);
            if (File.Exists(marker))
            {
                return;
            }

            CopyMissingTree(bundledModelsRoot, modelsRoot);
            File.WriteAllText(marker, DateTimeOffset.UtcNow.ToString("O"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            Log($"复制内置模型失败：{bundledModelsRoot} → {modelsRoot}：{ex.Message}");
        }
    }

    /// <summary>递归复制目录中目标不存在的文件，已有文件绝不覆盖。</summary>
    private static void CopyMissingTree(string source, string target)
    {
        Directory.CreateDirectory(target);

        foreach (var file in Directory.EnumerateFiles(source))
        {
            var destination = Path.Combine(target, Path.GetFileName(file));
            if (!File.Exists(destination))
            {
                File.Copy(file, destination);
            }
        }

        foreach (var directory in Directory.EnumerateDirectories(source))
        {
            CopyMissingTree(directory, Path.Combine(target, Path.GetFileName(directory)));
        }
    }

    /// <summary>把旧版装在 config 目录 tools/ 下的应用组件搬到实际可写的组件根。</summary>
    public static void MigrateLegacyTools()
        => MigrateLegacyTools(WritableToolsRoot, LegacyToolsRoot);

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
            if (SamePath(applicationToolsRoot, legacyToolsRoot))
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

    /// <summary>移动整个目录到目标；目标已存在时只补齐缺失文件。整体移动失败退化为逐项合并。</summary>
    private static void MigrateDirectory(string source, string target)
    {
        if (!Directory.Exists(source) || SamePath(source, target))
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            if (!Directory.Exists(target))
            {
                try
                {
                    Directory.Move(source, target);
                    return;
                }
                catch (IOException)
                {
                    // 跨卷时 Directory.Move 会失败，退化为逐项复制 + 删除。
                }
            }

            MergeDirectory(source, target);
            DeleteEmptyTree(source);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException
                                       or NotSupportedException)
        {
            Log($"迁移旧目录失败：{source} → {target}：{ex.Message}");
        }
    }

    private static bool SamePath(string left, string right)
        => string.Equals(
            Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar),
            PathComparison.Comparison);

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
            Log($"迁移旧内容失败：{source} → {target}：{ex.Message}");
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
            File.Copy(source, Path.Combine(destination, Path.GetFileName(file)), overwrite: false);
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
