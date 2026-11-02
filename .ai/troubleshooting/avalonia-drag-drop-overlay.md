---
name: Avalonia 12 拖放导入与遮罩生命周期踩坑记录
description: 在 Subline 中实现「拖文件到窗口即导入」时遇到的 API 变更（DataFormats.Files → DataTransfer + DataFormat.File）、遮罩残留、勾选统计刷新遗漏三类问题及解决方案
type: project
---

# Avalonia 12 拖放导入与遮罩生命周期踩坑记录

> 场景：MainWindow 接收操作系统文件拖放，导入到批处理列表，并在拖拽期间显示全窗遮罩提示。
> 落地文件：`src/Subline.App/Views/MainWindow.axaml(.cs)`、`src/Subline.App/ViewModels/MainViewModel.cs`、`src/Subline.App/Views/MainWindow.axaml` 中的拖拽遮罩层。

## 最终可用的方案

1. 窗口构造时开启拖放并注册四个事件（`handledEventsToo: true`，避免子控件吞掉事件）：

```csharp
DragDrop.SetAllowDrop(this, true);
AddHandler(DragDrop.DragEnterEvent, OnDragOver, handledEventsToo: true);
AddHandler(DragDrop.DragOverEvent, OnDragOver, handledEventsToo: true);
AddHandler(DragDrop.DragLeaveEvent, OnDragLeave, handledEventsToo: true);
AddHandler(DragDrop.DropEvent, OnDrop, handledEventsToo: true);
Deactivated += (_, _) => HideDragOverlay();
```

2. Avalonia 12 用 `DataTransfer`（不是 11.x 的 `Data`）：

```csharp
var accepted = e.DataTransfer is { } dt && dt.Contains(DataFormat.File);
e.DragEffects = accepted ? DragDropEffects.Copy : DragDropEffects.None;

var items = e.DataTransfer?.TryGetFiles();          // IStorageItem[]
var paths = items?.Select(i => i.TryGetLocalPath()) // 非本地路径返回 null
                 .Where(p => !string.IsNullOrEmpty(p))
                 .Select(p => p!)
                 .ToList();
```

3. 遮罩显示/隐藏用 120 ms 延迟定时器，而不是坐标判断：

```csharp
_hideDragOverlayTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
_hideDragOverlayTimer.Tick += (_, _) => HideDragOverlay();

// DragOver：_hideDragOverlayTimer.Stop() 后置 true
// DragLeave：Stop() 后 Start()（延迟确认是否真的离开）
// Drop / Deactivated：立即 Stop() 并置 false
```

4. 文件夹拖入交给 ViewModel 展开，View 层只负责取本地路径：

```csharp
public Task<int> ImportDroppedFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken = default)
```

## 踩坑明细

### 1. `DragEventArgs.Data` / `DataFormats.Files` 在 Avalonia 12 编译失败

- **症状**：`CS1061: DragEventArgs 未包含 Data 的定义`、`CS0619: DataFormats 已过时（Use DataFormat instead）`、`CS0117: DataFormats 未包含 Files 的定义`。
- **根因**：Avalonia 12 重做了数据传递模型，旧的同步 `IDataObject` 换成 `IDataTransfer`，文件格式常量是 `DataFormat.File`（单数）。
- **解决**：统一改用 `e.DataTransfer`、`DataFormat.File`、`TryGetFiles()` / `TryGetFile()`。
- **验证**：`dotnet build Subline.sln` 0 警告 0 错误。

### 2. 拖拽撤销后遮罩不消失

- **症状**：把文件拖到窗口后按 Esc 取消，或拖到窗口内再取消，遮罩层一直停留在界面上。
- **根因**：曾用 `e.GetPosition(this)` 判断指针是否在窗口内，只有「真的离开窗口」才隐藏遮罩。拖拽被取消时 OLE 只发 `DragLeave`，此时指针仍在窗口坐标范围内 → 判断为「没离开」→ 不隐藏。
- **解决**：`DragLeave` 一律启动 120 ms 延迟隐藏；期间若收到 `DragOver` 则取消隐藏（避免指针在子控件间移动时闪烁）。另在 `Drop` 与窗口 `Deactivated` 上立即隐藏兜底。
- **验证**：冒烟测试覆盖 `IsDragOver` 切换；界面截图确认遮罩显示/隐藏与常态界面无残留。

