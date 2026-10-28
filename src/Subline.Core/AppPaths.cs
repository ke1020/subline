namespace Subline.Core;

/// <summary>
/// 可写数据目录的解析。安装目录在 macOS（<c>.app</c> 包内、App Translocation）与 Linux（<c>/usr/lib</c>）
/// 上通常是只读的，把引擎、模型、默认输出写在 <see cref="AppContext.BaseDirectory"/> 下会导致
/// 「首次安装引擎 / 下载模型 / 导出」全部失败。
/// </summary>
public static class AppPaths
{
    /// <summary>用户数据根目录：Windows <c>%AppData%\Subline</c>、macOS <c>~/Library/Application Support/Subline</c>、Linux <c>~/.config/Subline</c>。</summary>
    public static string UserDataRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Subline");

    /// <summary>
    /// 解析一个可写目录：老位置（安装目录下的同名目录）存在时继续沿用，避免升级后「引擎 / 模型不见了」；
    /// 否则落到用户数据目录。返回值不做创建，由调用方按需创建。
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
}
