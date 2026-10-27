namespace Subline.Tests;

/// <summary>
/// 测试用的临时目录。按 AGENTS.md §2.3 / §16.2，产物一律落在仓库根 <c>.tmp/test-artifacts/</c> 下，
/// 不写系统临时目录、不落到源码树；用例结束即删除。
/// </summary>
internal sealed class TestWorkspace : IDisposable
{
    public TestWorkspace()
    {
        Root = Path.Combine(FindRepositoryRoot(), ".tmp", "test-artifacts", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Root);
    }

    /// <summary>本次用例独占的目录，配音产物与临时片段都在它下面。</summary>
    public string Root { get; }

    public string Combine(params string[] parts) => Path.Combine([Root, .. parts]);

    public string WriteFile(string relativePath, string content)
    {
        var path = Combine(relativePath.Split('/', '\\'));
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(path, content);
        return path;
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 清理失败不应掩盖用例本身的失败原因。
        }
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Subline.sln")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
               ?? throw new InvalidOperationException("未能从测试输出目录回溯到仓库根（缺少 Subline.sln）。");
    }
}
