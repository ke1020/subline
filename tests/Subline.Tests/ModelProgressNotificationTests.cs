using Subline.Ai.Models;
using Subline.Core;
using Subline.Localization;
using Subline.Services;
using Subline.ViewModels;
using Xunit;

namespace Subline.Tests;

/// <summary>
/// 回归：模型卡片上的「已传 / 总共」与速度文案依赖 ProgressText 的派生通知。
/// 之前 <c>ReceivedBytes</c> / <c>TotalBytes</c> 只标了 [ObservableProperty]，
/// 结果百分比在涨、字节数一直停在启动时的「0 B / 0 B」。
/// </summary>
public sealed class ModelProgressNotificationTests
{
    [Fact]
    public void Progress_text_tracks_received_and_total_bytes()
    {
        var descriptor = ModelCatalog.Find("ming-3.0-tts-0.5b-q8_0");
        Assert.NotNull(descriptor);

        var model = new LocalModelViewModel(descriptor!, new FakeInstaller(),
            new Localizer(new FakeSettingsStore()), new FakeDispatcher(), (_, _) => { }, () => { },
            _ => Task.CompletedTask, allowDownload: true);

        var raised = new List<string?>();
        model.PropertyChanged += (_, args) => raised.Add(args.PropertyName);

        model.ReceivedBytes = 900L * 1024 * 1024;
        Assert.Contains(nameof(LocalModelViewModel.ProgressText), raised);

        raised.Clear();
        model.TotalBytes = 1742280896;
        Assert.Contains(nameof(LocalModelViewModel.ProgressText), raised);

        raised.Clear();
        model.BytesPerSecond = 5 * 1024 * 1024;
        Assert.Contains(nameof(LocalModelViewModel.ProgressText), raised);
    }

    private sealed class FakeDispatcher : IUiDispatcher
    {
        public void Post(Action action) => action();
    }

    private sealed class FakeSettingsStore : ISettingsStore
    {
        public AppSettings Current { get; } = new();

        public string SettingsFilePath => string.Empty;

        public void Save()
        {
        }
    }

    private sealed class FakeInstaller : IModelInstaller
    {
        public string ModelsRoot => string.Empty;

        public bool IsInstalled(ModelDescriptor model) => false;

        public string GetModelPath(ModelDescriptor model) => string.Empty;

        public long GetInstalledSize() => 0;

        public Task InstallAsync(ModelDescriptor model, IProgress<ModelInstallProgress>? progress,
            CancellationToken cancellationToken) => Task.CompletedTask;

        public Task DeleteAsync(ModelDescriptor model, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }
}