### 3. 勾选统计在移除/筛选/导入后不刷新

- **症状**：移除所选后「已选 N 项」仍显示旧值；在筛选态下全选后切回「全部」，全选框状态与实际勾选不符；筛选态导入另一种类型文件后分组没有重建。
- **根因**：`SelectedCount` 只在复选框回调 `OnFileCheckChanged` 里更新，`RemoveSelected` / `SelectFilter` / `ImportFilesAsync` 改动集合后没有重算；`ImportFilesAsync` 里 `Filter = "all"` 是在 `RebuildGroups()` 之后赋值，导致分组仍按旧筛选构建。
- **解决**：抽 `RefreshSelectionCounts()`（重算 `SelectedCount` + 通知 `IsAllChecked`），在移除、切换筛选、导入后调用；导入流程改为「先确定 Filter → 再 RebuildGroups 一次 → 刷新计数 → 选中新文件」。
- **验证**：`.tmp/SmokeTest` 增加 11 项断言（全选 14 / 取消归零 / 筛选态全选 4 / 切回全部不误判 / 跨类型导入重建三分组 / 移除后归零且总数减 4）。

### 4. 构建报 MSB3027：`Subline.exe` 被占用

- **症状**：`dotnet build` 反复重试复制 apphost，最后 `MSB3027 / MSB3021` 失败，提示文件被 `Subline (PID)` 锁定。
- **根因**：上一轮截图或调试启动的应用实例没有退出。
- **解决**：构建前先结束进程：`Get-Process Subline -ErrorAction SilentlyContinue | Stop-Process -Force`。
- **验证**：重新构建 0 警告 0 错误。

### 5. 拖拽引导闪烁：装饰层抢命中 + `DragLeave` 冒泡

> 追加记录（SculptFrame 链设计器排序引导，`Views/ChainDesignerWindow.axaml(.cs)`）：
> 与本文同类问题的另一个变种——不是遮罩残留，而是引导层高频闪。

- **症状**：拖拽停在某个目标上、指针没离开，插入线和高亮却在「出现 / 消失」之间高频闪烁。
- **根因**：
  1. 插入线本来是卡片内的装饰 `Border`，一变成可见就改变了指针下的命中目标，触发一串
     `DragLeave` / `DragEnter`；
  2. `DragLeave` 是**冒泡**事件，卡片内任意子元素（文字、chip）之间的离开都会冒到窗口级处理器，
     那里一收引导，下一帧 `DragOver` 又把它点亮 —— 形成自激循环。
- **解决**：
  1. 纯装饰层一律 `IsHitTestVisible="False"`（插入线、追加引导槽）；
  2. 不要在窗口级 `DragLeave` 上收引导，改为「拖拽真正结束」时收：`await DragDrop.DoDragDropAsync(...)`
     返回后调用 `ClearDropTarget()`；
  3. 确实需要「离开画布即收」时，用 `e.Source == sender` 把子元素冒泡过滤掉：

```csharp
private void OnCanvasDragLeave(object? sender, RoutedEventArgs e)
{
    // 只认「指针真的离开画布」这一种：卡片、文字、插入线之间的 DragLeave 会一路冒泡上来
    if (!ReferenceEquals(e.Source, sender)) return;

    ClearGuide();
}
```

- **验证**：指针压在同一目标上停留 5 s 不再闪；拖到空白区显示追加槽、离开窗口后引导在拖拽结束时收起。

## 复用步骤清单

1. 新平台窗口需要拖放时，先确认 Avalonia 版本对应的数据 API（12.x 用 `DataTransfer`）。
2. 遮罩类「拖拽期可见」的 UI，状态收敛到 VM 的 `IsDragOver`，View 只做事件转发。
3. 隐藏逻辑必须覆盖三条路径：正常离开（DragLeave）、放下（Drop）、拖拽取消/窗口失焦（Deactivated 兜底）。
4. 任何增删集合或改变筛选的操作，都要在同一条链路里重算「计数 + 全选态」。
5. 构建前清理残留进程，避免 MSB3027 误判为代码问题。
6. 拖拽期的引导/插入线必须是「不参与布局、不参与命中测试」的覆盖层，收引导的时机取「拖拽结束」而不是冒泡上来的 `DragLeave`。