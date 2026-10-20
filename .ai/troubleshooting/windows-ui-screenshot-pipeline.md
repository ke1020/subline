---
name: Windows 下 Avalonia 界面截图验收链路踩坑记录
description: Subline 截图测试频繁"无输出、无截图、点不动、页面对不上"的完整根因分层（bash 丢弃整条命令、$ 被 bash 展开、PowerShell 无法 spawn GUI、鼠标合成事件失效、DPI 与窗口尺寸、settings.json 被脚本覆盖），以及最终可复用的 cap-pref.ps1 链路与自检清单
type: project
---

# Windows 下 Avalonia 界面截图验收链路踩坑记录

> 场景：改完 UI 后需要按 zh-Hans / en / ja × 通用 / 视频处理 出图目视验收，并点击「首选项」入口打开弹窗。
> 结论：失败几乎都不是"截图 API 有问题"，而是**命令根本没执行**、**点击方式无效**、**前置状态被覆盖**三类。
> 相关规范：`AGENTS.md` §18.1（表格）、§11.3 / §11.4（首选项与设置存储）。

## 最终可用的链路

```
bash: printf '{...}' > %APPDATA%/Subline/settings.json     # 1. 先写前置状态（语言 + preferencesTab）
bash: explorer.exe "<repo>/src/Subline.App/bin/Debug/net10.0/Subline.exe"   # 2. 分离启动，不用 Start-Process
powershell -File .tmp/scripts/run-cap.ps1                  # 3. 包装脚本：逐个组合调用 cap-pref.ps1，输出落日志
read  .tmp/shots/cap2.log                                  # 4. 读日志确认 INVOKE/SAVED
read  .tmp/shots/xx.png                                    # 5. 目视核对
```

`run-*.ps1` 包装层的作用只有一个：把被吞掉的 stdout 落成文件。

```powershell
foreach ($j in $jobs) {
    "=== $($j.Lang) / $($j.Tab)" | Out-File $log -Encoding UTF8 -Append
    & "<repo>\.tmp\scripts\cap-pref.ps1" -Lang $j.Lang -Tab $j.Tab -OutFile $j.Out *>&1 |
        Out-File $log -Encoding UTF8 -Append
}
```

`cap-pref.ps1` 的责任边界（**不 spawn 外部 GUI**，只做 attach + invoke + capture）：

1. 写 `settings.json`（语言 + `preferencesTab`，UTF8 无 BOM）；
2. `Stop-Process Subline`，等 800ms；
3. `Start-Process explorer.exe -ArgumentList "`"$exe`""` 分离启动；
4. 轮询 `Get-Process Subline | Where MainWindowHandle -ne 0`（最多 ~18s）；
5. `MoveWindow(hwnd, 10, 10, 1100*scale, 680*scale)`，`scale = GetDpiForWindow(hwnd)/96`；
6. UIA：`AutomationElement.FromHandle(hwnd)` → `ControlType.Button` → 匹配 `Name == "OpenPreferences"` → `InvokePattern.Invoke()`；
7. `GetWindowRect` + `PrintWindow(hwnd, hdc, 2)` + `bmp.Save(png)`；
8. `Stop-Process Subline`。

## 问题清单

### 1. `powershell -File xxx.ps1` 从 bash 调用后完全无输出、也无任何副作用

**症状**：命令返回空 stdout；脚本本应创建的重定向日志文件、截图文件都不存在——即命令**根本没被执行**，而不是执行后报错。重试同一命令行有时又会成功（间歇性）。含 heredoc 的 `python - <<EOF`、`printf ... > f && powershell ...` 之类的多行/链式命令同样会被整条丢弃。

**根因**：该 bash 层对"脚本内部 `Start-Process` 拉起 GUI 进程"和部分多行命令存在丢弃行为，命令行未真正下发到 PowerShell。

**解决**：
- 判断标准先立起来：**无 stdout + 无副作用（目标文件都不存在）= 命令没执行**，不要再去调脚本内部逻辑。
- 应用进程改由 `explorer.exe "<exe>"` 分离启动（实测 5s 内 `tasklist` 能看到进程）；脚本本身只做 attach，不 spawn。
- 脚本改成「`cap-*.ps1` 只附加已有窗口」+「`run-*.ps1` 包装并把 `*>&1` 写进日志」两层，输出用 `read` 读日志文件，不依赖 stdout 回显。

**验证**：`ls .tmp/shots/` 能看到 `cap2.log` 与三张 png；日志内有 `INVOKE=True`、`SAVED ... 1925x1190`。

### 2. `powershell -Command "... $p ..."` 里的 `$` 被 bash 先展开

**症状**：报 `无法将"=Start-Process"项识别为 cmdlet`、`无法将值".Id"转换为类型 System.Int32`。

