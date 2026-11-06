---
name: 透明窗口承载原生 WebView 崩溃（Unable to create child window for native control host）踩坑记录
description: 结果预览改用 NativeWebView 后，点「查看结果」整窗崩溃；根因是自绘圆角窗口用了 Transparent 分层窗口，Win32 下在分层窗口里创建原生子 HWND 必须由应用清单声明 supportedOS，且 apphost 未重新生成时清单不会生效；附最小复现与验证方法
type: project
---

# 透明窗口承载原生 WebView 崩溃踩坑记录

> 场景：结果预览默认切到 HTML 后，点「查看结果」窗口崩溃退出。
> 落地文件：`src/Glyphix.Desktop/app.manifest`、`src/Glyphix.Desktop/Glyphix.Desktop.csproj`、
> `src/Glyphix.Desktop/App.axaml.cs`、`src/Glyphix.Desktop/Services/HtmlPreviewSupport.cs`。

## 最终可用的方案

1. 加应用清单，声明受支持的 OS：

```xml
<!-- src/Glyphix.Desktop/app.manifest -->
<compatibility xmlns="urn:schemas-microsoft-com:compatibility.v1">
  <application>
    <supportedOS Id="{8e0f7a12-bfb3-4fe8-b9a5-48fd50a15a9a}" /> <!-- Windows 10/11 -->
    <supportedOS Id="{1f676c76-80e1-4239-95bb-83d0f6d0da78}" /> <!-- Windows 8.1 -->
  </application>
</compatibility>
```

```xml
<!-- Glyphix.Desktop.csproj -->
<ApplicationManifest>app.manifest</ApplicationManifest>
```

2. 清单改动后 **必须清 `obj/` 重建**，否则复用的 apphost 里没有清单，改了等于没改（本次实测踩到）。
   校验办法：直接在 exe 字节里搜 GUID 是否出现。

3. 兜底：`Dispatcher.UIThread.UnhandledException` 里识别该异常，记 Warning、置 `Handled = true`，
   并把 `HtmlPreviewSupport` 标为不可用 → 预览自动回退文本模式，不再整窗退出。

## 问题记录

### 问题：点「查看结果」崩溃

- **症状**：点行内「查看结果」，预览窗口闪一下就没了，进程退出；日志里是 UI 线程未处理异常。
- **证据**：

```
System.InvalidOperationException: Unable to create child window for native control host.
Application manifest with supported OS list might be required.
   at Avalonia.Win32.Win32NativeControlHost.DumbWindow..ctor(Boolean layered, Nullable`1 parent)
   at Avalonia.Win32.Win32NativeControlHost.CreateNewAttachment(Func`2 create)
   at Avalonia.Controls.NativeControlHost.UpdateHost()
   at Avalonia.Controls.NativeControlHost.OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
   ...
   at Avalonia.Controls.NativeWebView.OnAttached()
   at System.Threading.Tasks.Task.<>c.<ThrowAsync>b__124_0(Object state)
   at Avalonia.Threading.SendOrPostCallbackDispatcherOperation.InvokeCore()
```

- **根因**：`ChromeWindow` 为了自绘圆角设了 `TransparencyLevelHint = Transparent`，Windows 上是**分层窗口**。
  `DumbWindow(layered: true, ...)` 在分层父窗口里创建子 HWND 时，系统要求进程清单声明 supportedOS；
  没有清单时 `CreateWindowEx` 直接失败。异常发生在 `NativeWebView.OnAttached()` 里、由调度器
  `ThrowAsync` 抛到消息循环，闭包外没有 try/catch 能接住，于是进程退出。
- **为什么 try/catch 兜不住**：`HtmlHost.Content = webView` 只是触发布局/挂载，真正的原生宿主创建
  在同一次挂载里同步抛出，但整段挂在 `SendOrPostCallback` 上，栈已经离开了我们的调用点。
- **解决**：见上文——清单 + 调度器兜底 + 运行期禁用标记。
- **验证**：最小复现工程（`Avalonia` + `Avalonia.Controls.WebView`，`TransparencyLevelHint=Transparent`
  的 `Window` 里放 `NativeWebView`，4 秒后 `Environment.Exit(0)`）：
  - 无清单 → 退出码 `-532462766`（0xE0434352，未处理托管异常），栈同上；
  - 带清单（清 `bin/obj` 重建后）→ 打印 `SURVIVED`、退出码 0，WebView2 正常创建
    （收尾有一条 `Failed to unregister class Chrome_WidgetWin_0. Error = 1412`，是 WebView2 退出时的
    无害告警）。

## 复用步骤清单

1. 用 `NativeControlHost` / `NativeWebView` / 任何平台原生子窗口的 Avalonia 应用，**先加 supportedOS 清单**，
   再排查别的。
2. 窗口是 `Transparent` / 自绘圆角时，这个问题必然出现；日志关键词是
   `Unable to create child window` + `DumbWindow`。
3. 改清单后清 `obj/` 重建，并确认 exe 里能搜到 GUID（GUID 字符串在 RT_MANIFEST 资源里是明文）。
4. 原生宿主失败要降级而不是崩溃：调度器异常处理器里识别该消息、置 `Handled`，把功能标为不可用并回退。
5. 即便宿主创建成功，分层窗口上的原生控件仍是 airspace 模型：不受 Avalonia 圆角裁剪、会盖住 Avalonia
   浮层（Toast）。有视觉要求时改离屏合成或 `NativeWebDialog`。
