using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Platform;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Subline.Ai;
using Subline.Core;
using Subline.Localization;
using Subline.Media;
using Subline.Services;
using Subline.ViewModels;
using Subline.Views;

namespace Subline;

public partial class App : Application
{
    private ServiceProvider? _provider;
    private TrayIcon? _tray;

    /// <summary>
    /// 真正退出应用的标志：关闭窗口默认只是收进托盘，只有走托盘菜单「退出」才会置位，
    /// 置位后 <see cref="MainWindow"/> 不再拦截关闭。
    /// </summary>
    public static bool IsExiting { get; private set; }

    /// <summary>
    /// 窗口 / 任务栏图标（源图 `.res/logo.深色科技.no-bg.svg`，构建产物 `Assets/app.png`）。
    /// 带底色的版本只用于 exe（`Assets/app.ico`），托盘用无底色的 `Assets/tray.ico`。
    /// </summary>
    public static WindowIcon? AppIcon { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        // 应用组件只允许装在本应用目录：旧版落在用户数据目录的引擎 / ffmpeg 先搬回来，
        // 必须早于任何服务（EngineCatalog / FFmpegLocator）解析路径。
        AppPaths.MigrateLegacyTools();

        var services = new ServiceCollection();

        services.AddSingleton<IUiDispatcher, AvaloniaUiDispatcher>();
        services.AddSingleton<IDialogService, FileDialogService>();
        services.AddSingleton<IShellService, ShellService>();

        // 发行版本配置（subline.cn.json / subline.intl.json）决定能否在线下载、镜像前缀与默认语言。
        var edition = new EditionService();
        services.AddSingleton<IEditionService>(edition);

        var settings = new JsonSettingsStore();
        services.AddSingleton<ISettingsStore>(settings);

        // 主题要在建窗口之前落到 Application 上，否则首帧会先按 App.axaml 的默认深色画一遍再闪一下。
        AppThemes.Apply(AppThemes.Parse(settings.Current.Theme));

        services.AddSublineMedia(options =>
        {
            options.FfmpegPath = settings.Current.FfmpegPath;
            options.FfprobePath = settings.Current.FfprobePath;
        });
        services.AddSublineAi(configureNetwork: options =>
        {
            options.ProxyEnabled = settings.Current.ProxyEnabled;
            options.ProxyUrl = settings.Current.ProxyUrl;
            options.GitHubMirrorPrefix = edition.GitHubMirrorPrefix;

        }, configureModels: options =>
        {
            options.ModelsRoot = settings.Current.ModelsRoot;
        });

        // 密钥存储按平台选择：Windows 用 DPAPI，macOS / Linux 用 AES-GCM 文件（DPAPI 在那两个平台不存在）。
        services.AddSingleton<ISecretStore>(SecretStores.CreateDefault());
        services.AddSingleton<ILlmProfileStore, SettingsLlmProfileStore>();
        services.AddSingleton<IPromptLibraryStore, PromptLibraryStore>();

        services.AddSingleton<Localizer>();

        services.AddSingleton<IUpdateChecker, GiteeUpdateChecker>();
        services.AddSingleton<IModelPackageService, ModelPackageService>();
        services.AddSingleton<IEnginePackageService, EnginePackageService>();
        services.AddSingleton<IPackageImportService, PackageImportService>();
        // 导入服务带可选目录参数（单测注入临时目录），这里显式走默认托管目录。
        services.AddSingleton<IFfmpegImportService>(_ => new FfmpegImportService());
        services.AddSingleton<MainViewModel>();
        services.AddSingleton<MainWindow>();

        _provider = services.BuildServiceProvider();

        var localizer = _provider.GetRequiredService<Localizer>();
        localizer.Initialize(Resources);

        AppIcon = LoadIcon("avares://Subline/Assets/app.png");

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = _provider.GetRequiredService<MainWindow>();
            window.DataContext = _provider.GetRequiredService<MainViewModel>();
            window.Icon = AppIcon;

            desktop.MainWindow = window;

            SetupTray(window, localizer);

            // 再启动一次 exe 时，第二个实例只发一条通知就退出（见 Services/SingleInstance）：
            // 这里把窗口从托盘 / 最小化状态叫回前台，行为与点托盘图标一致。
            SingleInstance.ActivationRequested += () => Dispatcher.UIThread.Post(() =>
            {
                if (!IsExiting)
                {
                    window.ShowFromTray();
                }
            });

            // 关闭主窗口只收进托盘，进程需要继续跑（队列可能还在处理），因此退出必须显式触发；
            // 托盘不可用时退回「关闭主窗口即退出」，避免留下无窗口的孤儿进程。
            desktop.ShutdownMode = window.TrayAvailable
                ? ShutdownMode.OnExplicitShutdown
                : ShutdownMode.OnMainWindowClose;

            // 系统注销/关机时放行关闭，避免被托盘逻辑拦成「取消关闭」。
            desktop.ShutdownRequested += (_, _) => IsExiting = true;

            // 释放单例资源（含常驻的 TTS server 进程），避免退出后残留子进程。
            desktop.Exit += (_, _) =>
            {
                if (_tray is not null)
                {
                    _tray.IsVisible = false;
                    _tray.Dispose();
                    _tray = null;
                }

                _provider?.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>退出应用：托盘菜单「退出」与系统会话结束时调用。</summary>
    public static void ExitApplication()
    {
        IsExiting = true;

        if (Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.Shutdown();
        }
    }

    /// <summary>
    /// 建立系统托盘图标：单击/双击还原主窗口，右键菜单提供「显示主窗口」与「退出」。
    /// 托盘不可用（如无桌面环境）时保持关闭按钮退出应用的原有行为。
    /// </summary>
    private void SetupTray(MainWindow window, Localizer localizer)
    {
        // 托盘图标目前只有 Windows 版 ICO 资源：Linux 的 AppIndicator / macOS 的菜单栏都要求
        // 平台格式（PNG / template image），拿 ICO 建出来的图标往往不可见，用户会遇到
        // 「点关闭窗口消失、又找不到托盘」的窘境。没有对应资源之前，非 Windows 直接不建托盘，
        // 关闭按钮保持「真正退出」的语义。
        if (!OperatingSystem.IsWindows())
        {
            Debug.WriteLine("托盘：当前平台暂无可用图标资源，已跳过（关闭窗口即退出）。");
            window.TrayAvailable = false;
            return;
        }

        try
        {
            var showItem = new NativeMenuItem(localizer.Get("Tray.Show"));
            showItem.Click += (_, _) => window.ShowFromTray();

            var exitItem = new NativeMenuItem(localizer.Get("Tray.Exit"));
            exitItem.Click += (_, _) => ExitApplication();

            var menu = new NativeMenu();
            menu.Items.Add(showItem);
            menu.Items.Add(new NativeMenuItemSeparator());
            menu.Items.Add(exitItem);

            _tray = new TrayIcon
            {
                // 托盘用无底色版：通知区域多为深色，带底色的方块会与任务栏糊在一起。
                Icon = LoadIcon("avares://Subline/Assets/tray.ico"),
                ToolTipText = localizer.Get("Tray.Tooltip"),
                Menu = menu,
                IsVisible = true
            };
            _tray.Clicked += (_, _) => window.ShowFromTray();

            TrayIcon.SetIcons(this, new TrayIcons { _tray });

            localizer.LanguageChanged += (_, _) =>
            {
                showItem.Header = localizer.Get("Tray.Show");
                exitItem.Header = localizer.Get("Tray.Exit");

                if (_tray is not null)
                {
                    _tray.ToolTipText = localizer.Get("Tray.Tooltip");
                }
            };
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"托盘图标初始化失败，关闭窗口将直接退出: {ex}");
            window.TrayAvailable = false;
        }
    }

    private static WindowIcon? LoadIcon(string uri)
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri(uri));
            return new WindowIcon(stream);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"图标加载失败（{uri}）: {ex}");
            return null;
        }
    }
}
