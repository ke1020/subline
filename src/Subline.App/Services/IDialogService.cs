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

    Task<string?> PickFolderAsync(string title, CancellationToken cancellationToken = default);
}