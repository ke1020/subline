---
name: 桌面应用退出路径（容器释放 / 退出码 / 退出日志）踩坑记录
description: SculptFrame 关闭窗口时容器同步 Dispose 抛 InvalidOperationException（WorkerSupervisor 只实现 IAsyncDisposable），进程以非零码退出、终端显示红叉；附退出链路日志埋点、以及「-t:Compile 不校验 XAML」「运行中实例锁输出目录」两个验证陷阱
type: project
---

# 桌面应用退出路径（容器释放 / 退出码 / 退出日志）踩坑记录

> 场景：关闭应用时终端窗口左侧出现红色 ×（命令退出码非零），需要确认退出路径上到底有没有异常。
> 落地文件：`src/SculptFrame.Desktop/Program.cs`、`src/SculptFrame.Desktop/App.axaml.cs`、
> `src/SculptFrame.Desktop/Views/MainWindow.axaml.cs`、`src/SculptFrame.Inference/Workers/WorkerSupervisor.cs`、
> `tests/SculptFrame.Tests/DesktopTests.cs`（`ShutdownPathTests`）。

## 最终可用的方案

### 1. 退出时走异步释放，并把失败降级成日志

`desktop.ShutdownRequested` 里不要调同步的 `provider.Dispose()`：

```csharp
desktop.ShutdownRequested += (_, _) => DisposeServices(provider);
desktop.Exit += (_, e) => Log.Information("应用退出：退出码 {Code}", e.ApplicationExitCode);

private static void DisposeServices(IServiceProvider provider)
{
    Log.Information("开始退出：释放服务容器");

    try
    {
        if (provider is IAsyncDisposable asyncProvider)
        {
            asyncProvider.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
        else
        {
            (provider as IDisposable)?.Dispose();
        }

        Log.Information("服务容器已释放");
    }
    catch (Exception ex)
    {
        Log.Error(ex, "退出时释放服务容器失败");
    }
}
```

退出流程本身是同步的（Avalonia 的消息循环即将结束），所以这里同步等一次 `DisposeAsync`；
但清理失败**只能降级为一条日志**，绝不能让清理再抛出去——清理阶段抛异常会直接变成未处理异常 + 非零退出码。

### 2. 只实现 `IAsyncDisposable` 的服务必须同时实现 `IDisposable`

```csharp
public sealed class WorkerSupervisor : IWorkerSupervisor, IDisposable
{
    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await StopAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
```

### 3. 退出链路的日志埋点（按时间线可对照）

| 阶段 | 日志 | 位置 |
|---|---|---|
| 窗口关闭决策 | `窗口关闭：开始退出应用（forceExit=False）` / `窗口关闭被拦截：收进托盘` | `MainWindow.OnClosing` |
| 托盘退出 | `托盘菜单「退出」：强制关闭主窗口` | `MainWindow.ExitFromTray` |
| 开始释放 | `开始退出：释放服务容器` | `App.DisposeServices` |
| 释放结果 | `服务容器已释放` / `[ERR] 退出时释放服务容器失败` | 同上 |
| 生命周期收尾 | `应用退出：退出码 0` | `desktop.Exit` |
| 进程收尾 | `应用已关闭：exit code 0` / `[FTL] 应用异常终止：exit code N` | `Program.Main` 的 `finally` / `catch` |
| 强杀兜底 | `进程退出事件：exit code N` | `AppDomain.ProcessExit` |

日志路径：`%APPDATA%\SculptFrame\logs\sculptframe-YYYYMMDD.log`（`AppPaths.LogsDirectory`，Serilog 按天滚动）。

## 问题记录

### 问题 1：关闭窗口时进程非零退出（终端红叉）

- **症状**：每次正常关闭应用，终端左侧出现红色 ×；应用本身看起来「正常关了」，没有任何提示。
- **证据**（日志里连续三条完全相同的记录）：

```
2026-11-02 12:51:15 [FTL] 未处理的进程级异常，进程即将退出
System.InvalidOperationException: 'SculptFrame.Inference.Workers.WorkerSupervisor'
  type only implements IAsyncDisposable. Use DisposeAsync to dispose the container.
   at ServiceProvider.Dispose()
   at SculptFrame.App.<OnFrameworkInitializationCompleted>b__2(...)   App.axaml.cs:line 46
   at ClassicDesktopStyleApplicationLifetime.HandleWindowClosed(Window window)
```

