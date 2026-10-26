using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Subline.Localization;
using Subline.ViewModels;
using Subline.Views;

namespace Subline.Services;

/// <summary>以独立窗口打开字幕编辑器（ViewModel 不直接碰 Window）。</summary>
public interface ISubtitleEditorService
{
    /// <param name="subtitlePath">要编辑的字幕文件。</param>
    /// <param name="mediaPath">可选：与字幕对应的音视频文件，用于播放对轴。</param>
    void Open(string subtitlePath, string? mediaPath = null);
}

public sealed class SubtitleEditorService : ISubtitleEditorService
{
    private readonly IDialogService _dialogs;
    private readonly Localizer _localizer;
    private readonly ISettingsStore _settings;
    private readonly IAudioPlaybackFactory _audioPlaybackFactory;

    public SubtitleEditorService(
        IDialogService dialogs,
        Localizer localizer,
        ISettingsStore settings,
        IAudioPlaybackFactory audioPlaybackFactory)
    {
        _dialogs = dialogs;
        _localizer = localizer;
        _settings = settings;
        _audioPlaybackFactory = audioPlaybackFactory;
    }

    public void Open(string subtitlePath, string? mediaPath = null)
    {
        var viewModel = new SubtitleEditorViewModel(_dialogs, _localizer, _settings, _audioPlaybackFactory);
        var window = new SubtitleEditorWindow { DataContext = viewModel };

        if (Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime
            { MainWindow: { } owner })
        {
            window.Show(owner);
        }
        else
        {
            window.Show();
        }

        _ = InitializeAsync(viewModel, subtitlePath, mediaPath);
    }

    private static async Task InitializeAsync(
        SubtitleEditorViewModel viewModel,
        string subtitlePath,
        string? mediaPath)
    {
        await viewModel.LoadAsync(subtitlePath).ConfigureAwait(true);

        if (!string.IsNullOrWhiteSpace(mediaPath))
        {
            await viewModel.LoadMediaAsync(mediaPath).ConfigureAwait(true);
        }
    }
}
