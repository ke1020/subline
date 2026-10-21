---
name: Avalonia 窗口状态与弹窗动效踩坑记录
description: 在 Subline 中实现参数面板伸缩、窗口最大化/最小化/恢复、弹窗入场三类动效时遇到的问题——动画作用在错误层级导致外框不缩放、RenderTransformOrigin 百分号语法、IsVisible 与过渡互斥
type: project
---

# Avalonia 窗口状态与弹窗动效踩坑记录

> 场景：为主窗口新增三类动效——参数面板折叠/展开、窗口最大化/最小化/恢复、任务队列与首选项弹窗的入场与退场。
> 落地文件：`src/Subline.App/App.axaml`、`src/Subline.App/Views/MainWindow.axaml(.cs)`。

## 最终可用的方案

### 1. 参数面板伸缩

外层 `Border.inspector` 绑定 `Width="{Binding InspectorWidth}"`（折叠 44 / 展开 342），样式只加宽度过渡：

```xml
<Style Selector="Border.inspector">
    <Setter Property="Transitions">
        <Transitions>
            <DoubleTransition Property="Width" Duration="0:0:0.22" Easing="CubicEaseOut" />
        </Transitions>
    </Setter>
</Style>
```

rail 与 body 两态**不能用 `IsVisible`**，改为 `Opacity` + `IsHitTestVisible`：

```xml
<StackPanel Classes="insp-rail"
            Opacity="{Binding IsInspectorCollapsed, Converter={StaticResource BoolToOpacity}}"
            IsHitTestVisible="{Binding IsInspectorCollapsed}" />
<Grid Classes="insp-body"
      Opacity="{Binding !IsInspectorCollapsed, Converter={StaticResource BoolToOpacity}}"
      IsHitTestVisible="{Binding !IsInspectorCollapsed}" />
```

`Opacity` 过渡分别 0.16s / 0.2s，比宽度略短，视觉上内容先淡、边框后到位。

### 2. 窗口最大化 / 最小化 / 恢复

动画必须作用在 `Window.Content` 的根 `Border`（带背景与外框），本项目为：

```xml
<Border Name="RootFrame" Classes="root-content" Background="{DynamicResource BgBrush}"
        CornerRadius="12" ClipToBounds="True" RenderTransformOrigin="50%,50%">
```

```xml
<Style Selector="Border.root-content">
    <Setter Property="Transitions">
        <Transitions>
            <DoubleTransition Property="Opacity" Duration="0:0:0.18" Easing="CubicEaseOut" />
            <TransformOperationsTransition Property="RenderTransform" Duration="0:0:0.22" Easing="CubicEaseOut" />
        </Transitions>
    </Setter>
</Style>
```

代码后置：

```csharp
private async Task AnimateWindowStateAsync()
{
    if (WindowState == WindowState.Minimized) return;
    if (this.FindControl<Border>("RootFrame") is not { } frame) return;

    if (frame.Opacity < 0.01)            // 从最小化恢复：兜底复位
    {
        frame.RenderTransform = TransformOperations.Parse("scale(1)");
        frame.Opacity = 1;
        return;
    }

    frame.RenderTransform = TransformOperations.Parse("scale(0.985)");
    frame.Opacity = 0.55;
    await Task.Delay(16);
    frame.RenderTransform = TransformOperations.Parse("scale(1)");
    frame.Opacity = 1;
}
```

最小化先播收缩再延时切状态：

```csharp
private async void Minimize_Click(object? sender, RoutedEventArgs e)
{
    if (_minimizing) return;
    _minimizing = true;
    try
    {
        if (this.FindControl<Border>("RootFrame") is { } frame)
        {
            frame.RenderTransform = TransformOperations.Parse("scale(0.985)");
            frame.Opacity = 0;
            await Task.Delay(110);
        }
        WindowState = WindowState.Minimized;
    }
    finally { _minimizing = false; }
}
```

### 3. 弹窗入场 / 退场

