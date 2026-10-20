---
name: Fluent 图标库接入（内置路径资源）踩坑记录
description: Subline 统一改用 Fluent System Icons 过程中遇到的 8 类问题——StreamGeometry 内容属性、CDN 404、沙箱网络、TryFindResource、Button 多内容、sed 静默失败、VM 残留字符图标、并行编辑冲突——及对应解决方案
type: project
---

# Fluent 图标库接入（内置路径资源）踩坑记录

> 场景：把 Subline 全项目 Unicode 符号图标（`▣ ▦ ♪ ≡ ◈ ✕ ＋ → ↑ ↓ ‹ › ⇄`）统一替换为 Fluent System Icons。
> 方案：不引 NuGet 图标包、不运行时加载 SVG，而是把官方 SVG 的 `d` 路径内置成资源字典，XAML 用 `PathIcon` 渲染。
> 落地文件：`src/Subline.App/Styles/Icons.axaml`（18 个 `Icon.*` 资源）、`src/Subline.App/Converters/BatchFileIconConverter.cs`、`AGENTS.md` §11.1。

## 最终可用的方案

1. 从 npm CDN 逐个拉取官方 SVG（`@fluentui/svg-icons`，MIT）。
2. 提取 `<path d="..." />` 的 `d` 值。
3. 写入 `src/Subline.App/Styles/Icons.axaml`：

```xml
<PathGeometry x:Key="Icon.Add" FillRule="NonZero" Figures="M8 2C8.27614 ... Z" />
```

4. `App.axaml` 合并资源字典，并注册类型图标转换器：

```xml
<Application.Resources>
    <ResourceDictionary>
        <ResourceDictionary.MergedDictionaries>
            <ResourceInclude Source="avares://Subline/Styles/Icons.axaml" />
        </ResourceDictionary.MergedDictionaries>
        <conv:BatchFileIconConverter x:Key="FileTypeIcon" />
    </ResourceDictionary>
</Application.Resources>
```

5. 使用：`<PathIcon Data="{StaticResource Icon.Add}" Width="12" Height="12" />`，颜色由 `Foreground` 继承。

---

## 问题 1：StreamGeometry 不能写成元素文本

**症状**

```
Avalonia error AVLN2000: No Content property or any Add methods found
for type Avalonia.Base:Avalonia.Media.StreamGeometry Line 20, position 60.
```

一次性报出 22 处同类错误，构建失败。

**根因**

`StreamGeometry` 没有可赋值的内容属性，也不支持把字符串直接当子内容；XAML 编译器不会对元素文本自动套用类型转换器。

**解决**

全部改为 `PathGeometry` 的属性写法（`Figures` 是该属性的字符串转换入口）：

```xml
<PathGeometry x:Key="Icon.Add" FillRule="NonZero" Figures="M8 2C8.27614 ..." />
```

同级保留 `FillRule="NonZero"`，避免多子路径（如 `Icon.Audio` 的音符+符头）出现镂空异常。

**验证**：`dotnet build` 0 警告 0 错误，且图标在截图中正常成形。

---

## 问题 2：raw.githubusercontent 大量 404，并生成 14 字节假 SVG

**症状**

按 `assets/{IconName}/SVG/ic_fluent_{snake}_{size}_{variant}.svg` 推导路径下载时，`ArrowUp`、`ArrowRight`、`ArrowSwap`、`ChevronLeft/Right`、`SquareMultiple`、`AppsList` 等持续 404；用 `Invoke-WebRequest` 还会把 "404: Not Found" 写成 14 字节文件，看起来"下载成功"。

**根因**

Fluent 仓库的图标目录名、文件编号与变体不能由语义名反推（不同图标族的尺寸编号不一致），推测路径必然踩空。

**解决**

只用 npm CDN 的扁平路径：

```bash
curl -sSL -o .tmp/icons/add_16_regular.svg \
  "https://cdn.jsdelivr.net/npm/@fluentui/svg-icons@latest/icons/add_16_regular.svg"
```

下载后必须校验：文件大小 > 200 B 且内容含 `<svg`，否则视为失败并重下。

**验证**：22 个图标全部取得合法 `<path d="...">`，无 14 字节文件残留。

---

## 问题 3：沙箱网络限制导致批量下载失败

**症状**

`WebClient.DownloadFile`、`curl --parallel`、`api.github.com`（列目录）、`registry.npmjs.org`、`data.jsdelivr.com` 全部返回 "Sandbox Network Error: hit restricted"，并行下载时部分请求被直接掐断。

**根因**

运行环境只放行少量域名，且对并发请求敏感。

**解决**

- 域名限定：`cdn.jsdelivr.net`、`unpkg.com`。
- 一次一个 `curl -o`，串行下载，不要并行。
- 不依赖目录列表 API（`api.github.com` / `data.jsdelivr.com`），直接按已知文件名取。

**验证**：串行下载 22 个文件全部成功（约 8 秒/个，稳定可复现）。

---

## 问题 4：转换器中 TryFindResource 编译失败

**症状**