**根因**：双引号内 `$p` 被 bash 当作变量展开为空字符串，PowerShell 收到的是 `=Start-Process notepad -PassThru`。

**解决**：一律用 `-File script.ps1 -Param value` 传参；确实要内联时用**单引号**包住 `-Command` 参数：`powershell -Command '$PSVersionTable.PSVersion.ToString()'`。

### 3. 鼠标合成事件点不动 Avalonia 按钮

**症状**：`mouse_event` / `PostMessage(WM_LBUTTONDOWN/UP)` 点侧栏「首选项」无任何反应，连截图里的窗口状态都不变。

**根因**：合成鼠标事件在此环境不可靠；且 Avalonia 控件默认不向 UIA 暴露 `Name`，无法按名字定位。

**解决**：
- XAML 加 `AutomationProperties.Name`：入口按钮 `"OpenPreferences"`，tab 按钮 `{Binding LabelKey}`（值为 `Pref.Tab.General` / `Pref.Tab.Video`）；
- 截图脚本走 UIA `InvokePattern`：

```powershell
$root = [System.Windows.Automation.AutomationElement]::FromHandle($hwnd)
$cond = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::ControlTypeProperty,
    [System.Windows.Automation.ControlType]::Button)
foreach ($b in $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)) {
    if ($b.Current.Name -eq "OpenPreferences") {
        $b.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern).Invoke()
        break
    }
}
```

**验证**：日志 `INVOKE True`，截图中弹窗已出现。

### 4. 截图只有左上角 / 黑图 / 窗口超出屏幕

**症状**：png 尺寸或内容对不上，或只截到一部分。

**根因**：DPI = 168（1.75 缩放），`MoveWindow` 用逻辑像素直接传会得到 1100×680 物理像素的小窗/裁切图；且逻辑尺寸 > 1100×680 会超出 1440×900 工作区。

**解决**：`scale = GetDpiForWindow(hwnd)/96.0`，`MoveWindow(hwnd, 10, 10, (int)(1100*scale), (int)(680*scale), true)`；截图用 `PrintWindow(hwnd, hdc, 2)`，不用全屏截屏。

**验证**：png 尺寸恒为 1925×1190。

### 5. 页面"对不上"：明明指定了视频处理页却出通用页

**症状**：截图里 tab 停在「通用」。

**根因**：截图脚本为了设置语言重写了 `settings.json`，只写 `{"language":"ja"}`，把 `preferencesTab` 抹掉，应用启动时回落到 `general`。

**解决**：写前置状态时**一次性写全**：

```json
{
  "language": "ja",
  "preferencesTab": "video"
}
```

脚本层面给 `cap-*.ps1` 加 `-Tab` 参数由它统一写；不要出现"bash 写一半、脚本写一半"的分裂。

### 6. PowerShell 脚本解析失败（`param(...)` 报错）

**症状**：脚本一运行就报语法错误，或毫无输出。

**根因**：用 write 工具写 `.ps1` 时可能带双重 UTF-8 BOM（`EF BB BF EF BB BF`）。

**解决**：确认文件头只有一个 BOM；必要时 `[System.IO.File]::WriteAllText(path, content, (New-Object System.Text.UTF8Encoding($false)))` 重写。

### 7. 应用还开着就构建 / 重新截图

**症状**：`dotnet build` 报文件被占用；或截图截到的是上一次的旧窗口。

**解决**：每次截图/构建前先 `taskkill //F //IM Subline.exe`；`cap-pref.ps1` 首尾各杀一次进程。

## 复用步骤清单

1. 先确认改动已 `dotnet build` 0 警告，并 `taskkill //F //IM Subline.exe`。
2. 写全 `%AppData%/Subline/settings.json`（语言 + `preferencesTab`），用单 BOM/无 BOM UTF8。
3. `explorer.exe "<exe>"` 启动；等 `tasklist` 里出现 `Subline.exe`。
4. `cap-*.ps1` 只做 attach：MoveWindow（按 DPI 放大）→ UIA Invoke（按 `AutomationProperties.Name`）→ PrintWindow → Save。
5. 输出走 `run-*.ps1` 的 `*>&1 | Out-File`，用 `read` 看日志；**判据是文件是否生成，不是 stdout 是否有字**。
6. `read` 每张 png 目视核对（重点：tab 文案是否 ellipsis、按钮是否被挤压、状态条配色）。
7. 结束 `taskkill`，清理 `.tmp/shots/`、`.tmp/scripts/`，保留 `.tmp/SmokeTest/`。
8. 行为面回归优先用 `.tmp/SmokeTest`（ViewModel 层断言），截图只作视觉补充。