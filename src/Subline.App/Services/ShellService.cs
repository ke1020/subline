using System.Diagnostics;

namespace Subline.Services;

/// <summary>
/// 系统外壳交互（用文件管理器打开目录、用默认浏览器打开链接），供 ViewModel 调用，
/// 避免直接碰 <see cref="Process"/>。
/// </summary>
public interface IShellService
{
    /// <summary>用系统文件管理器打开目录；目录不存在时自动创建。失败返回 <c>false</c>。</summary>
    bool OpenFolder(string path);

    /// <summary>用系统默认浏览器打开 http / https 链接；链接非法或启动失败返回 <c>false</c>。</summary>
    bool OpenUrl(string url);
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

    public bool OpenUrl(string url)
    {
        // 只放行 http / https：避免把 file: 或自定义协议当成外链直接交给系统执行。
        if (string.IsNullOrWhiteSpace(url)
            || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return false;
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri)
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
