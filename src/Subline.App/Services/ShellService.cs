using System.Diagnostics;

namespace Subline.Services;

/// <summary>系统外壳交互（用文件管理器打开目录等），供 ViewModel 调用，避免直接碰 <see cref="Process"/>。</summary>
public interface IShellService
{
    /// <summary>用系统文件管理器打开目录；目录不存在时自动创建。失败返回 <c>false</c>。</summary>
    bool OpenFolder(string path);
}

public sealed class ShellService : IShellService
{
    public bool OpenFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        try
        {
            Directory.CreateDirectory(path);
            using var process = Process.Start(new ProcessStartInfo(Path.GetFullPath(path))
            {
                UseShellExecute = true
            });
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }
}
