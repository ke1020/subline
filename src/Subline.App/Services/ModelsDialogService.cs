using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Subline.Core;
using Subline.Localization;
using Subline.ViewModels;
using Subline.Views;

namespace Subline.Services;

/// <summary>「添加平台」窗口填好的内容；<see cref="ApiKey"/> 为明文，由调用方加密保存。</summary>
public sealed record ProviderDraft(LlmProviderProfile Profile, string? ApiKey);

/// <summary>模型管理里的添加类对话框（ViewModel 不直接碰 Window）。</summary>
public interface IModelsDialogService
{
    /// <summary>点「添加平台」：用户取消时返回 <c>null</c>。</summary>
    Task<ProviderDraft?> AddProviderAsync();

    /// <summary>点「添加提示词」：用户取消时返回 <c>null</c>。</summary>
    Task<PromptTemplate?> AddPromptAsync(PromptCategory? category = null);
}

public sealed class ModelsDialogService : IModelsDialogService
{
    private readonly Localizer _localizer;

    public ModelsDialogService(Localizer localizer)
    {
        _localizer = localizer;
    }

    public async Task<ProviderDraft?> AddProviderAsync()
    {
        var viewModel = new AddProviderViewModel(_localizer);
        var window = new AddProviderWindow { DataContext = viewModel };

        return await ShowDialogAsync(window).ConfigureAwait(true) ? viewModel.Draft : null;
    }

    public async Task<PromptTemplate?> AddPromptAsync(PromptCategory? category = null)
    {
        var viewModel = new AddPromptViewModel(_localizer, category);
        var window = new AddPromptWindow { DataContext = viewModel };

        return await ShowDialogAsync(window).ConfigureAwait(true) ? viewModel.Draft : null;
    }

    /// <summary>没有主窗口（例如无头环境）时不弹窗，直接按取消处理。</summary>
    private static async Task<bool> ShowDialogAsync(Window window)
    {
        if (Application.Current?.ApplicationLifetime
            is not IClassicDesktopStyleApplicationLifetime { MainWindow: { } owner })
        {
            return false;
        }

        return await window.ShowDialog<bool>(owner).ConfigureAwait(true);
    }
}
