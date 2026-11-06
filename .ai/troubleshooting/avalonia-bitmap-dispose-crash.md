---
name: 位图缓存淘汰时释放导致渲染崩溃（ObjectDisposedException）踩坑记录
description: 预览/缩略图转换器在 LRU 淘汰与同路径重解码时直接 Bitmap.Dispose()，而 Image 与合成器仍在用旧位图，Image.Render 读 Bitmap.Size 抛 ObjectDisposedException，经 WndProc 冒到进程级 handler 直接退出；附「点 ToolTip 触发整窗重绘」这条看似无关的触发链，以及绑定中的位图为什么一律不能提前释放
type: project
---

# 位图缓存淘汰时释放导致渲染崩溃（ObjectDisposedException）踩坑记录

> 场景：画布上连续点选十几轮后，点工具栏任意按钮（例：平移工具的 move 图标）界面卡住，随后进程直接消失。
> 落地文件：`src/SculptFrame.Desktop/Converters/PathToBitmapConverter.cs`、
> `src/SculptFrame.Desktop/Converters/PathToThumbnailConverter.cs`。
> 日志：`%APPDATA%\SculptFrame\logs\sculptframe-YYYYMMDD.log`（Serilog 按天滚动）。

## 最终可用的方案

绑定层（`IValueConverter`）的缓存只在淘汰时**丢引用，不 Dispose**：

```csharp
private void Store(string path, DateTime writeTime, Bitmap bitmap)
{
    if (!_cache.ContainsKey(path)) _order.Enqueue(path);

    _cache[path] = (writeTime, bitmap);

    while (_cache.Count > MaxCachedBitmaps && _order.Count > 0)
    {
        // 只丢引用：Image.Source 与合成器可能还在用旧位图，Dispose 会把进程带走
        _cache.Remove(_order.Dequeue());
    }
}
```

同时把上限压到「实际同时可见的数量 + 余量」：`PathToBitmapConverter` 由 6 → 4（画布/预览同时最多两张），
缩略图转换器保持 64。位图没有别的引用后由 GC 连同原生内存一起回收（Avalonia 的 `Ref<T>` 有终结器）。

## 问题记录

### 问题 1：点选几轮后点任意按钮，界面卡住并崩溃

- **症状**：点选正常、遮罩正常刷新；点一下工具栏按钮（这次是 move 图标）后界面就卡住，几秒内进程消失，
  没有对话框、没有「未处理异常」提示，只有日志末尾两条 `[ERR]` / `[FTL]`。
- **证据**：

```
[ERR] 未处理的 UI 线程异常
System.ObjectDisposedException: Cannot access a disposed object.
Object name: 'Ref<Avalonia.Platform.IBitmapImpl>'.
   at Avalonia.Utilities.RefCountable.Ref`1.get_Item()
   at Avalonia.Media.Imaging.Bitmap.get_Size()
   at Avalonia.Controls.Image.Render(DrawingContext context)
   at Avalonia.Rendering.Composition.CompositingRenderer.UpdateCore()
   ...
   at Avalonia.Threading.DispatcherOperation.InvokeCore()

[FTL] 未处理的进程级异常，进程即将退出
System.ObjectDisposedException: ...
   at Avalonia.Media.Imaging.Bitmap.get_Size()
   at Avalonia.Controls.Image.Render(DrawingContext context)
   ...
   at Avalonia.Win32.PopupImpl.WndProc(...)
```

- **根因**：每次点选都会生成新预览 `%APPDATA%\SculptFrame\work\editor\<图名>-mask-N.png`，
  `MaskPreviewPath` 一变，`PathToBitmapConverter` 就把新路径解码成 Bitmap 塞进缓存。缓存超过上限后
  LRU 淘汰里写了 `entry.Bitmap.Dispose()`，同路径重解码时也会 `previous.Bitmap.Dispose()`。
  但绑定切换与渲染不同帧完成：`Image.Source` 已经指向新位图，合成器/上一帧的绘制仍持有旧位图的
  `Ref<IBitmapImpl>`。下一次重绘时 `Image.Render` 去读 `Bitmap.Size` → `ObjectDisposedException`。
  异常发生在 `WndProc`（Popup 绘制路径）里，直接落到 `AppDomain.UnhandledException` → `[FTL]` → 进程退出。
- **为什么会「点 move 图标才崩」**：按钮的 `ToolTip` 是独立 `Popup`，弹出会让主窗口整体重绘一次；
  平时不弹 tooltip 时，那块位图可能已经不在重绘路径上，问题就藏着。**崩溃点与触发动作没有任何因果关系。**
- **为什么难发现**：从代码看「缓存淘汰时释放位图」非常规范，甚至像是好习惯；日志里没有任何业务线索，
  只有 `Ref disposed`；而且只在「预览数量超过缓存上限 + 同一帧恰好重绘」时复现，第一次点选十次都不一定炸。
- **解决**：见上文方案——淘汰与同路径重解码都不再 `Dispose`，交给 GC。
- **验证**：连续点选十几轮（每次生成新预览，必然触发淘汰）后随便点按钮、悬停弹 tooltip、开关平移工具，
  日志末尾不再出现 `[ERR]` / `[FTL]`；任务管理器里内存随 GC 回落，不会持续堆高。

### 问题 2：同一个坑的第二处（队列缩略图）

- **症状**：暂未复现，但代码形态完全一致。
- **根因**：`PathToThumbnailConverter` 也是「64 张上限 + 淘汰时 `Dispose` + 同路径重解码时 `Dispose`」，
  队列卡片重绑、删除任务时同样可能在渲染中途释放位图。
- **解决**：一并改为只丢引用，注释里写明与 `PathToBitmapConverter` 同理，避免以后有人「优化」回去。

## 复用步骤清单

1. **绑定到 `Image.Source` 的 `Bitmap` 一律不要由缓存层主动 `Dispose`**：绑定切换、布局、渲染至少跨一帧，
   任何「引用计数已经归零」的判断在 UI 层都不成立。
2. 要控内存就压缓存上限（按「同时可见数量 + 少量余量」），而不是靠及时 `Dispose`。
3. `ToolTip` / `ContextMenu` / `Flyout` 都是独立 `Popup`，弹出会让主窗口再重绘一次——
   遇到「点某个控件就崩」，先怀疑渲染路径，别怀疑那个控件。
4. 日志里出现 `Ref<...IBitmapImpl>` / `Bitmap.get_Size` / `Image.Render` 这套组合，直接查位图生命周期
   （转换器缓存、手动 `Dispose`、`using` 包住 Bitmap 的地方）。
5. 真要确定性释放：等界面确认已切到新位图（至少下一帧）之后再放，并且放之前确认该位图不在任何
   `Image.Source` 上；拿不准就交给 GC。
6. 判断「卡住 + 进程消失」而不是「按钮没反应」：先看 `%APPDATA%\SculptFrame\logs` 末尾有没有
   `[ERR] 未处理的 UI 线程异常`，有就是渲染期异常，不是交互逻辑问题。
