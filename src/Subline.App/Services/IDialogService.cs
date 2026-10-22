namespace Subline.Services;

public interface IDialogService
{
    Task<IReadOnlyList<string>> PickOpenFilesAsync(string title, CancellationToken cancellationToken = default);

    Task<string?> PickExecutableAsync(string title, CancellationToken cancellationToken = default);

    Task<string?> PickFolderAsync(string title, CancellationToken cancellationToken = default);
}