```
error CS1061: "Application"未包含"TryFindResource"的定义
```

**根因**

`TryFindResource` 不是 `Application` 的实例方法，而是 `Avalonia.Controls.ResourceNodeExtensions` 提供的扩展方法，缺少命名空间引用时不可见。

**解决**

`BatchFileIconConverter.cs` 顶部补 `using Avalonia.Controls;`，其余保持不变：

```csharp
return Application.Current is { } app && app.TryFindResource(key, out var resource)
    ? resource
    : null;
```

---

## 问题 5：按钮里放两个 PathIcon 触发 AVLN3000

**症状**

状态栏「开始/暂停」切换按钮内放了播放与暂停两个 `PathIcon`（用 `IsVisible` 互斥），编译报：

```
Avalonia error AVLN3000: Unable to set Content multiple times ...
```

**根因**

`Button` 是 `ContentControl`，`Content` 只能有一个子元素。

**解决**

用一个 `Panel` 包住多个图标，让 `Panel` 成为唯一内容：

```xml
<Button Classes="mb-start" Command="{Binding ToggleQueueCommand}">
    <Panel>
        <PathIcon Data="{StaticResource Icon.Play}" Width="9" Height="9"
                  IsVisible="{Binding !QueueRunning}" />
        <PathIcon Data="{StaticResource Icon.Pause}" Width="9" Height="9"
                  IsVisible="{Binding QueueRunning}" />
    </Panel>
</Button>
```

---

## 问题 6：sed 批量改写"成功"但文件未变化

**症状**

用 `sed -i -E 's#<StreamGeometry ...>...</StreamGeometry>#...#g'` 改写 `Icons.axaml`，命令退出码 0，但 `grep -c PathGeometry` 仍为 0。

**根因**

多行结构 + CRLF 换行让正则静默不匹配；`sed` 不会报错。

**解决**

改用脚本改写并打印匹配数量，数量为 0 立即停止排查：

```python
matches = pattern.findall(text)
print("matched:", len(matches))   # 必须等于预期条数
```

本次输出 `matched: 22` 后才写回文件。

---

## 问题 7：ViewModel 残留字符图标导致界面空白/错位

**症状**

删掉 XAML 中的字符图标绑定后编译通过，但参数面板标题变成空白、部分行内图标位置偏移。

**根因**

`MainViewModel.InspectorSubject` 仍用 `$"{FileVisuals.Icon(_currentType)} {file?.Name}"` 拼字符串；`BatchFileItemViewModel.TypeIcon`、`FileGroupViewModel.Icon`、`QueueTaskViewModel.TypeIcon`、`MainViewModel.MiniStartGlyph` 等属性及 `OnPropertyChanged(nameof(MiniStartGlyph))` 调用仍残留。

**解决**

- 「图标 + 文本」拆成两段布局：`PathIcon` + `TextBlock`，VM 只暴露语义数据（新增 `InspectorType` 供转换器使用），不再返回图标字符。
- 删除 `FileVisuals.Icon()` 及所有 `TypeIcon` / `Icon` / `MiniStartGlyph` 成员与对应通知调用。
- 删除后全局搜索绑定名，确认 XAML 无悬挂引用（编译绑定会报错，是安全网）。

**验证**：冒烟测试 `切换文件后标题更新 (航拍素材_A001.mp4)` 通过，截图中参数面板显示「小图标 + 文件名」。

---

## 问题 8：并行编辑同一文件冲突

**症状**

同一文件连续两次 `edit`，第二次报 "File has been modified since it was last read"。

**根因**

同文件并行写入产生时间戳冲突。

**解决**

同一文件的多次编辑串行执行；跨文件改动才并行。批量改动前先重新 `read`。

---

## 复用清单（新增图标时照做）

1. 确定语义与尺寸（行内 11–12 px、窗口按钮 9–10 px、空状态 20+ px）。
2. 从 `https://cdn.jsdelivr.net/npm/@fluentui/svg-icons@latest/icons/{snake}_{size}_{variant}.svg` 串行下载，校验 > 200 B 且含 `<svg`。
3. 取 `<path d="...">` 的 `d`，追加 `<PathGeometry x:Key="Icon.Xxx" FillRule="NonZero" Figures="..." />`。
4. `PathIcon` 渲染，颜色交给 `Foreground`。
5. 删除不再使用的图标键，避免资源膨胀。
6. `dotnet build`（0 警告 0 错误）+ `explorer.exe` 启动 + `shot.ps1`（按 `GetDpiForWindow/96` 放大）截图目视核对。
7. 清理 `.tmp/`（下载缓存、脚本、截图）。

**Why:** 本次改造连续踩中 XAML 编译、CDN 可用性、Avalonia 扩展方法、ContentControl 约束、脚本静默失败、VM 残留引用六类问题，每类都消耗了一轮构建，不记录下来下次必然重复。

**How to apply:** 再次新增/替换图标时，先按 §11.1 规范执行，遇到报错先对照本文对应条目；新增图标禁止手写路径、禁止使用 `StreamGeometry` 文本写法、禁止并行下载。