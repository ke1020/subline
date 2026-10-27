using System;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media.Transformation;
using Avalonia.Threading;

namespace Subline.Views;

/// <summary>
/// 无边框对话框基类：进窗时淡入 + 轻微放大，关闭前先淡出收缩再真正关闭。
/// 动画作用在窗口内容根 <c>RootFrame</c> 上，时长与主界面 / 首选项弹窗保持一致
/// （过渡定义在 App.axaml 的 <c>Border.root-content</c> 样式里）。
/// </summary>
public abstract class AnimatedDialogWindow : Window
{
    /// <summary>收起动画的等待时间，略短于过渡时长，避免关窗时等待感明显。</summary>
    private static readonly TimeSpan CloseAnimationDelay = TimeSpan.FromMilliseconds(170);

    /// <summary>
    /// 开窗动画的启动延迟：等窗口把初始帧（透明 + 0.96 缩放）真的画出来再切终态，
    /// 否则属性在首帧渲染前就被改掉，过渡不会播放。
    /// </summary>
    private static readonly TimeSpan OpenAnimationDelay = TimeSpan.FromMilliseconds(20);

    private bool _closing;

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (Content is not Control frame)
        {
            return;
        }

        DispatcherTimer.RunOnce(() =>
        {
            frame.Opacity = 1;
            frame.RenderTransform = TransformOperations.Parse("scale(1)");
        }, OpenAnimationDelay, DispatcherPriority.Background);
    }

    /// <summary>播放收起动画后关闭窗口，<paramref name="confirmed"/> 原样作为对话框结果。</summary>
    protected async Task CloseAnimatedAsync(bool confirmed)
    {
        if (_closing)
        {
            return;
        }

        _closing = true;

        if (Content is Control frame)
        {
            frame.Opacity = 0;
            frame.RenderTransform = TransformOperations.Parse("scale(0.97)");
            await Task.Delay(CloseAnimationDelay);
        }

        Close(confirmed);
    }
}