- **根因**：`ShutdownRequested` 里调的是同步的 `ServiceProvider.Dispose()`。`WorkerSupervisor` 只实现了
  `IAsyncDisposable`，同步释放时容器直接抛 `InvalidOperationException`；异常沿「窗口关闭 → 退出生命周期」
  抛到 `AppDomain.UnhandledException`，CLR 以非零码终止进程 → 终端红叉。
- **为什么难发现**：异常发生在关闭路径末尾，界面上看不出问题；只有 `[FTL]` 日志和终端退出码两个线索。
- **解决**：见上文方案 1 + 方案 2（两处都要改：释放方式 + 类型实现）。
- **验证**：`ShutdownPathTests.AsyncDisposableServices_AlsoImplementIDisposable` 用反射卡住「登记进容器的
  async-only 服务」；实机验证看日志末尾是 `应用已关闭：exit code 0` 且无 `[FTL]`/`[ERR]`。

### 问题 2：日志把运行期异常笼统写成「应用启动失败」

- **症状**：明明是关闭时崩的，日志却记成 `[FTL] 应用启动失败`，排查方向被带偏。
- **根因**：`Program.Main` 的 `catch` 包住的是 `StartWithClassicDesktopLifetime` 整个消息循环，
  不只是启动阶段。
- **解决**：改为 `应用异常终止：exit code {Code}`，并在 `finally` 里补 `应用已关闭：exit code {Code}`；
  正常退出与异常退出靠退出码区分。

### 问题 3：`dotnet build -t:Compile` 通过，XAML 其实是错的

- **症状**：`dotnet build -t:Compile` 报 0 错误，随后完整构建却报 `AVLN2000`（例如
  `Unable to resolve property BoxShadow on FlyoutPresenter`）。
- **根因**：`-t:Compile` 只跑 C# 的 `CoreCompile`，Avalonia 的 XAML 编译挂在完整构建链上。
- **解决**：验证一律用 `dotnet build` / `dotnet test`；`-t:Compile` 只能当「C# 语法快速检查」，不能作为通过依据。

### 问题 4：应用在跑，构建报 MSB3027 / MSB3021 文件被锁

- **症状**：`dotnet build` 反复重试复制 `SculptFrame.Desktop.dll` / `.exe`，最后失败并提示被
  `SculptFrame.Desktop (PID)` 锁定。
- **根因**：上一轮调试启动的实例没退出（关闭到托盘时窗口只是 `Hide()`，进程还在）。
- **解决**：优先退出应用再构建；不想打断正在跑的实例时，用输出目录重定向做验证：

```powershell
dotnet test tests\SculptFrame.Tests\SculptFrame.Tests.csproj -p:BaseOutputPath=.tmp\out-verify\
Get-ChildItem -Recurse -Directory -Filter "out-verify" | ForEach-Object { Remove-Item -Recurse -Force $_.FullName }
```

  `BaseOutputPath` 是**相对每个项目**解析的，会在 `src/*` 与 `tests/*` 下各生成一份 `.tmp/out-verify`，跑完必须清掉。

## 复用步骤清单

1. 桌面应用必须有**退出链路日志**：关闭决策 → 开始释放 → 释放结果 → 退出码，缺哪一条就说明卡在哪一步。
2. 容器释放永远用 `DisposeAsync()`；同步 `Dispose()` 会把 async-only 服务变成致命异常。
3. 登记进 DI 的服务，只要实现了 `IAsyncDisposable`，就同时实现 `IDisposable`（`Dispose` = 同步等 `DisposeAsync`）。
4. 清理代码一律 `try/catch + 日志`，不允许在退出路径上再抛。
5. 判断「终端红叉」先看退出码：非零就去翻 `%APPDATA%\SculptFrame\logs` 里的 `[FTL]`/`[ERR]`。
6. 构建验证用 `dotnet build` / `dotnet test`；`-t:Compile` 不校验 XAML。
7. 应用在跑导致文件锁时，用 `-p:BaseOutputPath` 重定向验证并清理临时目录，别去杀用户正在用的实例。
