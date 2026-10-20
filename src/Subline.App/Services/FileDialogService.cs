using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Subline.Core;
using Subline.Localization;

namespace Subline.Services;

public sealed class FileDialogService : IDialogService
{
    private readonly Localizer _localizer;

    public FileDialogService(Localizer localizer)
    {
        _localizer = localizer;
    }

    public async Task<IReadOnlyList<string>> PickOpenFilesAsync(string title, CancellationToken cancellationToken = default)
    {
        var topLevel = ResolveTopLevel();
        if (topLevel?.StorageProvider is not { CanOpen: true } storage)
        {
            return Array.Empty<string>();
        }

        var options = new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = true,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(_localizer["Picker.MediaAndSubtitle"])
                {
                    Patterns = BatchFileTypes.MediaPatterns.ToList()
                }
            }
        };

        var files = await storage.OpenFilePickerAsync(options).ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested)
        {
            return Array.Empty<string>();
        }

        var paths = new List<string>(files.Count);
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
            {
                paths.Add(path);
            }
        }

        return paths;
    }

    private static TopLevel? ResolveTopLevel()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            return desktop.MainWindow;
        }

        return null;
    }
}