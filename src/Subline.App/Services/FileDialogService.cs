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

    public async Task<string?> PickExecutableAsync(string title, CancellationToken cancellationToken = default)
    {
        var topLevel = ResolveTopLevel();
        if (topLevel?.StorageProvider is not { CanOpen: true } storage)
        {
            return null;
        }

        var patterns = OperatingSystem.IsWindows() ? new List<string> { "*.exe" } : new List<string> { "*" };
        var options = new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(_localizer["Picker.Executable"])
                {
                    Patterns = patterns
                }
            }
        };

        var files = await storage.OpenFilePickerAsync(options).ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested || files.Count == 0)
        {
            return null;
        }

        return files[0].TryGetLocalPath();
    }

    public async Task<string?> PickMediaAsync(string title, CancellationToken cancellationToken = default)
    {
        var topLevel = ResolveTopLevel();
        if (topLevel?.StorageProvider is not { CanOpen: true } storage)
        {
            return null;
        }

        var options = new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(_localizer["Picker.MediaFiles"])
                {
                    Patterns = BatchFileTypes.AudioVideoPatterns.ToList()
                }
            }
        };

        var files = await storage.OpenFilePickerAsync(options).ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested || files.Count == 0)
        {
            return null;
        }

        return files[0].TryGetLocalPath();
    }

    public async Task<string?> PickImageAsync(string title, CancellationToken cancellationToken = default)
    {
        var topLevel = ResolveTopLevel();
        if (topLevel?.StorageProvider is not { CanOpen: true } storage)
        {
            return null;
        }

        var options = new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(_localizer["Picker.ImageFiles"])
                {
                    Patterns = new List<string> { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp" }
                }
            }
        };

        var files = await storage.OpenFilePickerAsync(options).ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested || files.Count == 0)
        {
            return null;
        }

        return files[0].TryGetLocalPath();
    }

    public async Task<string?> PickSubtitleAsync(string title, CancellationToken cancellationToken = default)
    {
        var topLevel = ResolveTopLevel();
        if (topLevel?.StorageProvider is not { CanOpen: true } storage)
        {
            return null;
        }

        var options = new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = new[]
            {
                new FilePickerFileType(_localizer["Picker.SubtitleFiles"])
                {
                    Patterns = new List<string> { "*.srt", "*.ass", "*.ssa", "*.vtt" }
                }
            }
        };

        var files = await storage.OpenFilePickerAsync(options).ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested || files.Count == 0)
        {
            return null;
        }

        return files[0].TryGetLocalPath();
    }

    public async Task<string?> PickSaveFileAsync(
        string title,
        string suggestedFileName,
        CancellationToken cancellationToken = default)
    {
        var topLevel = ResolveTopLevel();
        if (topLevel?.StorageProvider is not { CanSave: true } storage)
        {
            return null;
        }

        var extension = Path.GetExtension(suggestedFileName).TrimStart('.');
        var options = new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            DefaultExtension = string.IsNullOrEmpty(extension) ? "srt" : extension,
            ShowOverwritePrompt = true,
            FileTypeChoices = new[]
            {
                new FilePickerFileType(_localizer["Picker.SubtitleSrt"])
                {
                    Patterns = new List<string> { "*.srt" }
                },
                new FilePickerFileType(_localizer["Picker.SubtitleAss"])
                {
                    Patterns = new List<string> { "*.ass", "*.ssa" }
                },
                new FilePickerFileType(_localizer["Picker.SubtitleVtt"])
                {
                    Patterns = new List<string> { "*.vtt" }
                }
            }
        };

        var file = await storage.SaveFilePickerAsync(options).ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested || file is null)
        {
            return null;
        }

        return file.TryGetLocalPath();
    }


    public async Task<string?> PickPackageAsync(string title, CancellationToken cancellationToken = default)
        => await PickPackageFileAsync(title, "Picker.Package", cancellationToken).ConfigureAwait(true);

    public async Task<string?> SaveModelPackageAsync(string title, string suggestedFileName,
        CancellationToken cancellationToken = default)
        => await SaveZipAsync(title, suggestedFileName, "Picker.ModelPackage", cancellationToken)
            .ConfigureAwait(true);


    public async Task<string?> SaveEnginePackageAsync(string title, string suggestedFileName,
        CancellationToken cancellationToken = default)
        => await SaveZipAsync(title, suggestedFileName, "Picker.EnginePackage", cancellationToken)
            .ConfigureAwait(true);

    private async Task<string?> PickPackageFileAsync(string title, string labelKey,
        CancellationToken cancellationToken)
    {
        var topLevel = ResolveTopLevel();
        if (topLevel?.StorageProvider is not { CanOpen: true } storage)
        {
            return null;
        }

        var options = new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter = new[] { PackageFileType(labelKey) }
        };

        var files = await storage.OpenFilePickerAsync(options).ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested || files.Count == 0)
        {
            return null;
        }

        return files[0].TryGetLocalPath();
    }

    private async Task<string?> SaveZipAsync(string title, string suggestedFileName, string labelKey,
        CancellationToken cancellationToken)
    {
        var topLevel = ResolveTopLevel();
        if (topLevel?.StorageProvider is not { CanSave: true } storage)
        {
            return null;
        }

        var options = new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            DefaultExtension = ModelPackageService.PackageExtension.TrimStart('.'),
            ShowOverwritePrompt = true,
            FileTypeChoices = new[] { ZipFileType(labelKey) }
        };

        var file = await storage.SaveFilePickerAsync(options).ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested || file is null)
        {
            return null;
        }

        return file.TryGetLocalPath();
    }

    /// <summary>过滤器同时给 Patterns / MimeTypes / UTI，macOS 与 GTK 端口才不会把 zip 过滤掉。</summary>
    private FilePickerFileType ZipFileType(string labelKey) => new(_localizer[labelKey])
    {
        Patterns = new List<string> { "*.zip" },
        MimeTypes = new List<string> { "application/zip" },
        AppleUniformTypeIdentifiers = new List<string> { "public.zip-archive" }
    };

    /// <summary>离线包既可以是应用导出的 zip，也可以是官方发布包（zip / tar.gz）。</summary>
    private FilePickerFileType PackageFileType(string labelKey) => new(_localizer[labelKey])
    {
        Patterns = new List<string> { "*.zip", "*.tar.gz", "*.tgz" },
        MimeTypes = new List<string>
        {
            "application/zip", "application/gzip", "application/x-gzip", "application/x-tar"
        },
        AppleUniformTypeIdentifiers = new List<string>
        {
            "public.zip-archive", "org.gnu.gnu-zip-tar-archive", "public.tar-archive"
        }
    };

    public async Task<string?> PickFolderAsync(string title, CancellationToken cancellationToken = default)
    {
        var topLevel = ResolveTopLevel();
        if (topLevel?.StorageProvider is not { CanPickFolder: true } storage)
        {
            return null;
        }

        var options = new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        };

        var folders = await storage.OpenFolderPickerAsync(options).ConfigureAwait(true);
        if (cancellationToken.IsCancellationRequested || folders.Count == 0)
        {
            return null;
        }

        return folders[0].TryGetLocalPath();
    }

    private static TopLevel? ResolveTopLevel()
    {
        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            // 对话框附着到当前活动窗口（字幕编辑器等独立窗口），没有活动窗口时退回主窗口。
            return desktop.Windows.FirstOrDefault(window => window.IsActive) ?? desktop.MainWindow;
        }

        return null;
    }
}