using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media.Transformation;
using Avalonia.Styling;

namespace Subline.Controls;

/// <summary>
/// 无边框窗口「最大化 / 还原」的内容脉冲（U27）。
/// <para>
/// 窗口是 <c>WindowDecorations="None"</c> + <c>TransparencyLevelHint="Transparent"</c> 的顶层窗口，
/// Windows 不给这类窗口做 DWM 的最大化 / 还原动画，几何尺寸是一帧内跳变的。这里给内容补一次
/// 淡入（160ms），让「跳」不至于硬切。
/// </para>
/// <para>
/// 三个坑决定了写法：
/// ① 不能用「先设 scale(0.985)、再在 WindowState 变化回调里设回 scale(1)」——两次赋值落在同一帧，
///    Transition 的起点被立刻覆盖成终点，动画等于不存在（这正是之前看着没有动画的原因）。
/// ② <see cref="Animation"/> 只对登记过 animator 的属性生效（目前只有 double 一类），
///    <c>RenderTransform</c>（<c>TransformOperations</c>）会抛 <c>InvalidOperationException</c>，
///    异常被 async 吞掉后表现为「动画静默不播」——所以脉冲做在 <see cref="Visual.OpacityProperty"/> 上，
///    缩放仍交给样式里的 <c>TransformOperationsTransition</c>（Transition 支持 TransformOperations，
///    Animation 不支持）。
/// </para>
/// </summary>
internal static class WindowChromeAnimation
{
    /// <summary>
    /// 每次播放都新建实例：同一个 <see cref="Animation"/> 对象连续 <c>RunAsync</c> 时，
    /// 第二次会卡在首帧不再推进（实测：最大化 → 还原时 opacity 停在 0.72 回不来）。
    /// 这个对象的构造成本可以忽略。
    /// </summary>
    private static Animation CreatePulseAnimation() => new()
    {
        Duration = TimeSpan.FromMilliseconds(180),
        Easing = new CubicEaseOut(),
        Children =
        {
            new KeyFrame
            {
                Cue = new Cue(0d),
                Setters = { new Setter(Visual.OpacityProperty, 0.72d) },
            },
            new KeyFrame
            {
                Cue = new Cue(1d),
                Setters = { new Setter(Visual.OpacityProperty, 1d) },
            },
        },
    };

    /// <summary>播放一次状态切换脉冲。动画结束后属性回到样式值，无需手动复位。</summary>
    public static void PlayStatePulse(Border frame) => _ = PlayStatePulseAsync(frame);

    /// <summary>把内容缩放 / 透明度恢复到常态（最小化前置动画留下的 scale(0.985) 不能带回来）。</summary>
    public static void Reset(Border frame)
    {
        frame.Opacity = 1;
        frame.RenderTransform = TransformOperations.Parse("scale(1)");
    }

    private static async Task PlayStatePulseAsync(Border frame)
    {
        try
        {
            await CreatePulseAnimation().RunAsync(frame);
        }
        catch (Exception ex)
        {
            // 动画失败不该影响窗口本身，但必须留下痕迹，别再静默。
            Debug.WriteLine($"窗口状态动画失败: {ex}");
        }
    }
}
