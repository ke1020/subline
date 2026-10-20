namespace Subline.Services;

public interface IDialogService
{
    Task<IReadOnlyList<string>> PickOpenFilesAsync(string title, CancellationToken cancellationToken = default);
}