遮罩与外框都用类驱动，不用 `IsVisible`：

```xml
<Grid Grid.RowSpan="3" Classes="overlay" Classes.overlay-visible="{Binding IsQueueOpen}">
    <Border Classes="modal" Classes.modal-visible="{Binding IsQueueOpen}" />
</Grid>
```

```xml
<Style Selector="Border.modal">
    <Setter Property="Opacity" Value="0" />
    <Setter Property="RenderTransform" Value="scale(0.96)" />
    <!-- Transitions: Opacity 0.18s / RenderTransform 0.22s -->
</Style>
<Style Selector="Border.modal.modal-visible">
    <Setter Property="Opacity" Value="1" />
    <Setter Property="RenderTransform" Value="scale(1)" />
</Style>
<Style Selector="Grid.overlay">
    <Setter Property="Opacity" Value="0" />
    <Setter Property="IsHitTestVisible" Value="False" />
</Style>
<Style Selector="Grid.overlay.overlay-visible">
    <Setter Property="Opacity" Value="1" />
    <Setter Property="IsHitTestVisible" Value="True" />
</Style>
```

## 问题记录

### 问题 1：最小化/恢复时只有内容在动，带背景的外框不动

- **症状**：用户反馈「最小化与从最小化恢复窗口时，最外层的框（带背景）没有随动画缩放」，内容区域有轻微收缩但四周边框纹丝不动。
- **根因**：动画样式加在内层 `Grid`（`Name="RootContent"`）上，而背景色、圆角、外框都画在父级 `Border`（`RootFrame`）上。Avalonia 的 `RenderTransform` 只影响元素自身及其子树，父 `Border` 的背景不在变换范围内。
- **解决**：把 `Classes="root-content"`、`RenderTransformOrigin` 与代码里的查找目标统一改到 `RootFrame`（`Border`），样式选择器从 `Grid.root-content` 改为 `Border.root-content`。
- **验证**：最小化后 120ms 抓帧，窗口四边出现透明（PrintWindow 输出 `(0,0,0)`）边缘，证明外框随缩放内缩；恢复 700ms 后画面与恢复前**逐像素一致**。

### 问题 2：缩放从左上角开始，而不是从中心

- **症状**：`RenderTransformOrigin="0.5,0.5"` 时外框只向右下缩小，左侧与顶部没有透明边。
- **根因**：Avalonia 的 `RelativePoint` 解析中，`0.5,0.5` 被视为**绝对坐标**（0.5 像素），等价于左上角；相对坐标必须写百分比。
- **解决**：改为 `RenderTransformOrigin="50%,50%"`。
- **验证**：同一帧下四边（左/上/右/下）同时出现等宽透明边。

### 问题 3：`IsVisible` 与 `Transitions` 互斥

- **症状**：弹窗与参数面板内容「闪现」，没有过渡。
- **根因**：`IsVisible=False` 会把元素移出可视树，属性变化时没有可插值的渲染状态，过渡不会播放。
- **解决**：所有需要过渡的显隐一律改为 `Opacity` + `IsHitTestVisible`（本轮）或 `Classes.xxx-visible`（弹窗/遮罩）。

## 复用步骤清单

1. 需要缩放的必须是**带背景的最外层**元素（本项目 `Border#RootFrame`），不要放在内部内容容器上。
2. `RenderTransformOrigin` 写 `50%,50%`，不要写 `0.5,0.5`。
3. `Transitions` 只加在静止态样式上，可见态用 `.xxx-visible` 类覆盖终值。
4. 需要显隐过渡的元素禁止用 `IsVisible`，用 `Opacity` + `IsHitTestVisible` 或类。
5. 最小化/恢复的兜底：恢复路径先判断 `Opacity < 0.01` 并强制复位，避免动画中断后永久不可见。
6. 验证方式：`PrintWindow` 抓动画中间帧，检查四边是否出现透明边缘、恢复后是否与恢复前逐像素一致；`Opacity` 变化的中间帧整体亮度会低于终帧。