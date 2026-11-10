using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Subline.ViewModels;

/// <summary>提示级别：决定 toast 的底色 / 色条 / 状态点，以及是否允许自动消失。</summary>
public enum ToastLevel
{
    /// <summary>操作成功（绿）。</summary>
    Success,

    /// <summary>中性信息（蓝）。</summary>
    Info,

    /// <summary>警告、空操作（黄）。</summary>
    Warn,

    /// <summary>失败（红），常驻并带动作。</summary>
    Error
}

/// <summary>
/// 一条应用内提示（U6 / U7）。
/// <see cref="ToastLevel.Error"/> 常驻并带动作（重试 / 打开日志），其余级别到时自动消失；
/// 同文案同级别重复出现时由 <see cref="Count"/> 合并计数，而不是互相覆盖。
/// 颜色不在这里硬编码：View 用条件类引用主题令牌，切换深浅主题时自动跟随。
/// </summary>
public sealed partial class ToastViewModel : ObservableObject
{
    private readonly Action<ToastViewModel>? _onDismissed;

    public ToastViewModel(string message, ToastLevel level, bool persistent, string? detail = null,
        Action<ToastViewModel>? onDismissed = null)
    {
        Message = message;
        Level = level;
        IsPersistent = persistent;
        Detail = detail;
        _onDismissed = onDismissed;
    }

    /// <summary>一句话说明（用户可读），不含原始异常。</summary>
    public string Message { get; }

    /// <summary>补充细节（原始异常信息、退出码等），以次要字号展示。</summary>
    public string? Detail { get; }

    public bool HasDetail => !string.IsNullOrEmpty(Detail);

    public ToastLevel Level { get; }

    /// <summary>常驻提示：只能由用户关闭或执行动作，不会自动消失。</summary>
    public bool IsPersistent { get; }

    public bool IsSuccess => Level == ToastLevel.Success;

    public bool IsInfo => Level == ToastLevel.Info;

    public bool IsWarn => Level == ToastLevel.Warn;

    public bool IsError => Level == ToastLevel.Error;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayMessage))]
    [NotifyPropertyChangedFor(nameof(IsCountVisible))]
    private int _count = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrimaryAction))]
    private string? _primaryActionText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPrimaryAction))]
    private IRelayCommand? _primaryActionCommand;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSecondaryAction))]
    private string? _secondaryActionText;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSecondaryAction))]
    private IRelayCommand? _secondaryActionCommand;

    public bool HasPrimaryAction => PrimaryActionCommand is not null && !string.IsNullOrEmpty(PrimaryActionText);

    public bool HasSecondaryAction => SecondaryActionCommand is not null && !string.IsNullOrEmpty(SecondaryActionText);

    public bool IsCountVisible => Count > 1;

    public string DisplayMessage => Count > 1 ? $"{Message} ×{Count}" : Message;

    [RelayCommand]
    private void Dismiss() => _onDismissed?.Invoke(this);
}
