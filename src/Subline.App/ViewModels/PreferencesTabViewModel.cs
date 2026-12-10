using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Subline.ViewModels;

public enum PreferencesTab
{
    /// <summary>通用：文件位置、界面语言，以及原「高级」页的 FFmpeg / 网络 / 调试。</summary>
    General,

    /// <summary>水印：全局水印的开关与样式。</summary>
    Watermark,

    /// <summary>字幕：默认字幕样式。</summary>
    Subtitle,

    /// <summary>引擎：识别与配音引擎及其运行状态。</summary>
    Engines,

    /// <summary>快捷键：键盘与鼠标操作对照表（原 F1 浮层）。</summary>
    Shortcuts,

    /// <summary>关于：版本号、更新检查、外部链接。</summary>
    About,

    /// <summary>捐助：支付宝 / 微信二维码或 Ko-fi 赞助入口。</summary>
    Donation
}

public sealed partial class PreferencesTabViewModel : ObservableObject
{
    private readonly Func<string, string> _localize;

    public PreferencesTabViewModel(PreferencesTab tab, string labelKey,
        Func<string, string> localize, Action<PreferencesTab> select)
    {
        Tab = tab;
        LabelKey = labelKey;
        _localize = localize;
        SelectCommand = new RelayCommand(() => select(Tab));
    }

    public PreferencesTab Tab { get; }

    public string LabelKey { get; }

    public string Label => _localize(LabelKey);

    public bool IsGeneral => Tab == PreferencesTab.General;

    public bool IsWatermark => Tab == PreferencesTab.Watermark;

    public bool IsSubtitle => Tab == PreferencesTab.Subtitle;

    public bool IsEngines => Tab == PreferencesTab.Engines;

    public bool IsShortcuts => Tab == PreferencesTab.Shortcuts;

    public bool IsAbout => Tab == PreferencesTab.About;

    public bool IsDonation => Tab == PreferencesTab.Donation;

    public IRelayCommand SelectCommand { get; }

    [ObservableProperty]
    private bool _isSelected;

    public void NotifyLanguageChanged() => OnPropertyChanged(nameof(Label));
}
