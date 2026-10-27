using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Subline.ViewModels;

/// <summary>提示级别：决定状态点颜色，以及是否允许自动消失。</summary>
public enum ToastLevel
{
    Info,
    Warn,
    Error
}

/// <summary>
/// 一条应用内提示（U6 / U7）。
/// <see cref="ToastLevel.Error"/> 常驻并带动作（重试 / 打开日志），Info 到时自动消失；
/// 同文案同级别重复出现时由 <see cref="Count"/> 合并计数，而不是互相覆盖。
/// </summary>
public sealed partial class ToastViewModel : ObservableObject
{
    private static readonly IBrush ErrorAccent = Brush("#FF6B6B");
    private static readonly IBrush WarnAccent = Brush("#F5B942");
    private static readonly IBrush InfoAccent = Brush("#5B8CFF");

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

    public IBrush AccentBrush => Level switch
    {
        ToastLevel.Error => ErrorAccent,
        ToastLevel.Warn => WarnAccent,
        _ => InfoAccent
    };

    [RelayCommand]
    private void Dismiss() => _onDismissed?.Invoke(this);

    private static IBrush Brush(string hex) => new SolidColorBrush(Color.Parse(hex));
}
