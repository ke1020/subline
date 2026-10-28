# Avalonia 桌面应用编码规范（.NET 10 · Avalonia 12 · MVVM）

> 性质：**通用模板**，可直接用于任何 Avalonia + CommunityToolkit.Mvvm 桌面项目。
> 文中占位符：`{App}` 桌面外壳程序集名，`{Root}` 根命名空间，`{Domain}` 业务域（如 `Order`），`{app-data}` 平台应用数据目录。替换方法见 [附录 A](#附录-a项目适配清单)。
> 标注：**MUST** 强制、**SHOULD** 推荐、**MUST NOT** 禁止。评审时可直接引用条款编号。

---

## 1. 范围

覆盖：目录结构与依赖方向、命名、MVVM 分层、ViewModel/XAML 写法、本地化、依赖注入、配置持久化、异步与线程、错误反馈、自定义控件、性能、测试、提交规范。

不覆盖：产品需求、UI 视觉稿、CI/CD 流水线细节、发布打包。

---

## 2. 四条总原则

1. **绑定必须编译**：XAML 全部 CompiledBinding，绑定名/类型错误在编译期暴露，不留给运行时。
2. **视觉必须令牌化**：颜色、字号、间距只从全局资源取，视图里不写魔法值。
3. **依赖必须注入**：ViewModel 不 `new` 服务、不用服务定位器，一律构造函数注入。
4. **失败必须落地**：要么给用户可操作提示，要么在日志留痕；禁止静默 `catch {}`。

其余条款都是这四条推论。

---

## 3. 解决方案结构与依赖方向

```
{Project}/
├── src/
│   ├── {App}/              # 唯一含 UI 的程序集；AssemblyName 可单独设置
│   │   ├── Assets/         # 图片、字体等 AvaloniaResource
│   │   ├── Controls/       # 自定义控件
│   │   ├── Converters/     # IValueConverter
│   │   ├── Localization/   # 本地化实现 + Strings.*.json
│   │   ├── Services/       # IO / 对话框 / 平台调用 / 配置存储
│   │   ├── Styles/         # 主题资源、图标几何
│   │   ├── ViewModels/
│   │   └── Views/
│   ├── {Project}.Core/     # 纯领域模型与纯计算（零 UI、零 IO）
│   ├── {Project}.Media/    # 可选：媒体/进程封装
│   ├── {Project}.Ai/       # 可选：外部服务客户端
│   └── {Project}.Cli/      # 可选：命令行入口
├── tests/{Project}.Tests/  # xunit，只引用纯逻辑程序集
└── .tmp/                   # 调试与测试临时产物（不入版本库）
```

**依赖方向 MUST 单向**：`{App} → Media / Ai → Core`，`Cli → Media / Ai → Core`。

- `Media` 与 `Ai` **MUST NOT** 互相引用。
- `Core` **MUST NOT** 引用 Avalonia、`Process`、`HttpClient`、`Dispatcher` 等基础设施类型。
- 底层程序集（`Core` / `Media` / `Ai`）**MUST NOT** 引用任何 UI 类型；跨线程回调用 `IProgress<T>` 等 BCL 抽象向外暴露。
- 可测试的纯逻辑（版本比较、参数拼装、解析）**SHOULD** 下沉到 `Core`，避免只能靠 UI 手测。
- 每个非 App 程序集 **MUST** 提供 `AddXxx(this IServiceCollection, ...)` 扩展方法，由 `{App}` 与 `Cli` 各自组装；**MUST NOT** 在 App 里 `new` 具体实现。
- 密钥/凭证 **MUST NOT** 进入选项对象；选项只放端点、模型名、超时、重试，密钥走 `ISecretStore` 之类抽象。
- `tests/` **MUST NOT** 被产品代码引用；需要 UI/渲染验证时用 `.tmp/` 下的探针工程。

### 3.1 `.tmp/` 约束

- 日志、导出数据、抓包、截图、一次性脚本、临时工程 **MUST** 写入 `.tmp/`，并按用途分子目录（`logs/`、`exports/`、`scripts/`）。
- **MUST NOT** 在源码目录、`bin/`、`obj/`、用户主目录或系统临时目录生成临时产物；`.tmp/` 必须进 `.gitignore`。
- `.tmp/` **MUST NOT** 被业务代码引用，也 **MUST NOT** 充当运行时数据目录——运行时数据写 `{app-data}`。
- 构建输出 **SHOULD** 落 `.tmp/out`：可执行文件常被运行中的实例占用，直接构建会因文件锁失败。

---

## 4. 项目基线

`{App}.csproj` 必须具备：

```xml
<TargetFramework>net10.0</TargetFramework>
<Nullable>enable</Nullable>
<ImplicitUsings>enable</ImplicitUsings>
<AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>
<RootNamespace>{Root}</RootNamespace>
<AssemblyName>{App}</AssemblyName>
<Version>1.0.0</Version>   <!-- 版本号唯一来源 -->
```

- **MUST** 保留 `AvaloniaUseCompiledBindingsByDefault=true`；若关闭，必须逐个绑定写 `{CompiledBinding ...}`，不予接受。
- 版本号 **MUST** 只在 `<Version>` 维护，界面读程序集版本，不在 XAML/文案中写死。
- UI 库、MVVM 库、DI 库版本 **MUST NOT** 在功能提交里顺手升降；升级单独提交并全量编译 + 冒烟。
- 诊断类包（如 `Avalonia.Diagnostics`）**MUST** 仅 Debug 生效，不得进入发布产物。
- 包版本集中管理（`Directory.Packages.props` + 中央包管理）**SHOULD** 在多项目仓库中启用。
- 警告视为错误、可空上下文、分析器等级 **SHOULD** 在 `Directory.Build.props` 统一，避免"我这编译是干净的"式分歧。

---

## 5. 命名与文件

| 类型 | 规则 | 示例 |
|---|---|---|
| 窗口 | `XxxWindow` | `MainWindow`、`SettingsWindow` |
| 页面/视图 | `XxxView` | `OrderListView` |
| ViewModel | `XxxViewModel`，与 View 前缀对应 | `OrderListViewModel` |
| 子项 VM | `XxxItemViewModel` / `XxxOptionViewModel` | `OrderItemViewModel` |
| 服务 | `IXxxService` / `XxxService` | `IDialogService` / `FileDialogService` |
| 存储 | `IXxxStore` / `XxxStore` | `ISettingsStore` / `JsonSettingsStore` |
| 自定义控件 | 名词，不加 `Control` 后缀 | `CollapsePanel`、`ThinBar` |
| 转换器 | `XxxConverter` | `BoolToOpacityConverter` |
| 命令 | `XxxCommand`（源生成产物） | `SaveCommand`、`CheckUpdateCommand` |
| 可观察字段 | `_camelCase` + `[ObservableProperty]` | `_isBusy`、`_selectedOrder` |
| 私有字段 | `_camelCase` | `_settings`、`_logger` |
| XAML `x:Name` | PascalCase | `SearchBox` |
| 资源键 | 语义 + 类型后缀 | `AppPrimaryBrush`、`FontSizeBody`、`Icon.Info` |

- 文件名 **MUST** 等于主类型名；一个文件收纳多个小类型时用领域名（`OrderFieldViewModels.cs`）。
- 命名空间 **MUST** 与目录一致（`{Root}.ViewModels`、`{Root}.Services`）。
- AI/自动生成代码 **MUST NOT** 出现 `Page1`、`TestView`、`TempService` 之类占位命名。

---

## 6. MVVM 分层职责

| 层 | 该做 | 不该做 |
|---|---|---|
| View `.axaml` | 布局、样式类、绑定、可视化状态 | 业务判断、拼字符串、访问文件/网络 |
| code-behind | 指针/拖拽/尺寸/焦点/快捷键等纯 UI 行为，转调 VM | 写业务分支、直接改 VM 状态 |
| ViewModel | 状态、命令、校验、调用 Service、面向 UI 的派生属性 | 引用控件类型、`Process`、`HttpClient`、`Dispatcher` |
| Service | IO、网络、对话框、平台调用 | 引用 View / ViewModel |
| Model | POCO / 领域计算 | 任何基础设施依赖 |

- ViewModel **MUST NOT** 引用具体控件类型（`TextBox`、`Button`、`Window`）；弹窗走 `IDialogService`，开链接/目录走 `IShellService`。
- ViewModel **MUST NOT** 使用 `App.Services`、静态容器之类服务定位器。
- Service → ViewModel 的反向依赖 **MUST** 视为架构违规。
- **所有** ViewModel **MUST** 继承统一基类 `ViewModelBase`（内含 `INotifyPropertyChanged` 与公共能力）；新增 VM 不得直接继承 `ObservableObject`。

---

## 7. ViewModel 规范

### 7.1 可观察属性

```csharp
[ObservableProperty]
[NotifyPropertyChangedFor(nameof(HasError))]
private string? _errorMessage;

[ObservableProperty]
[NotifyCanExecuteChangedFor(nameof(SaveCommand))]
private bool _isBusy;

public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
```

- **MUST** 用 `[ObservableProperty]` 标注私有字段，不手写 `SetProperty`。
- 派生属性 **MUST** 用 `[NotifyPropertyChangedFor]` 声明依赖；属性体里引用生成属性（`ErrorMessage`），**MUST NOT** 回指字段（触发 `MVVMTK0034`）。
- 影响命令可用性的属性 **MUST** 用 `[NotifyCanExecuteChangedFor]`。
- 集合属性 **MUST** 初始化为 `ObservableCollection<T>`（或 `AvaloniaList<T>`），用 `Add/Remove/Insert` 就地更新，**MUST NOT** 整体替换（会重建列表、丢滚动位置与选中）。
- 可空字符串 **SHOULD** 用 `string.Empty` 初始化，避免绑定到 null。

### 7.2 变化钩子

- 钩子内 **MUST** 只做同步、轻量、无 IO 的事：联动开关、重算文案、刷新状态。
- 需要 IO / 弹窗 / 起进程时 **MUST** 另起 `async Task` 方法，钩子只做判断与触发。
- 写配置文件这类几十字节的同步 IO 允许在钩子里做，失败静默（见 §11）。

### 7.3 命令

```csharp
private bool CanSave() => !IsBusy && CurrentOrder is not null;

[RelayCommand(CanExecute = nameof(CanSave))]
private async Task SaveAsync(CancellationToken token)
{
    IsBusy = true;
    try
    {
        await _orderService.SaveAsync(CurrentOrder!, token);
        StatusMessage = _localizer["Status.Saved"];
    }
    catch (OperationCanceledException) { /* 用户取消，静默退回 */ }
    catch (Exception ex)
    {
        _logger.LogError(ex, "保存失败");
        ErrorMessage = _localizer["Error.SaveFailed"];
    }
    finally { IsBusy = false; }
}
```

- 同步动作用 `[RelayCommand] private void Xxx()`；异步 **MUST** 返回 `Task` 且接收 `CancellationToken`。
- **MUST NOT** 出现 `async void`（事件处理器除外，内部必须 try/catch）。
- 防重复提交 **MUST** 用 `CanExecute` + `[NotifyCanExecuteChangedFor]`，不能只靠界面置灰。
- `OperationCanceledException` **MUST** 单独 catch 并静默退回初始态；其他异常 **MUST** 转成用户可读文案并记录日志。
- 命令命名即行为：`OpenXxx` / `ToggleXxx` / `ApplyXxx` / `ResetXxx`；**MUST NOT** 用 `DoSomething`、`Handle`、`Execute`。

### 7.4 构造与生命周期

- 依赖 **MUST** 构造函数注入并存为只读字段。
- 构造函数 **MUST NOT** 做耗时/IO；初始化放 `InitializeAsync()` 或首次进入时触发。
- 持有 `Timer`、事件订阅、子进程、`CancellationTokenSource` 的 VM **MUST** 实现 `IDisposable`，并挂到应用退出路径（容器释放 / `desktop.Exit`）。
- `Singleton` VM **MUST NOT** 在构造函数中订阅短命对象。

### 7.5 体量控制

- 单个 VM 超过约 1500 行、单个 XAML 超过约 1200 行时，**SHOULD** 拆分：无状态计算 → 服务；可独立面板 → 子 VM；纯数据转换 → Core。
- 继续扩展大文件时 **MUST** 用分节注释归位（`// ===== 关于页 =====`），不零散插入。

---

## 8. View / XAML 规范

### 8.1 绑定

- 每个 `Window` / `UserControl` **MUST** 声明 `x:DataType`；`DataTemplate` 内 **MUST** 再声明一次，否则内部退化为反射绑定。
- 双向绑定 **SHOULD** 显式写 `Mode=TwoWay`；只读展示用 `OneWay` / `OneTime`。
- 命令绑定 **MUST** 用生成的 `XxxCommand`；绑定到不存在的成员属禁止项（编译期即会报错，不得靠关掉编译绑定绕过）。
- 转换 **MUST** 走 `IValueConverter` / `FuncValueConverter` 并在资源中注册；**MUST NOT** 在 XAML 中调用方法或堆多层 `MultiBinding`——能算的都在 VM 算好。

### 8.2 设计令牌（硬约束）

- 颜色、字号、间距、圆角、动效时长 **MUST** 从全局资源取，命名 `{用途}Brush` / `FontSize{级别}` / `Spacing{级别}` / `Radius{级别}` / `Duration{用途}`。
- 视图内十六进制色值、`FontSize="12"` 之类魔法值 **MUST NOT** 出现；确需一次性视觉常量（如窗口外发光渐变）**MUST** 在注释说明原因。
- 资源引用方式与资源寿命匹配：`DynamicResource` 用于**会变**的资源（主题令牌、本地化字符串、可切换配色），`StaticResource` 只用于**不变**的资源（图标几何、转换器实例）。
- 主题切换/配色切换 **MUST** 通过替换资源字典或注入窗口级资源实现，**MUST NOT** 逐个控件改属性。

### 8.3 样式类

- 可复用外观 **MUST** 抽成样式类（小写连字符，可叠加）：`btn` / `btn sm` / `btn primary` / `btn ghost` / `card` / `title` / `desc` / `mono` / `log-line`。
- 全局样式集中放 `App.axaml` 或独立 `Styles/*.axaml`，按 `<!-- ===== 分节 ===== -->` 组织；控件级微调才写局部 `<Style>`。
- 状态类 **MUST** 用 `Classes.xxx="{Binding Bool}"` 绑定，**MUST NOT** 在 code-behind 里 `Classes.Add`。
- 浮层 **MUST** 成对使用「容器 + 内容」两级 class（如 `overlay` / `modal` 及其 `-visible` 变体）；显隐走 class/`Opacity` 过渡，**MUST NOT** 用 `IsVisible=false` 硬切（过渡动画播不出来）。

### 8.4 布局

- **SHOULD** 优先 `Grid` + `Auto`/`*`，避免深层 `StackPanel` 嵌套。
- 水平 `StackPanel` 中的长文本 **MUST NOT** 指望 `TextWrapping`：子元素拿到无限宽度，换行失效，改用 `Grid`（并加注释说明）。
- 间距用 `Spacing` / `Padding` / `Margin`，**MUST NOT** 用空 `Border`/空 `TextBlock` 撑位。
- 硬编码像素只允许出现在「用户可拖拽并记忆」的初值上，且 **MUST** 注释默认值与来源。

### 8.5 图标

- 图标 **MUST** 统一走集中几何资源（`Icon.*` 的 `PathGeometry`，统一坐标系如 16×16），用法：

```xml
<PathIcon Data="{StaticResource Icon.Info}" Width="12" Height="12"
          Foreground="{DynamicResource DimBrush}" />
```

- 新增图标 **MUST**：`x:Key="Icon.Xxx"`、`FillRule="NonZero"`、追加到同一文件并加一行用途注释。
- 环形/挖空图标 **MUST** 用「外圈顺时针 + 内圈逆时针」双路径，不叠两个控件做遮挡。
- **MUST NOT** 在视图里内联 path 字符串，**MUST NOT** 用位图代替矢量图标。

### 8.6 注释与 code-behind 边界

- 超大 XAML **MUST** 用分节注释（`<!-- ==================== 首选项弹窗 ==================== -->`）。
- 注释解释「为什么」而非「是什么」：`<!-- 外层只负责拖动位移，内层保留缩放/淡入过渡 -->`。
- **MUST NOT** 保留被注释掉的旧代码块；历史交给版本控制或设计文档。
- code-behind 仅允许：原生句柄/平台调用、指针拖拽、尺寸位置记忆、焦点管理、隧道阶段按键拦截，以及一行式转调 VM。其余逻辑 **MUST** 进 VM 或 Service。

---

## 9. 本地化

- 资源键 **MUST** 采用 `域.子域.语义` 的 PascalCase，语义完整（`Order.Status.Saved`、`Toast.OpenLinkFailed`），**MUST NOT** 用 `Title1`、`Msg2`。
- XAML 用 `{DynamicResource L.Xxx}`，C# 用注入的 `ILocalizer`（`localizer["Xxx"]` / `localizer.Format("Xxx", arg)`）。
- 带参数文案 **MUST** 用格式化 API + `{0}` 占位符，**MUST NOT** 字符串拼接。
- 所有语言文件 **MUST** 键集完全一致，并在 CI/提交前用脚本校验（缺键会原样显示键名，等同线上故障）。
- XAML 与 ViewModel **MUST NOT** 出现写死的界面文字（注释除外）。
- VM 中缓存的文案快照 **MUST** 在语言切换后刷新：订阅 `LanguageChanged` → 逐项 `OnPropertyChanged`。
- 标签与提示 **SHOULD** 分键（按钮文字 / tooltip / 快捷键说明），避免为改提示动按钮。
- 新增语言键流程：① 所有语言文件同步；② XAML/C# 引用；③ 若被 VM 缓存则挂通知；④ 编译并校验 JSON 合法与键集齐平；⑤ 一眼扫长度（英文/日文易撑破按钮，配合 `TextTrimming`）。

---

## 10. 服务与依赖注入

`App.axaml.cs`（或等价组合根）**MUST** 是唯一组装点：

```csharp
var services = new ServiceCollection();
services.AddSingleton<IUiDispatcher, AvaloniaUiDispatcher>();
services.AddSingleton<IDialogService, FileDialogService>();
services.AddSingleton<IShellService, ShellService>();
services.AddSingleton<ILocalizer, JsonLocalizer>();
services.AddSingleton<ISettingsStore>(new JsonSettingsStore());
services.AddXxxCore(...);          // 各层自带的扩展方法
services.AddSingleton<MainViewModel>();
services.AddSingleton<MainWindow>();
```

- 生命周期：无状态服务 / 根 VM / 主窗口 → `Singleton`；页面级 VM → `Transient`；`HttpClient` → `IHttpClientFactory` 或按需短生命周期；`DbContext`/可释放资源 → `Scoped` 或 `Transient`，禁止长持有。
- 接口与实现 **SHOULD** 同目录；一个文件只放一对小接口 + 实现是允许的紧凑写法。
- 服务方法 **SHOULD** 采用「失败返回 `false` / `null`，不抛异常」的可组合契约（打开链接、打开目录、写调试日志），「怎么提示」留给 VM。
- 用户交互类 IO **MUST** 走服务：选文件 `IDialogService`、开链接/目录 `IShellService`。`Process.Start`、`StorageProvider` **MUST NOT** 出现在 VM。
- 需要走代理/自定义 handler 的 HTTP **MUST** 在 Service 层构造 handler + 短生命周期 `HttpClient`；若长期持有单例 `HttpClient`，**MUST** 保证代理/证书变更能生效。
- **MUST NOT** 出现服务定位器、静态 `Services` 属性、或在 VM 里 `new` 底层对象（值对象/POCO 除外）。
- `ViewLocator`（若使用）**MUST** 通过容器解析 View，**MUST NOT** `Activator.CreateInstance`（否则构造注入失效）。

---

## 11. 配置持久化

- 位置 **MUST** 是平台标准应用数据目录（`{app-data}`），格式建议 JSON（`JsonSerializerDefaults.Web` + `WriteIndented`，UTF-8 无 BOM）。
- 时间语义 **MUST** 明确：`string?` 表示「用户未设置，使用默认」；`0` / `double.NaN` 表示「用默认值」；布尔直接给默认值。每个字段 **MUST** 有一行注释说明默认语义。
- 保存时机 **MUST** 是「变更即存」，不设「应用/保存」按钮；写盘失败静默（只影响下次启动），但 **MUST** 注释说明为何可吞。
- 顺序 **MUST** 是「先写配置 → 再改运行时状态」，保证异常退出后状态一致。
- 反序列化 **MUST** 容错：文件损坏/字段缺失时回落默认值并继续启动，**MUST NOT** 因配置异常启动崩溃。
- 新增一个配置项的清单：
  1. 配置模型加字段（含默认语义注释）；
  2. VM 加 `[ObservableProperty]` + 首帧从存储读取；
  3. 变化钩子写回并保存；
  4. 影响启动逻辑时同步组合根的初始化；
  5. 属设置页时补导航/Tab 映射（选择与恢复两处）；
  6. 补全部语言文案；
  7. 需要迁移时写明「旧字段 → 新字段」兼容策略。

---

## 12. 异步、线程与取消

- 所有 IO / 网络 / 进程 **MUST** 异步；**MUST NOT** 出现 `.Result` / `.Wait()` / `.GetAwaiter().GetResult()`。
- 回 UI **MUST** 走 `Dispatcher.UIThread.Post/InvokeAsync`；VM **SHOULD** 只依赖注入的 `IUiDispatcher`（`Post`/`InvokeAsync`），便于单测；控件与 code-behind 可直接用 `Dispatcher`。
- `ObservableCollection<T>` 的增删改 **MUST** 在 UI 线程（后台取数据 → UI 线程填充）。这是运行时崩溃最常见来源。
- 长任务 **MUST** 可取消：VM 持有 `CancellationTokenSource`，命令接收 token；取消后 **MUST** 清理中间态（状态复位、临时文件删除、无残留输出）。
- 进度 **MUST** 用 `IProgress<T>` 从库层上报，**MUST NOT** 让库层引用 `Dispatcher`。
- VM/UI 侧用默认 `ConfigureAwait(true)`；库层 **MUST** `ConfigureAwait(false)`。
- 低优先级后台任务（日志、埋点）**SHOULD** 用 `DispatcherPriority.Background`。

---

## 13. 错误处理与用户反馈

三条通道，按「用户是否要行动」选择：

| 通道 | 用途 | 要求 |
|---|---|---|
| 轻提示（Toast/横幅） | 一次性结果与失败 | 同文案同级别合并计数；失败类常驻可手动关闭；超出上限先挤掉最旧 |
| 任务日志面板 | 长任务逐步过程 | 每条带等级（成功/警告/错误）与可视样式 class，可复制 |
| 调试日志 | 开发者排查 | `ILogger` 或带上下文前缀的 `Debug.WriteLine`；需要用户回传时落文件 |

- 捕获 **MUST** 收窄（`catch (Exception ex) when (ex is IOException or JsonException)`）；**MUST NOT** 裸 `catch {}`。
- 允许静默的三类：配置写盘、调试日志写盘、可回退的清理动作——且 **MUST** 注释原因。
- 用户可感知的失败 **MUST** 附带动作（重试、打开目录、去设置页），而非只报「失败」。
- 面向用户的文案 **MUST** 是本地化键，**MUST NOT** 直接展示 `ex.Message`；技术细节放可展开的 detail 区或日志。
- 顶层兜底 **MUST** 存在：未处理异常至少写入日志，避免静默退出。

---

## 14. 自定义控件与动画

- 依赖属性 **MUST** 用 `StyledProperty<T>` / `DirectProperty<T>` + `AvaloniaProperty.Register<TOwner, T>(...)`，并由 `GetValue/SetValue` 包装；**MUST NOT** 用普通 CLR 属性冒充可绑定属性。
- 首次初始化 **MUST** 放在 `OnAttachedToVisualTree` 并加 `_initialized` 守卫，避免模板重建时重播动画。
- 动画 **SHOULD** 优先 `Transitions`；布局类属性（高度/列宽）无法插值时，才逐帧写入，并要求：
  1. 逐帧前取 `token = ++_animationToken`，循环内检测变化立即退出（快速连点不打架）；
  2. 动画期间 `ClipToBounds = true`，结束恢复；
  3. 中断/失败 **MUST** 落终态并记录日志，不能把内容吃掉。
- 自绘控件 **MUST** 从主题资源解析画笔，取不到时回退到常量默认配色，**MUST NOT** 把颜色写死在渲染方法里。
- 时间/尺寸相关常量应集中在控件内部字段或资源中，便于整体调参。

---

## 15. 窗口、浮层与托盘（桌面外壳）

- 常驻型应用关闭主窗口默认收进托盘（`ShutdownMode.OnExplicitShutdown`），真正退出走显式 `Exit()`（置退出标志后 `Shutdown()`）；托盘不可用时退回 `OnMainWindowClose`，避免孤儿进程。
- 常驻资源（子进程、托盘图标、DI 容器）**MUST** 在退出回调释放。
- 浮层打开 **MUST** 把焦点移入宿主，关闭后交还窗口；`Esc` **MUST** 逐层收起（走统一命令，不各写一套）。
- 编辑器类窗口 **SHOULD NOT** 设 `Owner`（主窗口最小化会连带隐藏），改为记忆自身位置尺寸，越界时回退居中。
- 窗口级快捷键 **MUST** 走 `Window.KeyBindings` 并复用既有命令；会被输入框吞掉的键 **MUST** 改用隧道 `KeyDown` + 焦点守卫。

---

## 16. 性能约定

- **属性变更风暴**：批量更新 **MUST** 用「抑制标志 + 末尾统一通知」，**MUST NOT** 在循环里逐个触发重算/重绘。
- **本地化切换**：资源字典 **SHOULD** 整本替换（`MergedDictionaries` 换位），**MUST NOT** 逐键增删（N 键 ≈ 2N 次资源广播，界面会明显卡顿）。
- **列表**：长列表 **MUST** 使用虚拟化容器（`ListBox` / `ItemsControl` + `VirtualizingStackPanel`），**MUST NOT** 把上千项塞进 `StackPanel`。
- **渲染**：优先矢量图标与 `PathIcon`；大图 **MUST** 预缩放，避免每帧缩放解码。
- **网络/磁盘**：同一份数据 **MUST NOT** 在短时间内重复拉取；需要缓存时写明失效策略。

---

## 17. 测试与验证

- 测试工程 **MUST** 只覆盖纯逻辑（Core / Media / Ai）；UI 行为不进正式测试工程，改用 `.tmp/` 探针 + 人工清单。
- 测试命名 **MUST** 为 `被测方法_条件_期望`（`IsNewer_ReturnsFalseWhenEitherSideUnparsable`），不使用无信息量名称。
- 涉及文件/网络的测试 **MUST** 使用隔离临时目录（`TestWorkspace` 之类）并在结束时清理，**MUST NOT** 触碰用户真实目录。
- 时间、随机、环境变量等外部输入 **MUST** 可注入，禁止直接读 `DateTime.Now` 做断言。
- Headless/渲染类实验 **MUST** 放 `.tmp/`，验证完即清理，不提交。
- 提交前验证顺序：**编译（0 警告）→ 测试全绿 → 人工走改动路径（含语言切换、窄窗口、取消操作）→ 清理 `.tmp/out`**。

---

## 18. 提交与文档

- 提交信息 **MUST** 为 `type(scope): 中文描述`；`type` ∈ `feat` / `fix` / `refactor` / `docs` / `chore` / `test`，`scope` 为模块名。
- 一个提交 **MUST** 只做一件事；重构与功能 **MUST** 分开（不可分割时在正文说明）。
- 用户可见改动 **SHOULD** 同步设计/体验文档（现状 → 做法 → 验收）；未完成项进待办清单。
- 新增对外约定（服务接口、配置字段、语言键前缀、公共资源键）**MUST** 同步更新本文或对应设计文档。
- **MUST NOT** 把临时产物、日志、个人配置、`.tmp/` 内容提交进版本库。

---

## 19. 提交前自检清单

1. 所有 XAML 是否都有 `x:DataType`，编译是否 0 警告？
2. 是否新增硬编码颜色/字号/界面文字？
3. 所有语言文件键集是否一致、长度是否放得下？
4. 新属性是否挂了 `NotifyPropertyChangedFor` / `NotifyCanExecuteChangedFor`？
5. 异步命令是否接收 `CancellationToken`，取消后状态是否复位、临时文件是否清理？
6. `ObservableCollection` 的修改是否都在 UI 线程？
7. 失败路径是否给了用户动作或日志，而不是静默吞掉？
8. 新配置项是否「变更即存」并在启动时恢复、损坏时能回落默认？
9. 新服务是否在组合根注册、VM 是否只依赖接口？
10. code-behind 是否只有 UI 行为，没有业务分支？
11. 浮层是否沿用成对 class、`Esc` 能否关闭、焦点是否归还？
12. 长列表是否虚拟化，批量更新是否合并通知？
13. `.tmp/` 是否清理，`git status` 是否干净？
14. 文档与提交信息是否同步？
15. 编译产物是否输出到 `.tmp/out`（避免 exe 被运行中实例占用）？

---

## 附录 A：项目适配清单

新项目接入时，按下表把占位符替换为本项目取值，**只改变量、不改规则**：

| 占位符 | 含义 | 填写示例 |
|---|---|---|
| `{Project}` | 解决方案名 | `Contoso` |
| `{App}` | 桌面外壳程序集（AssemblyName） | `Contoso.Desktop` |
| `{Root}` | 根命名空间 | `Contoso` |
| `{Domain}` | 业务域名词 | `Order` |
| `{app-data}` | 平台配置目录 | `%AppData%\Contoso` |

落地步骤（建议一次性做完并写进 README）：

1. **固化基线**：`csproj` 打开可空/编译绑定，写死 `<Version>` 唯一来源；多项目仓库加 `Directory.Build.props` + 中央包管理。
2. **固化令牌**：把项目实际使用的画刷/字号/间距/圆角键名列一份到本文 §8.2 下方（或链接 `Styles/Tokens.axaml`），评审时对照。
3. **固化语言键前缀**：为每个模块分配顶层前缀（`Order.*`、`Toast.*`、`Tray.*`），写进 §9。
4. **固化服务清单**：把组合根实际注册列表贴到 §10 示例旁，注明生命周期，避免「新服务漏注册」。
5. **写脚本**：语言键齐平校验、`.tmp` 清理、构建到 `.tmp/out`，三条脚本放 `scripts/` 或文档附录。
6. **建立例外清单**：确实无法令牌化的位置（第三方控件、一次性视觉常量）逐条登记，控制数量，新的例外需评审。

---

## 附录 B：反模式速查

| 反模式 | 问题 | 正确做法 |
|---|---|---|
| 视图里写 `#1E90FF` / `FontSize="12"` | 换主题/配色要逐处改 | 用 `{DynamicResource}` 令牌 |
| `Text="{Binding Foo}"` 无 `x:DataType` | 反射绑定，改名不报错 | 声明 `x:DataType`，保持编译绑定 |
| VM 内 `new HttpClient()` 长期持有 | 代理/证书变更不生效 | 走 Service，短生命周期或 `IHttpClientFactory` |
| VM 内 `Process.Start` / `StorageProvider` | 不可测试、违反分层 | 走 `IShellService` / `IDialogService` |
| `App.Services.GetRequiredService<T>()` | 隐式依赖、单测困难 | 构造函数注入 |
| 后台线程直接 `Collection.Add` | 随机崩溃 | `IUiDispatcher.Post` 在 UI 线程改集合 |
| `async void` 业务方法 | 异常逃逸、进程崩溃 | 返回 `Task`，事件处理器内部 try/catch |
| 循环里逐项赋值 + 逐项重算 | 界面卡顿、CPU 飙高 | 抑制标志 + 末尾统一通知 |
| 集合属性整体 `new ObservableCollection` | 列表重建、丢选中与滚动 | 就地 `Add/Remove/Clear` |
| 语言切换逐键增删资源 | 2N 次广播，明显卡顿 | 整本字典替换 |
| `catch { }` | 故障无痕、难排查 | 收窄异常 + 日志 + 用户提示 |
| 巨型 VM（数千行） | 阅读/合并成本高 | 服务 / 子 VM / Core 三层拆分 |

---

## 附录 C：常用命令模板

```powershell
# 构建到隔离目录（避免可执行文件被运行中实例占用）
dotnet build src/{App}/{App}.csproj -o .tmp/out

# 运行测试
dotnet test tests/{Project}.Tests/{Project}.Tests.csproj

# 校验语言文件 JSON 合法且键集齐平（缺键打印 MISSING）
cd src/{App}/Localization
$sets = @{}; foreach ($f in Get-ChildItem Strings.*.json) {
  $sets[$f.Name] = (Get-Content $f.FullName -Raw | ConvertFrom-Json).PSObject.Properties.Name
}
($sets.Values | ForEach-Object { $_ }) | Sort-Object -Unique | ForEach-Object {
  $k = $_; $lack = $sets.Keys | Where-Object { $sets[$_] -notcontains $k }
  if ($lack) { "MISSING [$k] in $($lack -join ',')" }
}

# 收尾清理
Remove-Item -Recurse -Force .tmp/out
```

