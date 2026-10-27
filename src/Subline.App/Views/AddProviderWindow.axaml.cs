using System;
using Avalonia.Input;
using Subline.ViewModels;

namespace Subline.Views;

/// <summary>「添加平台」窗口：ViewModel 只发关闭请求，由这里决定对话框结果。</summary>
public partial class AddProviderWindow : AnimatedDialogWindow
{
    private AddProviderViewModel? _viewModel;

    public AddProviderWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.CloseRequested -= OnCloseRequested;
        }

        _viewModel = DataContext as AddProviderViewModel;

        if (_viewModel is not null)
        {
            _viewModel.CloseRequested += OnCloseRequested;
        }

        base.OnDataContextChanged(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (_viewModel is not null)
        {
            _viewModel.CloseRequested -= OnCloseRequested;
            _viewModel = null;
        }

        base.OnClosed(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            _ = CloseAnimatedAsync(false);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    private void OnCloseRequested(object? sender, bool confirmed) => _ = CloseAnimatedAsync(confirmed);
}
