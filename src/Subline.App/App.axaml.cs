using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using Subline.Ai;
using Subline.Localization;
using Subline.Media;
using Subline.Services;
using Subline.ViewModels;
using Subline.Views;

namespace Subline;

public partial class App : Application
{
    private ServiceProvider? _provider;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var services = new ServiceCollection();

        services.AddSingleton<IUiDispatcher, AvaloniaUiDispatcher>();
        services.AddSingleton<IDialogService, FileDialogService>();

        var settings = new JsonSettingsStore();
        services.AddSingleton<ISettingsStore>(settings);

        services.AddSublineMedia(options =>
        {
            options.FfmpegPath = settings.Current.FfmpegPath;
            options.FfprobePath = settings.Current.FfprobePath;
        });
        services.AddSublineAi(configureNetwork: options =>
        {
            options.ProxyEnabled = settings.Current.ProxyEnabled;
            options.ProxyUrl = settings.Current.ProxyUrl;
        }, configurePunctuation: options =>
        {
            options.ModelPath = settings.Current.PunctuationModelPath;
            options.WriteToText = settings.Current.PunctuationWriteToText;
        }, configureModels: options =>
        {
            options.ModelsRoot = settings.Current.ModelsRoot;
        });

        services.AddSingleton<ISecretStore>(new DpapiSecretStore());
        services.AddSingleton<ILlmProfileStore, SettingsLlmProfileStore>();

        services.AddSingleton<Localizer>();
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();

        _provider = services.BuildServiceProvider();

        _provider.GetRequiredService<Localizer>().Initialize(Resources);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = _provider.GetRequiredService<MainWindow>();
            window.DataContext = _provider.GetRequiredService<MainViewModel>();

            desktop.MainWindow = window;
        }

        base.OnFrameworkInitializationCompleted();
    }
}