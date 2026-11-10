namespace Subline.Services;

public interface IDialogService
{
    Task<IReadOnlyList<string>> PickOpenFilesAsync(string title, CancellationToken cancellationToken = default);

    Task<string?> PickExecutableAsync(string title, CancellationToken cancellationToken = default);

    /// <summary>选择“另存为”的目标文件（字幕文件类型过滤器）。用户取消时返回 <c>null</c>。</summary>
    Task<string?> PickSaveFileAsync(
        string title,
        string suggestedFileName,
        CancellationToken cancellationToken = default);

    /// <summary>选择单个音视频文件（不含字幕过滤）。用户取消时返回 <c>null</c>。</summary>
    Task<string?> PickMediaAsync(string title, CancellationToken cancellationToken = default);

    /// <summary>选择单个图片文件（水印 Logo）。用户取消时返回 <c>null</c>。</summary>
    Task<string?> PickImageAsync(string title, CancellationToken cancellationToken = default);

    /// <summary>选择单个字幕文件（srt/ass/ssa/vtt）。用户取消时返回 <c>null</c>。</summary>
    Task<string?> PickSubtitleAsync(string title, CancellationToken cancellationToken = default);

    /// <summary>选择本地模型包（zip）。用户取消时返回 <c>null</c>。</summary>
    Task<string?> PickModelPackageAsync(string title, CancellationToken cancellationToken = default);

    /// <summary>选择本地模型包的保存位置（zip）。用户取消时返回 <c>null</c>。</summary>
    Task<string?> SaveModelPackageAsync(string title, string suggestedFileName,
        CancellationToken cancellationToken = default);

    /// <summary>选择本地引擎包（zip）。用户取消时返回 <c>null</c>。</summary>
    Task<string?> PickEnginePackageAsync(string title, CancellationToken cancellationToken = default);

    /// <summary>选择本地引擎包的保存位置（zip）。用户取消时返回 <c>null</c>。</summary>
    Task<string?> SaveEnginePackageAsync(string title, string suggestedFileName,
        CancellationToken cancellationToken = default);

    Task<string?> PickFolderAsync(string title, CancellationToken cancellationToken = default);
}