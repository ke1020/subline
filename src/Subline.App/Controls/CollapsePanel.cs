using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Threading;

namespace Subline.Controls;

/// <summary>
/// 可折叠容器（U28）：展开 / 收起时对内容做真实的高度动画。
/// <para>
/// 之前检查器的参数分组直接用 <c>IsVisible</c> 绑定 <c>IsExpanded</c>：折叠时整块内容被摘出可视树，
/// 高度一帧内消失，没有任何过渡可播；卡片下方的分组会「跳」上来。高度是布局值，
/// <c>Transition</c> 只能作用于可插值的属性且要先有个稳定起点，所以这里改为逐帧写入
/// <see cref="Layoutable.HeightProperty"/>（0 ↔ 内容自然高度，CubicEaseOut，200ms）。
/// </para>
/// <para>
/// 三个要点：
/// ① 收起时保持 <c>IsVisible=true</c> 播完动画再隐藏，否则动画和内容一起消失；
/// ② 展开时刚由隐藏转可见的控件还没被布局（<c>Bounds.Width == 0</c>），要先等一帧再量内容高度；
/// ③ 动画期间必须 <c>ClipToBounds=true</c>，否则内容会溢出到卡片外。
/// </para>
/// </summary>
public class CollapsePanel : Decorator
{
    public static readonly StyledProperty<bool> IsOpenProperty =
        AvaloniaProperty.Register<CollapsePanel, bool>(nameof(IsOpen), defaultValue: true);

    private const double DurationMs = 200;

    /// <summary>每次开合递增；旧动画发现 token 变化就立刻退出，避免快速连点时两段动画互相拉扯。</summary>
    private int _animationToken;

    private bool _initialized;

    public bool IsOpen
    {
        get => GetValue(IsOpenProperty);
        set => SetValue(IsOpenProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        if (_initialized)
        {
            return;
        }

        _initialized = true;
        ApplyImmediate(IsOpen);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property != IsOpenProperty)
        {
            return;
        }

        var open = change.GetNewValue<bool>();

        if (!_initialized || VisualRoot is null)
        {
            ApplyImmediate(open);
            return;
        }

        _ = AnimateAsync(open);
    }

    /// <summary>不做动画，直接落到终态（首次挂载、模板重建时用）。</summary>
    private void ApplyImmediate(bool open)
    {
        _animationToken++;
        Height = double.NaN;
        ClipToBounds = false;
        IsVisible = open;
        IsHitTestVisible = open;
    }

    private async Task AnimateAsync(bool open)
    {
        var token = ++_animationToken;

        try
        {
            if (open)
            {
                await OpenAsync(token);
            }
            else
            {
                await CloseAsync(token);
            }
        }
        catch (Exception ex)
        {
            // 动画失败不能吃掉内容：直接落终态，但必须留痕。
            Debug.WriteLine($"参数分组高度动画失败: {ex}");

            if (token == _animationToken)
            {
                ApplyImmediate(open);
            }
        }
    }

    private async Task OpenAsync(int token)
    {
        // 先以 0 高度显示，等布局跑完（宽度确定）再量内容高度。
        ClipToBounds = true;
        IsVisible = true;
        IsHitTestVisible = true;
        Height = 0;

        if (Bounds.Width <= 0)
        {
            await WaitForLayoutAsync();

            if (token != _animationToken)
            {
                return;
            }
        }

        var target = MeasureContentHeight();
        if (target <= 0.5)
        {
            ApplyImmediate(true);
            return;
        }

        await AnimateHeightAsync(token, 0, target);

        if (token != _animationToken)
        {
            return;
        }

        Height = double.NaN;
        ClipToBounds = false;
    }

    private async Task CloseAsync(int token)
    {
        var from = Bounds.Height;
        if (from <= 0.5 && Height is { } explicitHeight && !double.IsNaN(explicitHeight))
        {
            from = explicitHeight;
        }

        if (from <= 0.5)
        {
            ApplyImmediate(false);
            return;
        }

        ClipToBounds = true;
        IsHitTestVisible = false;
        Height = from;

        await AnimateHeightAsync(token, from, 0);

        if (token != _animationToken)
        {
            return;
        }

        Height = double.NaN;
        ClipToBounds = false;
        IsVisible = false;
    }

    private async Task AnimateHeightAsync(int token, double from, double to)
    {
        var stopwatch = Stopwatch.StartNew();

        while (true)
        {
            if (token != _animationToken)
            {
                return;
            }

            var progress = stopwatch.Elapsed.TotalMilliseconds / DurationMs;
            if (progress >= 1)
            {
                break;
            }

            // CubicEaseOut：起步快、收尾稳，与其它面板过渡的手感一致。
            var eased = 1 - Math.Pow(1 - progress, 3);
            Height = from + ((to - from) * eased);

            await Task.Delay(16);
        }

        if (token == _animationToken)
        {
            Height = to;
        }
    }

    private double MeasureContentHeight()
    {
        if (Child is not Control child)
        {
            return 0;
        }

        var width = Bounds.Width;
        if (width <= 0 && Parent is Layoutable parent)
        {
            width = parent.Bounds.Width;
        }

        if (width <= 0)
        {
            return 0;
        }

        // 高度给无限大才能量到「展开后应有」的自然高度。
        child.Measure(new Size(width, double.PositiveInfinity));
        return child.DesiredSize.Height;
    }

    /// <summary>等一次渲染 / 布局：刚转可见的控件要等这一轮过去才有有效宽度。</summary>
    private static async Task WaitForLayoutAsync()
        => await Dispatcher.UIThread.InvokeAsync(static () => { }, DispatcherPriority.Background);
}
