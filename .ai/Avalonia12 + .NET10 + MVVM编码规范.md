# Avalonia 桌面应用编码规范（.NET 10 · Avalonia 12 · MVVM · 跨平台）

> 性质：**通用模板**，可直接用于任何 Avalonia + CommunityToolkit.Mvvm 桌面项目。
> 文中占位符：`{App}` 桌面外壳程序集名，`{Root}` 根命名空间，`{Domain}` 业务域（如 `Order`），`{app-data}` 平台应用数据目录。替换方法见 [附录 A](#附录-a项目适配清单)。
> 标注：**MUST** 强制、**SHOULD** 推荐、**MUST NOT** 禁止。评审时可直接引用条款编号。

---

## 1. 范围

覆盖：目录结构与依赖方向、命名、MVVM 分层、ViewModel/XAML 写法、原型还原、本地化、依赖注入、配置持久化、异步与线程、错误反馈、自定义控件、**跨平台规范**、性能、测试、提交规范。

不覆盖：产品需求定义、CI/CD 流水线细节、发布打包的商店审核流程。

---

## 2. 五条总原则

1. **绑定必须编译**：XAML 全部 CompiledBinding，绑定名/类型错误在编译期暴露，不留给运行时。
2. **视觉必须令牌化**：颜色、字号、间距只从全局资源取，视图里不写魔法值。
3. **依赖必须注入**：ViewModel 不 `new` 服务、不用服务定位器，一律构造函数注入。
4. **失败必须落地**：要么给用户可操作提示，要么在日志留痕；禁止静默 `catch {}`。
5. **原型必须遵循**：存在原型界面时，原型是 UI 的唯一真相源。未经确认不得改变布局、配色、文案、控件构成；无法还原的差异必须报告，不得静默处理。

其余条款都是这五条推论。第 2 条与第 5 条不冲突：原型的色值/尺寸经提取后成为令牌，视图仍不写魔法值。

---

## 3. 解决方案结构与依赖方向

```
{Project}/
├── src/
│   ├── {App}/              # 唯一含 UI 的程序集；AssemblyName 可单独设置
│   │   ├── Assets/         # 图片、字体等资源（含 logo.svg 派生的 logo.ico，见 §8.5.2）
│   │   ├── Controls/       # 自定义控件
│   │   ├── Converters/     # IValueConverter
│   │   ├── Localization/   # 本地化实现 + Strings.*.json
│   │   ├── Services/       # IO / 对话框 / 平台调用 / 配置存储
│   │   │   └── Platform/   # 平台特定实现（§17.10）
│   │   ├── Styles/         # 主题资源、兜底图标几何（常规图标走 FluentIcons，见 §8.5）
│   │   ├── ViewModels/
│   │   └── Views/          # MainWindow 外壳 + Pages/ 一页一个 UserControl（§7.5）
│   ├── {Project}.Core/     # 纯领域模型与纯计算（零 UI、零 IO、零平台分支）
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

### 4.1 工程基线（MUST）

| 组件 | 版本 | 说明 |
|---|---|---|
| .NET SDK | **10.0.100** | 由仓库根 `global.json` 固定，`rollForward: latestFeature` |
| Avalonia | **12.1.4** | UI 框架 |
| CommunityToolkit.Mvvm | **8.4.2** | MVVM 源生成 |
| SkiaSharp | **4.154.0** | 渲染/图像；`Svg.Skia` 运行期由 Avalonia 承载（§8.5.2） |

- SDK 版本 **MUST** 由仓库根 `global.json` 固定，禁止依赖机器默认 SDK：

```json
{
  "sdk": {
    "version": "10.0.100",
    "rollForward": "latestFeature"
  }
}
```

- 上表版本 **MUST** 与 `Directory.Packages.props` 保持一致；升级 **MUST** 单独提交并全量编译 + 冒烟（§4.2 条款同样适用）。
- 其余包版本 **MUST** 集中管理，不在单个 `csproj` 里散写。

### 4.2 项目配置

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
- 图标库 **SHOULD** 使用 `FluentIcons.Avalonia`（MIT，2.1.x 对应 Avalonia 12），版本随 Avalonia 主版本匹配，用法与兜底规则见 §8.5。
- 应用品牌图标 **MUST** 由唯一一份 SVG 现渲染（`Svg.Skia`，见 §8.5.2），**MUST NOT** 另存 PNG/几何副本；发布 exe 的 `.ico` 也由脚本从同一 SVG 生成。
- 包版本集中管理（`Directory.Packages.props` + 中央包管理）**SHOULD** 在多项目仓库中启用。
- 警告视为错误、可空上下文、分析器等级 **SHOULD** 在 `Directory.Build.props` 统一，避免"我这编译是干净的"式分歧。
- 跨平台项目 **SHOULD** 在 `Directory.Build.props` 声明 `RuntimeIdentifiers`（见 §17.1），并统一 `SupportedOSPlatformVersion`，避免各 csproj 各写一套。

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
| 平台实现 | `{平台}XxxService` | `WindowsShellService`、`MacShellService`、`LinuxShellService`（§17.10） |
| 自定义控件 | 名词，不加 `Control` 后缀 | `CollapsePanel`、`ThinBar` |
| 转换器 | `XxxConverter` | `BoolToOpacityConverter` |
| 命令 | `XxxCommand`（源生成产物） | `SaveCommand`、`CheckUpdateCommand` |
| 可观察字段 | `_camelCase` + `[ObservableProperty]` | `_isBusy`、`_selectedOrder` |
| 私有字段 | `_camelCase` | `_settings`、`_logger` |
| XAML `x:Name` | PascalCase | `SearchBox` |
| 资源键 | 语义 + 类型后缀 | `AppPrimaryBrush`、`FontSizeBody`、`Icon.SpecialGlyph`（仅兜底几何，见 §8.5；品牌 Logo 不走几何资源，见 §8.5.2） |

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
- 平台分支 **MUST NOT** 出现在 ViewModel / View；平台差异收敛在 Service 层（§17.10）。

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
- 写配置文件这类几十字节的同步 IO 允许在钩子里做，失败静默（见 §12）。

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
- **多页面应用 MUST 一页一个 UserControl**，放在 `Views/Pages/`，主窗口只保留外壳（标题栏 / 侧栏 / 内容宿主 / 浮层）与 `DataTemplate` 映射；**MUST NOT** 把页面内容内联在 `MainWindow.axaml` 的 `DataTemplate` 里（本项目曾因此单文件涨到 868 行，拆分后主窗口 198 行、单页最大 203 行）。
- 页面根元素 **MUST** 显式设 `Background="{StaticResource BgApp}"`：窗口是透明的（§16.1），页面自身不铺底会透出桌面。
- 页面专属的指针/尺寸换算等交互 **MUST** 落在该页面的 code-behind（如 `EditorPage.axaml.cs`），**MUST NOT** 堆回 `MainWindow.axaml.cs` 再用 `GetVisualDescendants` 跨页查找控件。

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
- 资源引用方式与资源寿命匹配：`DynamicResource` 用于**会变**的资源（主题令牌、本地化字符串、可切换配色），`StaticResource` 只用于**不变**的资源（兜底图标几何、转换器实例）。
- 主题切换/配色切换 **MUST** 通过替换资源字典或注入窗口级资源实现，**MUST NOT** 逐个控件改属性。
- 原型给出的色值/字号/尺寸属于设计令牌的来源，落地时按本节提取为键，不在视图内直接写数值。
- 字体族 **MUST** 走令牌 `FontFamilyDefault` 等，**MUST NOT** 在视图里写死字体名；跨平台字体回退规则见 §17.4。

#### 8.2.1 窗口表面层级（Elevation）

> 统一窗口样式，避免暗色/亮色下多个窗口视觉上混在一起。层级 **MUST** 用令牌表达，**MUST NOT** 由每个窗口自行“亮一梯度/暗一梯度”临时调色。

- 窗口与浮层 **MUST** 使用统一的表面层级令牌，按「越靠近用户、层级越高」分配。至少包含：

| 令牌 | 用途 | 暗色（越上层越亮） | 亮色（越上层越亮/靠阴影） |
|---|---|---|---|
| `BgApp` | 主窗口 / 页面基准表面 | `#1B1D21` | `#FFFFFF` |
| `BgRaised` | 子窗口 / 工具窗口 / 卡片 | `#24272C` | `#F7F8FA` |
| `BgOverlay` | 模态对话框 / 菜单 / 浮层 | `#2D3137` | `#EEF0F4` |
| `StrokeDefault` | 窗口/卡片描边 | 低对比描边 | 低对比描边 |
| `ShadowWindow` | 子窗口/浮层阴影 | 更深、更散 | 更浅、更聚 |
| `ScrimOverlay` | 模态遮罩 | 半透明黑 | 半透明黑/白 |

- 相邻表面明度差 **SHOULD** 控制在 4%–8%；**MUST NOT** 只靠明度差区分窗口，**MUST** 同时使用 1px 边框/内描边、阴影或遮罩中的至少一种。
- 窗口类型映射 **MUST** 固定：
  - 主窗口：`BgApp`
  - 普通子窗口 / 工具窗口：`BgRaised` + `StrokeDefault`
  - 模态对话框：`ScrimOverlay` 遮罩 + `BgOverlay` + `ShadowWindow`
  - 菜单 / 浮层 / Tooltip：`BgOverlay` + `ShadowWindow`
  - 非活动窗口：可降低饱和度/对比，但正文对比度仍 **MUST** ≥ 4.5:1
- 可访问性：正文对比度 **MUST** ≥ 4.5:1，非文本控件 **MUST** ≥ 3:1；焦点态 **MUST** 明显，**MUST NOT** 只靠背景微差。
- 窗口基础样式 **MUST** 统一：标题栏高度、按钮位置、圆角、边框、分隔线、内边距、拖拽区域、最大化/最小化状态；跨平台自绘标题栏按 §16.1 与 §17.6。
- 主题切换 **MUST** 通过替换资源字典实现（§8.2），**MUST NOT** 逐窗口改属性。
- 验收 **MUST** 覆盖：多显示器、低亮度屏、系统暗色/亮色切换、非活动窗口、模态叠层；相邻窗口截图对比不得出现“混在一起”。

### 8.3 样式类

- 可复用外观 **MUST** 抽成样式类（小写连字符，可叠加）：`btn` / `btn sm` / `btn primary` / `btn ghost` / `card` / `title` / `desc` / `mono` / `log-line`。
- 全局样式集中放 `App.axaml` 或独立 `Styles/*.axaml`，按 `<!-- ===== 分节 ===== -->` 组织；控件级微调才写局部 `<Style>`。
- 状态类 **MUST** 用 `Classes.xxx="{Binding Bool}"` 绑定，**MUST NOT** 在 code-behind 里 `Classes.Add`。
- 浮层 **MUST** 成对使用「容器 + 内容」两级 class（如 `overlay` / `modal` 及其 `-visible` 变体）；显隐走 class/`Opacity` 过渡，**MUST NOT** 用 `IsVisible=false` 硬切（过渡动画播不出来）。

### 8.4 布局

- **SHOULD** 优先 `Grid` + `Auto`/`*`，避免深层 `StackPanel` 嵌套。
- 水平 `StackPanel` 中的长文本 **MUST NOT** 指望 `TextWrapping`：子元素拿到无限宽度，换行失效，改用 `Grid`（并加注释说明）。
- 间距用 `Spacing` / `Padding` / `Margin`，**MUST NOT** 用空 `Border`/空 `TextBlock` 撑位。
- 硬编码像素只允许出现在「用户可拖拽并记忆」的初值上，且 **MUST** 注释默认值与来源；原型明确标注的固定尺寸同样受此约束——提取为令牌或至少注释来源，不视为可豁免的魔法值。

### 8.5 图标（优先 FluentIcons）

- 图标 **MUST** 优先使用 **Fluent UI System Icons**：NuGet 包 `FluentIcons.Avalonia`（MIT，2.1.x 对应 Avalonia 12，支持 `net10.0`），统一走 `FluentIcon` / `SymbolIcon` 控件，**MUST NOT** 默认手绘 `PathGeometry`：

```xml
<!-- 根节点声明一次命名空间 -->
xmlns:ic="using:FluentIcons.Avalonia"

<!-- 常规界面图标：Icon + IconSize 网格 -->
<ic:FluentIcon Icon="ArrowLeft" IconVariant="Regular" IconSize="Size32"
               Foreground="{DynamicResource TextBodyBrush}" />

<!-- 小尺寸/菜单图标：Symbol 枚举，16×16 网格 -->
<ic:SymbolIcon Symbol="Calendar" IconVariant="Regular"
               FontSize="{StaticResource FontSizeBody}"
               Foreground="{DynamicResource TextBodyBrush}" />
```

- 选型：`FluentIcon` 用于常规界面（`Icon` 属性 + `IconSize`）；`SymbolIcon` 用于需要与 Segoe Fluent Icons 度量对齐的菜单/工具条小图标（`Symbol` 枚举，无 `IconSize`，尺寸由 `FontSize` 决定）。
- 图标名 **MUST** 以官方画廊（<https://davidxuang.github.io/FluentIcons/>）核对后填写，**MUST NOT** 凭记忆写枚举值；拼错在编译期报错，禁止改用反射或字符串兜底。
- 包版本 **MUST** 由 `Directory.Packages.props` 集中管理；升级 **MUST** 与 Avalonia 主版本匹配（2.1.x ↔ Avalonia 12），单独提交并全量编译 + 冒烟（§4）。
- 尺寸 **MUST** 走 `IconSize` 枚举或 `FontSize{级别}` 令牌，颜色 **MUST** 用 `Foreground` + 主题画笔；视图里 **MUST NOT** 堆 `Width`/`Height`/十六进制色值。
- 同一动作全应用 **MUST** 使用同一图标；仅图标按钮 **MUST** 补 `ToolTip.Tip` 或自动化名称，破坏性操作（删除、卸载、清空）**MUST** 同时有文本或确认。
- 跨平台 **MUST** 使用 `Regular` / `Filled` 变体；据包文档，`Color` 变体在 SkiaSharp 2 渲染环境（macOS / WebAssembly）可能失效，功能图标不得依赖它。
- **兜底**：仅当 Fluent 图标集确实没有合适图形（挖空/多色特殊图形、品牌标识）时，才允许本地 `Icon.*` 几何资源：

```xml
<PathIcon Data="{StaticResource Icon.SomeSpecialGlyph}" Width="16" Height="16"
          Foreground="{DynamicResource TextBodyBrush}" />
```

- 兜底图标 **MUST**：`x:Key="Icon.Xxx"`、`FillRule="NonZero"`、追加到同一文件并加一行用途注释；环形/挖空 **MUST** 用「外圈顺时针 + 内圈逆时针」双路径，不叠两个控件做遮挡。
- **MUST NOT** 在视图里内联 path 字符串，**MUST NOT** 用位图代替矢量图标，**MUST NOT** 用 emoji 充当图标。
- **品牌标识例外**：应用 Logo **MUST NOT** 手抄成几何资源（必然与设计稿漂移），改为由唯一 SVG 渲染，见 §8.5.2；`Window.Icon` / `TrayIcon.Icon` / exe 资源只接受位图，该处位图不算违反本条的「位图代替矢量」。
- 存量手绘图标 **SHOULD** 在触碰该界面时迁移到 FluentIcons；新增图标一律走 FluentIcons，不再扩大几何资源文件。

#### 8.5.1 本项目落地约定（`FluentIcons.Avalonia` 2.1.345 已接入）

- 版本由 `Directory.Packages.props` 集中管理（`<PackageVersion Include="FluentIcons.Avalonia" Version="2.1.345" />`），**MUST NOT** 在 csproj 里单独写版本。
- 命名空间：视图根节点声明一次 `xmlns:ic="using:FluentIcons.Avalonia"`；`App.axaml` 里给样式选择器用 `ic|SymbolIcon.icon` 这种带命名空间前缀的写法（默认命名空间只认 Avalonia 自身类型）。
- 图标名 **MUST** 先核对再写：`Enum.GetNames(typeof(FluentIcons.Common.Symbol))` 反射（离线可用）或官方画廊；**MUST NOT** 凭记忆拼写，也不要把 SVG `d` 路径重新抄成几何资源。
- 尺寸 **MUST** 走令牌 `FsIcon`（14，定义在 `Styles/Tokens.axaml`），**MUST NOT** 写字面量：按钮内图标用 `Classes="icon"`，侧栏导航用 `Classes="nav-icon"`，两类样式集中在 `Styles/App.axaml` 的「图标」分节。
- 颜色 **MUST** 由样式统一绑定父按钮前景（`Foreground="{Binding $parent[Button].Foreground}"`），从而自动跟随 hover / active / disabled；**MUST NOT** 在图标控件上写死 `Foreground` 或十六进制色值。
- 按钮「图标 + 文字」**MUST** 用统一容器 `StackPanel Classes="btn-content"`（已封装水平排列、`SpacingXs` 间距、垂直居中），**MUST NOT** 在每处重复写 `Orientation` / `Spacing`：

```xml
<Button Classes="sm" Command="{Binding AddFilesCommand}">
  <StackPanel Classes="btn-content">
    <ic:SymbolIcon Classes="icon" Symbol="Add" />
    <TextBlock Text="{DynamicResource L.Action.Add}" />
  </StackPanel>
</Button>
```

- 图标语义 **MUST** 与动作一致且全应用唯一：添加 → `Add`、开始/执行 → `Play`、取消 → `DismissCircle` / `Dismiss`、删除/卸载 → `Delete`、打开目录 → `FolderOpen`、应用/确认 → `Checkmark`、恢复默认 → `ArrowReset`、导出 → `ArrowExportUp`、安装 → `ArrowDownload`、清理 → `Broom`。分段筛选类按钮（如预览页 RGB / Alpha / Mask）**MAY** 不配图标，避免三个图标在小按钮里互相干扰。
- 数据驱动图标（导航、类型标识等）**MUST** 让 ViewModel 只暴露语义枚举（本项目为 `NavIcon`），由 `Converters/NavIconToSymbolConverter` 映射到 `Symbol`；ViewModel **MUST NOT** 引用 `FluentIcons.*` 类型，**MUST NOT** 返回图标字符。新增导航页时同步三处：`NavIcon` 枚举值、转换器分支、`MainViewModel` 构造传参——漏配会落到中性图形 `Symbol.Circle`，不允许出现空图标位。
- **MUST NOT** 用 Unicode 字符充当图标（`✕ ＋ → ↑ ↓ ‹ › ✓ ⊗` 等）；触碰既有界面时一并替换为 `SymbolIcon`（本项目轻提示的 `✕` 已改为 `Symbol="Dismiss"`）。
- **例外**：窗口外壳的最小化 / 最大化 / 还原 / 关闭按钮 **MUST** 继续使用 16×16 画布内的 `Path` 几何——最大化/还原需 code-behind 按 `WindowState` 切换 `MaxIcon` / `RestoreIcon` 可见性，且要与系统标题栏度量对齐。这类按钮不迁 FluentIcons，不计入违规。

#### 8.5.2 应用图标：一份 `logo.svg` 派生到四处（本项目已落地）

> 品牌标识走 §8.5 的兜底场景，但**不手抄几何**：`.res/logo.svg` 是唯一真源，标题栏 / 窗口 / 托盘 / 发布 exe 全部由它派生。

- 源文件 **MUST** 只有一份（本项目 `.res/logo.svg`）；**MUST NOT** 在 `Styles/` 再追加 `Icon.AppLogo` 之类副本——两份必然漂移（本项目已删除 50 行的 `Styles/Logo.axaml`）。
- SVG **MUST** 以 `EmbeddedResource` + `LogicalName` 打包，**MUST NOT** 用 `AvaloniaResource`：前者只依赖 `Assembly.GetManifestResourceStream`，单测无需初始化 Avalonia 平台就能断言渲染结果（本项目 `A16`）。

```xml
<EmbeddedResource Include="..\..\.res\logo.svg" Link="Assets\logo.svg"
                  LogicalName="{App}.Assets.logo.svg" />
```

- 渲染入口 **MUST** 收敛到一个静态类（本项目 `Services/AppIcon.cs`），只对外暴露 `RenderPng(edge)` / `CreateBitmap(edge)` / `CreateWindowIcon(edge)` / `Logo`；**MUST NOT** 让视图或 VM 各自 `new SKSvg()`。
- 渲染 **MUST** 按 `picture.CullRect` 缩放并平移（`Scale(edge / cull.Width, edge / cull.Height)` + `Translate(-cull.Left, -cull.Top)`），**MUST NOT** 直接 `DrawPicture`：SVG 的 `viewBox` 常与画布尺寸不一致，不缩放会留白或溢出。
- 同一尺寸 **MUST** 缓存渲染结果（本项目 `ConcurrentDictionary<int, byte[]>`）：一次启动内标题栏 / 窗口 / 托盘各要一份，重复解析纯属浪费。
- 渲染尺寸 **SHOULD** 高于显示尺寸：标题栏 20px 显示用 64px 渲染，高分屏缩放更干净；窗口 64、托盘 32。
- 四处 **MUST** 同源，不允许哪一处「先凑合」：

| 位置 | 取法 |
|---|---|
| 标题栏品牌区 | `Source="{x:Static svc:AppIcon.Logo}"`（`xmlns:svc="using:{App}.Services"`） |
| 窗口 / 任务栏 | 构造里 `Icon = AppIcon.CreateWindowIcon(64)` |
| 托盘 | `AppIcon.CreateWindowIcon(32)`，失败仍按 §16 降级 |
| 发布 exe | `<ApplicationIcon>Assets\logo.ico</ApplicationIcon>` |

- exe 图标 **MUST** 由脚本从同一份 SVG 生成（本项目 `dotnet run build/IconGen.cs` → `Assets/logo.ico`，含 16/24/32/48/64/128/256 七档 PNG 帧），**MUST NOT** 另找一张 PNG 手转 ico；改了 SVG **MUST** 重跑脚本并提交新的 `logo.ico`，否则别的机器上会出现「界面新、exe 旧」。
- 图标装配失败 **MUST NOT** 被静默吞掉：托盘侧可降级（§16，记日志并关闭托盘），窗口侧属随包资源，渲染异常就让启动失败、在冒烟阶段暴露，**MUST NOT** 悄悄退回系统默认图标当作没事。

```csharp
// 系统外壳只吃位图：SVG 现渲染，而不是往仓库里再塞 PNG
using var svg = new SKSvg();
svg.Load(stream);                              // stream 来自嵌入资源
canvas.Scale(edge / cull.Width, edge / cull.Height);
canvas.Translate(-cull.Left, -cull.Top);
canvas.DrawPicture(svg.Picture!);
```

- 包版本 **MUST** 集中在 `Directory.Packages.props`（本项目 `Svg.Skia` 3.0.0）。该包编译于 SkiaSharp 3.116，运行期由 Avalonia 的 4.x 承载（工程基线 SkiaSharp 4.154.0）；纯图形路径实测可用，但 SVG 一旦含 `<text>`，**MUST** 先验证 HarfBuzz 对齐再合入。

### 8.6 注释与 code-behind 边界

- 超大 XAML **MUST** 用分节注释（`<!-- ==================== 首选项弹窗 ==================== -->`）。
- 注释解释「为什么」而非「是什么」：`<!-- 外层只负责拖动位移，内层保留缩放/淡入过渡 -->`。
- **MUST NOT** 保留被注释掉的旧代码块；历史交给版本控制或设计文档。
- code-behind 仅允许：原生句柄/平台调用、指针拖拽、尺寸位置记忆、焦点管理、隧道阶段按键拦截，以及一行式转调 VM。其余逻辑 **MUST** 进 VM 或 Service。原生句柄/平台调用 **MUST** 收敛在 `Services/Platform/`（§17.10），code-behind 只做一行转发。

---

## 9. 原型还原规范

> 适用范围：当项目中存在原型界面（Figma / Sketch / Axure / 设计稿截图 / HTML 原型 / 需求文档附图）时，本节全部强制生效。

### 9.1 原型优先

- 原型是 UI 的**唯一真相源**。存在原型时，冲突优先级为：**原型 > 本规范视觉条款 > 框架默认 > 开发者偏好**。
- 任何与原型冲突的"优化"（更现代、更简洁、更统一）**MUST NOT** 直接实施，只能以文字建议形式提交，由人决定。
- 原型中的占位元素（示例表格数据、示例头像、示例空状态）**MUST** 保留其占位意图，不得当作"假数据"删除。

### 9.2 编码前：结构拆解

- 动手写 XAML 前 **MUST** 先完整解析原型，产出「界面结构拆解」（模板见 [附录 B.1](#附录-b原型结构拆解与差异报告模板)）并确认。
- **MUST NOT** 边看边猜、边写边改；结构未确认前不进入编码。
- 原型中模糊、缺失、歧义的部分（如某状态样式、悬停/禁用态、暗色模式、窄窗口形态、**各平台差异**）**MUST** 列为问题清单向用户确认，**MUST NOT** 自行补全。

### 9.3 布局与尺寸

- 层级结构 **MUST** 与原型一致：原型中的分组/容器（侧边栏、主区域、状态栏）必须在 XAML 中有对应容器，**MUST NOT** 把控件平铺。
- 控件相对位置、对齐方式、横纵向排列顺序 **MUST** 与原型一致。
- 原型明确标出的间距、边距、宽高 **MUST** 按数值实现，容差 ≤ 2px（比例缩放除外）；固定数值按 §8.2 提取为令牌或注释来源。
- 原型未标数值时 **SHOULD** 按视觉比例推算，并在 XAML 注释中标注推算依据（`<!-- 按原型 1:1 推算 -->`）。
- 布局实现手段遵循 §8.4：优先容器（`Grid` 行列、`DockPanel`、`StackPanel`），仅当原型是自由画布且容器无法表达时才允许 `Canvas`，并注明原因。

### 9.4 颜色、字体、圆角、阴影

- 原型中的颜色 **MUST** 提取为资源键（§8.2），命名语义化（`Brush.Primary`、`Brush.Surface.Card`），**MUST NOT** 在控件上硬编码十六进制。
- 字号、字重、行高、字间距 **MUST** 与原型一致；字体族以项目既有资源为准，**MUST NOT** 自行引入新字体；跨平台回退按 §17.4。
- 圆角、描边宽度、阴影参数 **MUST** 与原型一致；原型未提供阴影时 **MUST NOT** 添加。
- 窗口表面层级 **MUST** 按 §8.2.1 的 `BgApp` / `BgRaised` / `BgOverlay` 分配，**MUST NOT** 为还原某个窗口临时改背景色。

### 9.5 图标与素材

- 图标 **MUST** 优先使用原型导出的资源；有对应 Fluent 图标时按 §8.5 走 `FluentIcon` / `SymbolIcon`。
- 原型未导出、Fluent 也无合适图形时 **SHOULD** 使用项目既有图标库中语义最接近者，并在差异报告中注明替换原因。
- 应用品牌 Logo **MUST NOT** 按原型导出图重画一份：原型给的是效果图，落地按 §8.5.2 从 `.res/logo.svg` 渲染，标题栏与系统外壳（窗口 / 托盘 / exe）共用同一份。
- **MUST NOT** 用 emoji、文字或临时占位图形替代图标。

### 9.6 文案

- 文案 **MUST** 逐字复制原型，包括标点、大小写、空格、单位、省略号；**MUST NOT** "润色"、翻译或改写。
- 原型中为英文的文案保持英文，为中文的保持中文；**MUST NOT** 统一语言。
- 界面文案仍按 §10 走本地化键；原型文案是对应键的取值来源。

### 9.7 交互状态

- 原型提供的交互状态（Normal / Hover / Pressed / Focus / Disabled / Selected / Error / Loading / Empty）**MUST** 全部实现，遵循 §8.3 样式类 + `Classes.xxx` 绑定。
- 原型未提供某状态时 **SHOULD** 按同项目内同类控件的既有样式推导，并在差异报告中列出待确认。
- **MUST NOT** 只实现 Normal 态就宣布完成。

### 9.8 差异报告

- 任何无法 100% 还原的点（缺资源、框架限制、原型歧义、需确认、**平台差异**），**MUST** 产出差异报告（模板见 [附录 B.2](#附录-b原型结构拆解与差异报告模板)），**MUST NOT** 静默处理。
- 差异报告 **MUST** 包含：原型位置、原型表现、实际实现、原因、建议或待确认项。
- 交付时 **MUST** 附带原型还原自检清单（[附录 B.3](#附录-b原型结构拆解与差异报告模板)）与最终截图；跨平台项目 **MUST** 附各平台截图或在清单中逐项注明平台差异。

### 9.9 禁止行为

| 编号 | 禁止行为 |
|---|---|
| F1 | 以"更现代/更简洁"为由改变原型布局或配色 |
| F2 | 把原型中的自定义控件替换为框架默认控件外观 |
| F3 | 删除原型中"看起来多余"的元素（分隔线、留白、辅助文字） |
| F4 | 自行添加原型没有的动效、过渡、阴影、渐变 |
| F5 | 修改文案、单位、占位符文本 |
| F6 | 用 `Width`/`Height` 硬编码代替自适应容器（除非原型即固定尺寸且已令牌化/注释） |
| F7 | 在控件上直接写 `Foreground="#3B82F6"` 这类硬编码样式 |
| F8 | 未实现原型中的空状态 / 错误态 / 加载态就宣布完成 |
| F9 | 声称"已还原"但未逐项对照原型自检、未附差异报告 |
| F10 | 只在一个平台上对照原型，未记录其他平台差异 |

### 9.10 验收

- 像素比对：运行截图与原型按同尺寸叠加，主要元素位置偏差 ≤ 2px，颜色值一致或色差 ΔE ≤ 2。
- 元素清点：原型中每个可见元素在实现中均能一一对应（用附录 B.1 结构清单核对）。
- 状态覆盖：原型提供的所有交互状态均可触发并符合设计。
- 跨平台项目 **MUST** 至少在目标主平台完成像素比对；其他平台可用自检清单 + 截图说明差异。

---

## 10. 本地化

- 资源键 **MUST** 采用 `域.子域.语义` 的 PascalCase，语义完整（`Order.Status.Saved`、`Toast.OpenLinkFailed`），**MUST NOT** 用 `Title1`、`Msg2`。
- XAML 用 `{DynamicResource L.Xxx}`，C# 用注入的 `ILocalizer`（`localizer["Xxx"]` / `localizer.Format("Xxx", arg)`）。
- 带参数文案 **MUST** 用格式化 API + `{0}` 占位符，**MUST NOT** 字符串拼接。
- 所有语言文件 **MUST** 键集完全一致，并在 CI/提交前用脚本校验（缺键会原样显示键名，等同线上故障）。
- XAML 与 ViewModel **MUST NOT** 出现写死的界面文字（注释除外）；存在原型时，原型文案是这些键的取值来源（见 §9.6）。
- VM 中缓存的文案快照 **MUST** 在语言切换后刷新：订阅 `LanguageChanged` → 逐项 `OnPropertyChanged`。
- 标签与提示 **SHOULD** 分键（按钮文字 / tooltip / 快捷键说明），避免为改提示动按钮。
- 快捷键说明文案 **MUST** 按当前平台渲染修饰键（`Ctrl` / `Cmd` / `Super`），**MUST NOT** 在语言文件里写死 `Ctrl+S`；见 §17.5。
- 新增语言键流程：① 所有语言文件同步；② XAML/C# 引用；③ 若被 VM 缓存则挂通知；④ 编译并校验 JSON 合法与键集齐平；⑤ 一眼扫长度（英文/日文易撑破按钮，配合 `TextTrimming`）。

---

## 11. 服务与依赖注入

`App.axaml.cs`（或等价组合根）**MUST** 是唯一组装点：

```csharp
var services = new ServiceCollection();
services.AddSingleton<IUiDispatcher, AvaloniaUiDispatcher>();
services.AddSingleton<IDialogService, FileDialogService>();
services.AddSingleton<IShellService, ShellService>();   // 内部按平台分派，见 §17.10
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
- 平台相关服务 **MUST** 由组合根按 `OperatingSystem.IsXxx()` 注册具体实现（§17.10），VM 只依赖接口。

---

## 12. 配置持久化

- 位置 **MUST** 是平台标准应用数据目录（`{app-data}`，见 §17.2），格式建议 JSON（`JsonSerializerDefaults.Web` + `WriteIndented`，UTF-8 无 BOM，换行符 LF）。
- 时间语义 **MUST** 明确：`string?` 表示「用户未设置，使用默认」；`0` / `double.NaN` 表示「用默认值」；布尔直接给默认值。每个字段 **MUST** 有一行注释说明默认语义。
- 保存时机 **MUST** 是「变更即存」，不设「应用/保存」按钮；写盘失败静默（只影响下次启动），但 **MUST** 注释说明为何可吞。
- 顺序 **MUST** 是「先写配置 → 再改运行时状态」，保证异常退出后状态一致。
- 反序列化 **MUST** 容错：文件损坏/字段缺失时回落默认值并继续启动，**MUST NOT** 因配置异常启动崩溃。
- 跨平台项目：配置文件名 **MUST** 固定大小写（全小写或全 PascalCase），**MUST NOT** 靠大小写区分不同配置文件——Linux 文件系统区分大小写。
- 新增一个配置项的清单：
  1. 配置模型加字段（含默认语义注释）；
  2. VM 加 `[ObservableProperty]` + 首帧从存储读取；
  3. 变化钩子写回并保存；
  4. 影响启动逻辑时同步组合根的初始化；
  5. 属设置页时补导航/Tab 映射（选择与恢复两处）；
  6. 补全部语言文案；
  7. 需要迁移时写明「旧字段 → 新字段」兼容策略。

---

## 13. 异步、线程与取消

- 所有 IO / 网络 / 进程 **MUST** 异步；**MUST NOT** 出现 `.Result` / `.Wait()` / `.GetAwaiter().GetResult()`。
- 回 UI **MUST** 走 `Dispatcher.UIThread.Post/InvokeAsync`；VM **SHOULD** 只依赖注入的 `IUiDispatcher`（`Post`/`InvokeAsync`），便于单测；控件与 code-behind 可直接用 `Dispatcher`。
- `ObservableCollection<T>` 的增删改 **MUST** 在 UI 线程（后台取数据 → UI 线程填充）。这是运行时崩溃最常见来源。
- 长任务 **MUST** 可取消：VM 持有 `CancellationTokenSource`，命令接收 token；取消后 **MUST** 清理中间态（状态复位、临时文件删除、无残留输出）。
- 进度 **MUST** 用 `IProgress<T>` 从库层上报，**MUST NOT** 让库层引用 `Dispatcher`。
- VM/UI 侧用默认 `ConfigureAwait(true)`；库层 **MUST** `ConfigureAwait(false)`。
- 低优先级后台任务（日志、埋点）**SHOULD** 用 `DispatcherPriority.Background`。
- 取消外部进程 **MUST** 考虑平台差异：Windows 无 SIGTERM，macOS/Linux 有；优先 `Process.Kill(entireProcessTree: true)`，需要优雅终止时按平台发信号，见 §17.9。

---

## 14. 错误处理与用户反馈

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
- 平台特定的异常（如 `PlatformNotSupportedException`、macOS 公证相关错误）**MUST** 转成用户可读文案，并在日志保留原始平台错误，便于区分“功能未实现”和“环境受限”。

---

## 15. 自定义控件与动画

- 依赖属性 **MUST** 用 `StyledProperty<T>` / `DirectProperty<T>` + `AvaloniaProperty.Register<TOwner, T>(...)`，并由 `GetValue/SetValue` 包装；**MUST NOT** 用普通 CLR 属性冒充可绑定属性。
- 首次初始化 **MUST** 放在 `OnAttachedToVisualTree` 并加 `_initialized` 守卫，避免模板重建时重播动画。
- 动画 **SHOULD** 优先 `Transitions`；布局类属性（高度/列宽）无法插值时，才逐帧写入，并要求：
  1. 逐帧前取 `token = ++_animationToken`，循环内检测变化立即退出（快速连点不打架）；
  2. 动画期间 `ClipToBounds = true`，结束恢复；
  3. 中断/失败 **MUST** 落终态并记录日志，不能把内容吃掉。
- 自绘控件 **MUST** 从主题资源解析画笔，取不到时回退到常量默认配色，**MUST NOT** 把颜色写死在渲染方法里。
- 时间/尺寸相关常量应集中在控件内部字段或资源中，便于整体调参。
- 自绘/自定义控件的视觉形态若来自原型，遵循 §9 的还原要求。
- 涉及原生句柄、平台渲染后端差异的控件 **MUST** 注明目标平台；不支持时按 §17.10 降级或隐藏，**MUST NOT** 直接抛异常导致整窗崩。

---

## 16. 窗口、浮层与托盘（桌面外壳）

- 常驻型应用关闭主窗口默认收进托盘（`ShutdownMode.OnExplicitShutdown`），真正退出走显式 `Exit()`（置退出标志后 `Shutdown()`）；托盘不可用时退回 `OnMainWindowClose`，避免孤儿进程。
- 常驻资源（子进程、托盘图标、DI 容器）**MUST** 在退出回调释放。
- 窗口图标与托盘图标 **MUST** 取自 §8.5.2 的 `AppIcon`（同一份 `logo.svg`），**MUST NOT** 让托盘退回 `DrawingImage` 资源或另存一张 PNG。
- 窗口与浮层的表面层级 **MUST** 按 §8.2.1 分配：主窗口 `BgApp`、子窗口/工具窗口 `BgRaised`、模态/菜单/浮层 `BgOverlay`；**MUST NOT** 所有窗口共用同一背景色只靠阴影区分，也 **MUST NOT** 只靠明度差区分。
- 浮层打开 **MUST** 把焦点移入宿主，关闭后交还窗口；`Esc` **MUST** 逐层收起（走统一命令，不各写一套）。
- 编辑器类窗口 **SHOULD NOT** 设 `Owner`（主窗口最小化会连带隐藏），改为记忆自身位置尺寸，越界时回退居中。
- 窗口级快捷键 **MUST** 走 `Window.KeyBindings` 并复用既有命令；会被输入框吞掉的键 **MUST** 改用隧道 `KeyDown` + 焦点守卫。
- 浮层与弹窗的视觉、位置、动效若来自原型，遵循 §9 还原要求。
- 托盘与系统通知 **MUST** 按 §17.7 处理平台差异；不可用时降级并记日志，**MUST NOT** 让主进程因托盘初始化失败而退出。

### 16.1 自绘标题栏（不使用系统标题栏）

> 标题栏形态由原型 `.titlebar` 定义，要承载品牌标识、引擎运行状态徽章与窗口控制按钮，系统标题栏无法表达；
> 且系统窗口边框在深色界面上会露出浅灰边。因此本项目**一律自绘**，**MUST NOT** 恢复系统标题栏。

- 窗口 **MUST** 同时声明以下三项，缺一不可：

```xml
<Window WindowDecorations="None"
        ExtendClientAreaToDecorationsHint="True"
        ExtendClientAreaTitleBarHeightHint="-1">
```

- `WindowDecorations="BorderOnly"` **MUST NOT** 使用：它保留系统窗口边框，在深色界面顶部/左侧会出现一条浅灰边，`DWMWA_BORDER_COLOR` 也改不掉。
- 无系统边框后边缘拖拽 resize **MUST** 由 code-behind 自补（`None` 模式不会退化成可拖拽）：窗口最外圈 6px 的 `PointerPressed` 隧道拦截 → `BeginResizeDrag(edge, e)`，`PointerMoved` 按所在边设置 `Cursor`（`SizeWestEast` / `SizeNorthSouth` / 四角箭头），最大化时两项都跳过。少了这段，用户就只能靠最大化/还原改变窗口大小。
- 共享实现（硬约束）：**所有** `Window` 子类（主窗口与子窗口一视同仁）**MUST** 继承 `Views/ChromeWindow`，由基类统一提供三件套、圆角/描边、标题栏拖动与双击最大化、最小化/最大化/关闭、6px 边缘 resize 与光标反馈。窗口 **MUST NOT** 再各自复制这些代码，子窗口 **MUST NOT** 在 XAML 重复声明三件套属性（由基类构造设置）。新增窗口若未继承基类，架构测试 `ArchitectureTests.AllWindowsDeriveFromChromeWindow` **MUST** 失败并阻止合并。
- 子窗口 XAML **MUST** 以 `RootFrame`（`Background=BgApp`、`CornerRadius={DynamicResource RadiusWindow}`、`ClipToBounds="True"`）+ 叠层 `RootBorder`（`StrokeStrong`、`IsHitTestVisible=False`）包住 `Panel`，标题栏高度与主窗口一致（40px）、关闭按钮用 `Classes="icon close"`；否则四角圆角会被实心背景盖住、描边不可见。
- 子窗口若不需要最大化，**SHOULD** 设 `CanResize` 默认值并给 `MinWidth`/`MinHeight`，**MUST NOT** 通过 `CanResize="False"` 绕开边缘 resize（规范要求无边框窗口也可缩放）。
- Avalonia 12 已移除 `ExtendClientAreaChromeHints`，**MUST NOT** 照抄旧版 `NoChrome` 写法（编译期直接报 AVLN2000）。
- 布局 **MUST** 与原型一致：根 `Grid` 首行 40px（原型 `.app` 的 `grid-template-rows: 40px`）且跨满两列；内部三段式 `Auto,*,Auto` —— 左品牌区（Logo + 中文名 + 英文副标）、中间留白、右侧引擎徽章 + 窗口按钮；背景 `BgPanel`、下边框 1px `StrokeDefault`、左右内边距 12。品牌区 Logo **MUST** 用 `{x:Static svc:AppIcon.Logo}`（§8.5.2），**MUST NOT** 再引入一份 `DrawingImage` / `PathIcon` 副本。
- 拖动与双击最大化 **MUST** 由标题栏自身的 `PointerPressed` 处理（`BeginMoveDrag` / 切换 `WindowState`），**MUST NOT** 依赖系统标题栏残留区域；标题栏内的按钮等可交互元素 **MUST** 自己吞掉事件，避免点击被当成拖动。
- 窗口按钮 **MUST** 齐备「最小化 / 最大化-还原 / 关闭」三个，`ToolTip.Tip` **MUST** 走本地化键（`L.Window.Minimize` 等）；悬停底色与关闭按钮的红色悬停统一由 `Button.win` / `Button.win.close` 样式提供，**MUST NOT** 在视图里单独写。
- 最大化与还原共用一个按钮，图标可见性 **MUST** 由 `WindowState` 变化驱动（`OnPropertyChanged` 里判定 `WindowStateProperty` → `UpdateMaximizeIcon()`），**MUST NOT** 只在点击时切换一次——否则拖拽窗口边缘最大化、系统快捷键最大化都会让图标与状态失配。
- 标题栏图标 **MUST** 用 16×16 画布内的 stroke 几何（§8.5.1 的例外条款）：需与系统标题栏度量对齐，且最大化/还原要按状态切换，不使用 `SymbolIcon`。
- 关闭按钮 **MUST** 先经过「关闭到托盘」判定（本节第一条），只有用户显式退出时才真正 `Close()`。
- 窗口圆角 **MUST** 自绘（`None` 模式下去掉系统装饰后系统不再提供）：`Window` 设 `Background="Transparent"` + `TransparencyLevelHint="Transparent"`，内容外层套 `Border`（`BgApp` 底 + `RadiusLg` 圆角 + `ClipToBounds`）；**MUST NOT** 再加 `BoxShadow` 外阴影——透明窗口的阴影在 Alt-Tab / 任务栏预览里会带黑边，也没有系统遮挡判定。最大化时 **MUST** 由 code-behind 把 `CornerRadius` 归零，否则屏幕四角会透出桌面。
- 可变外观 **MUST** 用 `Classes.xxx` + 样式类表达（如 `Button.nav` 的 2px 间距、`Button.danger-ghost` 的悬停红晕），**MUST NOT** 在单个元素上内联覆盖。
- 可点击元素 **MUST** 用手型光标（`Cursor="Hand"`），统一在 `Button` 基样式里声明一次，**MUST NOT** 逐处重复设置。
- macOS 窗口控制按钮位置与度量（红绿灯在左）与 Windows 不同，**MUST** 由 `IShellService`/平台实现暴露「窗口按钮侧」标志，视图按标志翻转布局，**MUST NOT** 在三处各写一份平台判断（详见 §17.6）。

---

## 17. 跨平台规范

> 适用范围：目标平台包含 **Windows / macOS / Linux** 中任意两个及以上时，本节全部强制生效。
> 平台判断 **MUST** 用 `OperatingSystem.IsWindows()` / `IsMacOS()` / `IsLinux()` 等运行时 API；**MUST NOT** 依赖 `Environment.OSVersion` 字符串或 `#if WINDOWS` 散落全仓。

### 17.1 目标平台与构建矩阵

- 目标平台 **MUST** 在 `Directory.Build.props` 或 `{App}.csproj` 显式声明，不留“看编译机”的模糊状态：

```xml
<PropertyGroup>
  <RuntimeIdentifiers>win-x64;linux-x64;osx-arm64;osx-x64</RuntimeIdentifiers>
  <SupportedOSPlatformVersion Condition="$([MSBuild]::IsOSPlatform('Windows'))">10.0.17763.0</SupportedOSPlatformVersion>
</PropertyGroup>
```

- 支持的 RID **MUST** 与发布脚本、README、CI 矩阵三处一致；新增/移除平台 **MUST** 同步三处并提交冒烟记录。
- 平台专属 NuGet 包（如 Windows 托盘扩展、macOS 公证工具）**MUST** 用条件 `ItemGroup` + RID/OS 条件引入，**MUST NOT** 让 Linux 构建拉入仅 Windows 的包。
- 条件编译符号（`WINDOWS` / `MACOS` / `LINUX`）**SHOULD** 仅用于 BCL/Avalonia API 本身在不同平台不可用时；业务分支优先运行时检测（§17.10）。
- 目标框架 **MUST** 保持 `net10.0` 单目标；**MUST NOT** 用 `net10.0-windows` 作为主项目 TFM 把三平台拆成三个项目，除非有强平台 API 需求且已在 README 记录权衡。

### 17.2 路径与文件系统

- 拼接路径 **MUST** 用 `Path.Combine` / `Path.Join`，**MUST NOT** 手写 `\` 或 `/` 分隔符。
- 应用数据目录 **MUST** 用 `Environment.GetFolderPath(SpecialFolder.ApplicationData)`（Windows `%AppData%`、macOS `~/Library/Application Support`、Linux `$XDG_CONFIG_HOME`/`~/.config`）；需要按应用名分子目录，**MUST** 通过统一 `IAppPaths` 服务获取，不在各处重复拼。
- 缓存/日志/临时目录 **MUST** 分别用 `LocalApplicationData` / `ApplicationData` / `Path.GetTempPath()`，**MUST NOT** 混用；`.tmp/` 只放开发期产物（§3.1）。
- 文件名大小写：Linux 区分大小写，**MUST NOT** 仅靠大小写区分资源文件；资源键和文件名 **MUST** 全仓统一大小写风格。
- 路径长度：Windows 存在 MAX_PATH 限制，**SHOULD** 用长路径前缀或避免深层目录；用户可选深层路径时 **MUST** 给可操作错误。
- 符号链接 / 大小写不敏感文件系统（macOS 默认）**SHOULD** 在文件枚举、去重时按 `Path.GetFullPath` 归一化，**MUST NOT** 直接字符串比较原始输入。
- 文件权限与可执行位：Linux/macOS 需要 `chmod +x` 的脚本或二进制 **MUST** 由构建/发布脚本设置，**MUST NOT** 指望用户手动改权限。
- 打开文件独占/共享模式 **MUST** 显式声明 `FileShare`；Windows 默认较严，Linux 较宽松，不显式声明会在 Windows 上出现“文件被占用”。

### 17.3 换行符与文本编码

- 源码与资源文件 **MUST** 以 **UTF-8 无 BOM** 保存。
- 仓库根 **MUST** 有 `.gitattributes`，统一文本换行策略：

```gitattributes
* text=auto eol=lf
*.sln text eol=crlf
*.csproj text eol=crlf
*.ps1 text eol=crlf
*.ico binary
*.png binary
```

- 写文本文件时 **MUST** 显式指定编码与换行符（`new UTF8Encoding(false)` + `"\n"` 或 `Environment.NewLine` 二选一并写明理由），**MUST NOT** 依赖平台默认。
- 配置文件、JSON、日志 **SHOULD** 统一 LF；面向 Windows 用户的导出 CSV **MAY** 用 CRLF，但 **MUST** 在文案或注释中说明。
- 读取外部文本 **MUST** 容忍 BOM 与 CRLF/LF 混用（`StreamReader` 默认能处理 BOM；分割行用 `StringSplitOptions.TrimEntries` 并显式处理 `\r`）。

### 17.4 字体与文本渲染

- 字体族 **MUST** 定义令牌（`FontFamilyDefault` / `FontFamilyMono`），并给出平台回退链，**MUST NOT** 在视图里写死某一平台字体名。
- 推荐回退链（按可用性从前往后，Avalonia 支持逗号分隔）：
  - 正文：`Segoe UI Variable, Segoe UI, SF Pro Text, Helvetica Neue, Noto Sans CJK SC, sans-serif`
  - 等宽：`Cascadia Mono, Consolas, SF Mono, Menlo, DejaVu Sans Mono, monospace`
- 中文字体 **MUST** 覆盖目标平台（Windows 微软雅黑/思源黑体，macOS 苹方，Linux 思源黑体/Noto Sans CJK）；**MUST NOT** 假设某字体在所有平台都存在。
- 文本测量 **MUST NOT** 假设固定宽度或固定行高：各平台字体度量不同；按钮/标签尺寸用 `Auto` + `MinWidth`，**MUST NOT** 写死像素宽高容纳文本。
- 文本截断 **MUST** 用 `TextTrimming` + `ToolTip.Tip` 展示全文；行高 **MUST** 用令牌（`LineHeightBody` 等），不逐控件写死。
- Emoji 与特殊符号 **MUST NOT** 用作功能图标（§8.5）；文案中的 emoji **SHOULD** 避免，各平台渲染差异大。
- 字体缺字回退 **SHOULD** 在目标平台冒烟时检查，尤其是 CJK + 拉丁混排、`·` `—` 等标点。

### 17.5 快捷键与输入

- 修饰键 **MUST** 抽象：Windows/Linux 用 `Ctrl`，macOS 用 `Cmd`（`⌘`）；**MUST NOT** 在 KeyGesture 里写死 `Ctrl` 而在 macOS 上不可用。
- 推荐做法：在 `IShortcutService` / 令牌中按平台生成 `KeyGesture`，XAML 绑定到该服务暴露的 `KeyGesture` 资源；菜单项显示文案用 `{DynamicResource L.Shortcut.Save}` 并在本地化层按平台渲染修饰键（§10）。
- 系统保留快捷键 **MUST** 避开：macOS 的 `Cmd+Q` / `Cmd+W` / `Cmd+,`（偏好设置）、Windows 的 `Alt+F4` / `Win+*`、Linux 的 `Super+*`；冲突时以系统为准并调整自身快捷键。
- `Esc` 关闭浮层、`Enter` 确认、`Tab` 焦点顺序 **MUST** 在三平台一致可预期；macOS 默认 `Tab` 可能只在文本框间跳（“全键盘控制”），**SHOULD** 在设置里提供开关或遵循系统。
- 输入法（IME）：文本输入 **MUST** 走 Avalonia 文本框控件，**MUST NOT** 用自绘文本输入捕获按键；IME 组合期间 **MUST NOT** 触发业务快捷键。
- 滚轮方向与触控板惯性：**MUST** 用 Avalonia 的 `PointerWheelEventArgs.Delta`，**MUST NOT** 按平台反转；需要“自然滚动”适配时在设置里统一。
- 鼠标右键菜单：macOS 惯例为 Control+左键 = 右键，**MUST** 由框架处理，不自建右键检测。

### 17.6 窗口与系统集成

- 系统窗口装饰：Windows 自绘（§16.1）；macOS 红绿灯在左、度量不同；Linux 各 WM/DE 差异大。**MUST** 通过平台实现暴露「窗口按钮位置」「标题栏高度」等参数，视图按参数布局，**MUST NOT** 在三处复制三套 XAML。
- 窗口圆角与阴影：Windows 11 有系统圆角，macOS 有系统阴影，Linux 由合成器决定；**MUST** 自绘圆角（§16.1）以保证一致，**MUST NOT** 依赖系统圆角。
- 系统主题跟随：**MUST** 监听 Avalonia 的 `ActualThemeVariant` 变化并切换资源字典（§8.2），**MUST NOT** 只在启动时读一次。
- 高 DPI / 缩放：**MUST** 用 `LayoutTransform` / 逻辑像素，**MUST NOT** 写死物理像素；图标按 §8.5.2 以高分辨率渲染；跨显示器拖动窗口 **MUST** 不出现模糊或尺寸跳变。
- 多显示器：窗口位置记忆 **MUST** 在恢复时校验是否落在当前显示器可视区域内（§16），**MUST NOT** 把窗口恢复到已拔掉的显示器坐标。
- 全屏 / 最大化：**MUST** 用 `WindowState` 而不是手改 `Width/Height`；macOS 全屏有独立空间动画，**MUST NOT** 拦截。
- macOS 应用菜单栏（顶部系统菜单）**SHOULD** 提供「关于 / 偏好设置 / 退出」标准项；Windows/Linux 无此要求，**MUST NOT** 在 macOS 上缺失这三项。
- Dock / 任务栏 / 启动器图标 **MUST** 来自 §8.5.2 的 `AppIcon`；macOS 的 `.icns`、Linux 的 `.desktop` 图标由发布脚本从同一 SVG 派生。

### 17.7 托盘与系统通知

- 托盘：Windows 通知区、macOS 菜单栏状态项、Linux AppIndicator/StatusNotifier；**MUST** 通过 Avalonia `TrayIcon` 或平台抽象实现，**MUST NOT** 直接 P/Invoke 各平台 API。
- Linux 托盘 **MUST** 视为“可能不可用”：GNOME 默认无托盘扩展、Wayland 下行为不一；不可用时 **MUST** 降级（保留主窗口、记日志），**MUST NOT** 让应用无法退出。
- 托盘图标尺寸 **SHOULD** 按平台取：Windows 16/20/24（DPI 相关）、macOS 18/36（模板图，支持深色菜单栏）、Linux 22/24；**MUST** 以 §8.5.2 渲染多尺寸并按平台选择。
- macOS 托盘图标 **SHOULD** 使用模板图（单色 + alpha），以自动适配深色菜单栏；**MUST NOT** 在菜单栏塞彩色大图。
- 系统通知：Windows Toast（需 AppUserModelID 或已打包）、macOS UserNotifications（首次需授权）、Linux libnotify/DBus；**MUST** 通过统一 `INotificationService`，**MUST NOT** 在业务层写平台 API。
- 通知权限被拒 **MUST** 走应用内轻提示（§14），**MUST NOT** 静默丢弃；macOS 首次请求授权 **MUST** 在用户触发相关功能时请求，**MUST NOT** 启动即弹。
- 点击通知的行为（打开主窗口 / 跳到某页）**MUST** 在三平台一致；平台不支持交互式通知时 **MUST** 退化为“仅提示”。

### 17.8 文件对话框与 Shell 集成

- 文件/文件夹选择 **MUST** 用 Avalonia `StorageProvider`（`OpenFilePickerAsync` / `SaveFilePickerAsync` / `OpenFolderPickerAsync`），**MUST NOT** 直接用平台原生对话框 API，除非 StorageProvider 无法满足（如多选 + 目录混合）。
- 过滤器（`FilePickerFileType`）**MUST** 同时给出 `Patterns` 与 `AppleUniformTypeIdentifiers` / `MimeTypes`，否则 macOS/Linux 过滤可能不生效。
- 默认目录 **SHOULD** 用上次选择目录（记忆在 `{app-data}`），首次用「文档」或「下载」；**MUST NOT** 假设某平台一定有「桌面」目录。
- “在文件管理器中显示” **MUST** 走 `IShellService.RevealInFileManager(path)`：Windows `explorer /select,`、macOS `open -R`、Linux `xdg-open` 所在目录（无统一“选中”语义，**MUST** 注释说明降级）。
- 打开 URL **MUST** 用 `Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })` 或 Avalonia `Launcher`；**MUST NOT** 手拼 `start` / `open` / `xdg-open` 命令字符串。
- 文件关联（双击文件打开应用）**MUST** 由安装包/发布脚本注册：Windows 注册表或 MSIX manifest、macOS `Info.plist`、Linux `.desktop` MimeType；**MUST NOT** 运行时写注册表。
- Shell 集成失败（无默认浏览器、无文件管理器）**MUST** 返回 `false` 并由 VM 提示，**MUST NOT** 抛异常冒泡。

### 17.9 进程与外部工具

- 可执行文件扩展名：Windows `.exe`，macOS/Linux 无；查找外部工具 **MUST** 通过配置或 PATH 探测，**MUST NOT** 写死 `tool.exe`。
- 命令行参数转义：**MUST** 用 `ProcessStartInfo.ArgumentList`（逐参数添加），**MUST NOT** 拼接带空格的命令字符串；平台转义规则不同，拼接必出错。
- 环境变量：**MUST** 显式设置需要的变量（如 `LANG`、`PATH` 补充），**MUST NOT** 假设继承的环境一致；macOS GUI 应用从 Finder 启动时 PATH 极简，**MUST** 自行补全常见路径或配置绝对路径。
- 工作目录 **MUST** 显式设置（`ProcessStartInfo.WorkingDirectory`），**MUST NOT** 依赖当前目录。
- 终止进程：优先 `Kill(entireProcessTree: true)`；需要优雅退出时 Windows 用 `CloseMainWindow()`，macOS/Linux 先发 `SIGTERM` 再超时 `SIGKILL`；**MUST** 在 Service 层封装为 `ITerminationService`，业务层不写平台信号。
- 控制台窗口：Windows 启动控制台子进程 **SHOULD** 设 `CreateNoWindow = true`，避免黑框；macOS/Linux 无此问题。
- 子进程编码：**MUST** 显式设置 `StandardOutputEncoding = UTF8`（Windows 控制台默认代码页非 UTF-8），否则中文乱码。
- 权限提升：macOS/Linux 用 `sudo`/`pkexec` 需用户交互，**MUST** 走平台对话框，**MUST NOT** 静默提权。

### 17.10 平台特定代码隔离

- 平台分支 **MUST** 收敛在 `Services/Platform/` 下的平台实现，通过接口 + DI 注册，**MUST NOT** 散落在 VM / View / Core。
- 组合根 **MUST** 按 `OperatingSystem.IsXxx()` 选择实现：

```csharp
if (OperatingSystem.IsWindows())
    services.AddSingleton<IShellService, WindowsShellService>();
else if (OperatingSystem.IsMacOS())
    services.AddSingleton<IShellService, MacShellService>();
else
    services.AddSingleton<IShellService, LinuxShellService>();
```

- 接口方法 **MUST** 表达能力而非平台（`RevealInFileManager` 而不是 `RunExplorer`）；平台不支持时返回 `false` / `null` 并记日志，**MUST NOT** 抛 `NotSupportedException` 冒泡到 UI。
- `#if WINDOWS` 等条件编译 **MAY** 用于单文件内的平台 API 差异，但 **MUST** 集中在该平台实现文件内，**MUST NOT** 出现在 Core / VM / View。
- 平台实现 **MUST** 有对应单测（纯逻辑部分）或 `.tmp/` 探针（依赖系统 API 部分）；CI 至少在主平台跑单测，其他平台跑编译 + 冒烟。
- 平台 API 调用 **MUST** 用 BCL 提供的 `OperatingSystem` 检测或 `[SupportedOSPlatform]` 标注，启用分析器（CA1416）拦截误用；**MUST NOT** 靠注释提醒。

### 17.11 打包与发布

- Windows：**SHOULD** 提供 MSIX（商店/侧载）与自包含单文件两套；自包含 **MUST** 带 `runtimeconfig` 与图标（§8.5.2 派生的 `.ico`）。
- macOS：**MUST** 输出 `.app` bundle（含 `Info.plist`、`.icns`、`PkgInfo`）；分发 **SHOULD** 公证（notarization）并签名，否则 Gatekeeper 拦；ARM64 与 x64 **SHOULD** 分别构建或 universal。
- Linux：**SHOULD** 提供 AppImage 或 `.deb`；`.desktop` 文件 **MUST** 含 `Name`、`Exec`、`Icon`、`Categories`、`MimeType`（如有文件关联）。
- 各平台图标 **MUST** 由 §8.5.2 同一 SVG 派生：Windows `.ico`、macOS `.icns`、Linux PNG 多尺寸；**MUST NOT** 各平台各画一份。
- 版本号 **MUST** 与 `<Version>` 一致，安装包/包管理器里的版本 **MUST** 由同一变量注入，**MUST NOT** 手写。
- 发布脚本 **MUST** 纳入仓库（`scripts/` 或 `build/`），**MUST NOT** 只存在于某人机器上；脚本 **MUST** 幂等，可重复执行。
- 发布产物 **MUST** 落 `.tmp/dist/`（或 CI artifact），**MUST NOT** 直接写 `bin/` 或源码目录。

### 17.12 测试矩阵与验收

- 每个目标平台 **MUST** 至少跑一次完整冒烟：启动、主窗口、托盘/通知、文件对话框、外部工具、退出。
- 平台特定功能 **MUST** 有对应人工验收清单（附录 B.3 可扩展一列“平台”），**MUST NOT** 只在开发机验证。
- CI **SHOULD** 按平台矩阵编译（至少 `win-x64`、`linux-x64`、`osx-arm64`），编译失败 **MUST** 阻断合并；单测可在主平台跑。
- 跨平台 UI 截图 **SHOULD** 留存（`.tmp/screenshots/{rid}/`），便于对比字体、间距、按钮位置差异；发现差异 **MUST** 列入差异报告（§9.8）。
- 平台兼容性回归 **SHOULD** 覆盖：系统暗色/亮色切换、高 DPI、非默认语言、无托盘环境（Linux GNOME 默认）、无网络。

---

## 18. 性能约定

- **属性变更风暴**：批量更新 **MUST** 用「抑制标志 + 末尾统一通知」，**MUST NOT** 在循环里逐个触发重算/重绘。
- **本地化切换**：资源字典 **SHOULD** 整本替换（`MergedDictionaries` 换位），**MUST NOT** 逐键增删（N 键 ≈ 2N 次资源广播，界面会明显卡顿）。
- **列表**：长列表 **MUST** 使用虚拟化容器（`ListBox` / `ItemsControl` + `VirtualizingStackPanel`），**MUST NOT** 把上千项塞进 `StackPanel`。
- **渲染**：图标优先 `FluentIcons`（`FluentIcon` / `SymbolIcon`，见 §8.5），兜底才用 `PathIcon`；大图 **MUST** 预缩放，避免每帧缩放解码。
- **网络/磁盘**：同一份数据 **MUST NOT** 在短时间内重复拉取；需要缓存时写明失效策略。
- **跨平台**：启动时间与内存 **SHOULD** 在三平台分别测量并记录基线；某平台显著劣化 **MUST** 在提交前定位，**MUST NOT** 用“反正能跑”掩盖。

---

## 19. 测试与验证

- 测试工程 **MUST** 只覆盖纯逻辑（Core / Media / Ai）；UI 行为不进正式测试工程，改用 `.tmp/` 探针 + 人工清单（含 §9 原型比对与 §17.12 跨平台冒烟）。
- 测试命名 **MUST** 为 `被测方法_条件_期望`（`IsNewer_ReturnsFalseWhenEitherSideUnparsable`），不使用无信息量名称。
- 涉及文件/网络的测试 **MUST** 使用隔离临时目录（`TestWorkspace` 之类）并在结束时清理，**MUST NOT** 触碰用户真实目录。
- 时间、随机、环境变量等外部输入 **MUST** 可注入，禁止直接读 `DateTime.Now` 做断言。
- 平台相关逻辑 **SHOULD** 抽成可注入的 `IPlatformInfo`（而非直接调 `OperatingSystem.IsXxx()`），以便单测覆盖三平台分支；纯平台 API 调用留在薄实现中，用 `.tmp/` 探针验证。
- Headless/渲染类实验 **MUST** 放 `.tmp/`，验证完即清理，不提交。
- 提交前验证顺序：**编译（0 警告，主平台 + 至少一个其他平台 `-r` 交叉编译）→ 测试全绿 → 人工走改动路径（含语言切换、窄窗口、取消操作、原型比对、跨平台冒烟）→ 清理 `.tmp/out`**。

---

## 20. 提交与文档

- 提交信息 **MUST** 为 `type(scope): 中文描述`；`type` ∈ `feat` / `fix` / `refactor` / `docs` / `chore` / `test`，`scope` 为模块名。
- 一个提交 **MUST** 只做一件事；重构与功能 **MUST** 分开（不可分割时在正文说明）。
- 用户可见改动 **SHOULD** 同步设计/体验文档（现状 → 做法 → 验收）；未完成项进待办清单。
- 新增对外约定（服务接口、配置字段、语言键前缀、公共资源键、**平台能力标志**）**MUST** 同步更新本文或对应设计文档。
- 涉及原型还原的提交 **MUST** 附差异报告与验收截图（§9.8、§9.10）。
- 涉及跨平台行为的提交 **MUST** 在 PR 描述中说明影响平台与冒烟结果（§17.12），**MUST NOT** 只写“测试通过”而不说在哪些平台测的。
- **MUST NOT** 把临时产物、日志、个人配置、`.tmp/` 内容提交进版本库。

---

## 21. 提交前自检清单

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
13. 存在原型时，界面层级、尺寸、颜色、字体、图标、文案是否逐项对照（容差 ≤ 2px）？
14. 原型提供的交互状态（Hover/Pressed/Disabled/Empty/Loading/Error）是否全部实现？
15. 无法还原项是否已列入差异报告，而非静默处理？
16. `.tmp/` 是否清理，`git status` 是否干净？
17. 文档与提交信息是否同步？
18. 编译产物是否输出到 `.tmp/out`（避免 exe 被运行中实例占用）？
19. 新图标是否优先用 `FluentIcon` / `SymbolIcon`（§8.5），没有私自新增 path 几何；仅图标按钮是否补了 `ToolTip.Tip` 或自动化名称？
20. 按钮图标是否走 `StackPanel.btn-content` + `SymbolIcon.icon` + `FsIcon` 令牌（§8.5.1）；数据驱动图标是否补了语义枚举与转换器分支；界面上是否已无 Unicode 字符图标？
21. 自绘标题栏是否仍是 `WindowDecorations="None"` 三件套（§16.1）；拖动、双击最大化、最大化图标切换、边缘 resize、关闭到托盘是否逐项手动验证过？
22. `Styles/Tokens.axaml` 里新增的令牌是否都有实际引用；改样式后是否跑过一遍无引用扫描（无引用的令牌 **MUST** 删除，避免设计系统里堆僵尸项）？
23. 图标是否仍全部来自 `.res/logo.svg`（§8.5.2）：标题栏 / 窗口 / 托盘 / exe 四处同源，`Styles/` 下无 Logo 副本；改过 SVG 后是否重跑 `build/IconGen.cs` 并提交了新的 `logo.ico`？
24. 窗口/浮层是否按 §8.2.1 使用 `BgApp` / `BgRaised` / `BgOverlay` + 边框/阴影/遮罩；暗色是否越上层越亮、亮色是否越上层越暗/靠阴影；相邻窗口截图是否不混在一起？
25. 路径拼接是否都用 `Path.Combine` / `Path.Join`，无手写 `\` 或 `/`（§17.2）？
26. 写文本文件是否显式指定 UTF-8 无 BOM 与换行符；`.gitattributes` 是否覆盖新文件类型（§17.3）？
27. 字体是否走 `FontFamilyDefault` / `FontFamilyMono` 令牌并含平台回退链；文本是否未写死像素宽高（§17.4）？
28. 快捷键是否按平台生成 `KeyGesture`（Ctrl vs Cmd）；本地化文案是否未写死 `Ctrl+S`；是否避开系统保留键（§17.5）？
29. 平台分支是否收敛在 `Services/Platform/` 并通过 DI 注册；VM / View / Core 是否无 `OperatingSystem.IsXxx()` 或 `#if WINDOWS`（§17.10）？
30. 托盘 / 通知 / 文件对话框 / 外部工具是否走统一服务并在不支持时降级；是否在无托盘环境（如 GNOME 默认）验证过（§17.7、§17.8、§17.9）？
31. 发布产物图标是否由同一 SVG 派生（`.ico` / `.icns` / PNG）；`RuntimeIdentifiers` 是否与发布脚本、README、CI 矩阵一致（§17.1、§17.11）？
32. 跨平台提交是否在 PR 说明影响平台与冒烟结果；新平台特定功能是否补了人工验收项（§17.12、§20）？

---

## 附录 A：项目适配清单

新项目接入时，按下表把占位符替换为本项目取值，**只改变量、不改规则**：

| 占位符 | 含义 | 填写示例 |
|---|---|---|
| `{Project}` | 解决方案名 | `Contoso` |
| `{App}` | 桌面外壳程序集（AssemblyName） | `Contoso.Desktop` |
| `{Root}` | 根命名空间 | `Contoso` |
| `{Domain}` | 业务域名词 | `Order` |
| `{app-data}` | 平台配置目录 | Windows `%AppData%\Contoso`、macOS `~/Library/Application Support/Contoso`、Linux `~/.config/Contoso` |

落地步骤（建议一次性做完并写进 README）：

1. **固化基线**：仓库根写 `global.json`（SDK `10.0.100`，`rollForward: latestFeature`）；`Directory.Packages.props` 锁定 Avalonia `12.1.4`、CommunityToolkit.Mvvm `8.4.2`、SkiaSharp `4.154.0`；`csproj` 打开可空/编译绑定，写死 `<Version>` 唯一来源；`Directory.Build.props` 声明 `RuntimeIdentifiers`（§17.1）。
2. **固化令牌**：把项目实际使用的画刷/字号/间距/圆角键名列一份到本文 §8.2 下方（或链接 `Styles/Tokens.axaml`），评审时对照；窗口表面层级按 §8.2.1 固定 `BgApp` / `BgRaised` / `BgOverlay` / `StrokeDefault` / `ShadowWindow` / `ScrimOverlay`；字体族按 §17.4 定义回退链令牌。
3. **固化语言键前缀**：为每个模块分配顶层前缀（`Order.*`、`Toast.*`、`Tray.*`），写进 §10。
4. **固化服务清单**：把组合根实际注册列表贴到 §11 示例旁，注明生命周期与平台实现分派（§17.10），避免「新服务漏注册」。
5. **固化原型资产位置**：约定原型文件/截图存放目录（如 `.docs/prototype/`），与 §9 及附录 B 配套使用。
6. **固化跨平台矩阵**：把目标 RID、发布脚本、CI 矩阵、人工冒烟清单写进 README 与附录 B.3，三处一致（§17.1、§17.12）。
7. **写脚本**：语言键齐平校验、`.tmp` 清理、构建到 `.tmp/out`、三平台发布脚本，放 `scripts/` 或文档附录。
8. **建立例外清单**：确实无法令牌化的位置（第三方控件、一次性视觉常量）与无法跨平台一致的位置（系统托盘、窗口装饰）逐条登记，控制数量，新的例外需评审。

---

## 附录 B：原型结构拆解与差异报告模板

### B.1 界面结构拆解模板（编码前必填）

```markdown
## 界面：<页面名>
- 画布尺寸：1440 × 900
- 根布局：DockPanel（Top: 顶栏 64px / Left: 侧栏 240px / Fill: 内容区）

### 区域 1：顶栏（Height 64，背景 Brush.Surface.Header）
- [Logo] 40×40，左内边距 24
- [标题] "订单管理"，FontSize 18，SemiBold，颜色 Brush.Text.Primary
- [搜索框] 宽 320，圆角 6，占位文案 "搜索订单号"
- [用户头像] 32×32 圆形，距右 24

### 区域 2：...
```

### B.2 差异报告模板

```markdown
## 原型还原差异报告

| # | 原型位置 | 原型表现 | 实际实现 | 原因 | 建议/待确认 |
|---|---------|---------|---------|------|------------|
| 1 | 顶部导航右侧 | 自定义下拉箭头图标 | 使用 FluentIcon.ChevronDown | 原型未导出该图标 | 请确认是否可接受 |
| 2 | 列表项悬停 | 原型未标注 | 使用系统默认 Hover 背景 | 原型缺状态稿 | 请确认悬停色 |
| 3 | 标题栏按钮位置 | 原型右侧 | macOS 按系统惯例移到左侧红绿灯 | 平台一致性 | 请确认是否保留自绘位置 |
```

### B.3 原型还原自检清单（交付时附）

| 项目 | Windows | macOS | Linux | 备注 |
|---|---|---|---|---|
| 布局层级与原型一一对应 | ☐ | ☐ | ☐ | |
| 所有尺寸/间距已核对（容差 ≤ 2px） | ☐ | ☐ | ☐ | |
| 所有颜色已提取为资源，无硬编码 | ☐ | ☐ | ☐ | |
| 字体、字号、字重、行高一致 | ☐ | ☐ | ☐ | 回退链见 §17.4 |
| 图标来源已说明（FluentIcons 或兜底几何） | ☐ | ☐ | ☐ | |
| 文案逐字一致 | ☐ | ☐ | ☐ | |
| 所有交互状态已实现 | ☐ | ☐ | ☐ | |
| 空/错/加载态已实现（如原型提供） | ☐ | ☐ | ☐ | |
| 快捷键按平台渲染（Ctrl/Cmd） | ☐ | ☐ | ☐ | §17.5 |
| 托盘/通知可用或已降级 | ☐ | ☐ | ☐ | §17.7 |
| 文件对话框过滤器生效 | ☐ | ☐ | ☐ | §17.8 |
| 差异报告已提交 | ☐ | ☐ | ☐ | |
| 截图与原型比对通过 | ☐ | ☐ | ☐ | 主平台像素比对，其余截图说明 |

---

## 附录 C：反模式速查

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
| 手绘 path / emoji 当图标 | 风格不一致、无法随主题、维护成本高 | 优先 `FluentIcons`（§8.5），确实没有才用 `Icon.*` 兜底几何 |
| 把 Logo 抄成 `DrawingImage` / `PathIcon` 副本 | 与设计稿漂移，换 logo 要改多处 | 一份 `logo.svg` 现渲染（§8.5.2），exe 图标由脚本派生 |
| 所有窗口共用同一背景色，只靠阴影区分 | 暗色下窗口边界糊在一起 | 按 §8.2.1 分配 `BgApp`/`BgRaised`/`BgOverlay` + 边框/阴影 |
| 窗口背景逐个手调“亮一梯度” | 无统一层级，越改越乱 | 用 elevation 令牌，禁止临时调色 |
| 手拼 `Path.Combine` 等价的 `"a\\b\\c"` | Linux/macOS 路径失效 | 一律 `Path.Combine` / `Path.Join`（§17.2） |
| 靠文件名大小写区分资源 | Linux 下变成两个文件/找不到 | 全仓统一大小写风格（§17.2） |
| 写文本文件用平台默认编码/换行 | Windows 生成 CRLF+GBK，跨平台乱码 | 显式 UTF-8 无 BOM + 统一换行（§17.3） |
| 视图写死 `"Segoe UI"` | macOS/Linux 字体缺失，回退难看 | 用 `FontFamilyDefault` 令牌 + 回退链（§17.4） |
| KeyGesture 写死 `Ctrl+S` | macOS 用户按 Cmd 无效 | 按平台生成 `KeyGesture`（§17.5） |
| VM / View 里 `#if WINDOWS` | 平台分支散落，难测难维护 | 收敛到 `Services/Platform/` + DI（§17.10） |
| 托盘初始化失败直接退出 | Linux 无托盘环境应用起不来 | 降级保留主窗口并记日志（§17.7） |
| `Process.Start("tool.exe ...")` 拼字符串 | 参数含空格/平台扩展名不同即失败 | `ArgumentList` + PATH 探测（§17.9） |
| 只在一个平台跑过就合并 | 另一平台启动即崩 | 按 §17.12 冒烟矩阵验证 |
| 有原型却按"审美"改布局/配色/文案 | 与设计脱节、评审返工 | 先结构拆解（§9.2），逐项对照，差异报告 |
| 原型未提供的状态直接不做 | 上线即出体验缺口 | 按同类推导并列入差异报告待确认 |

---

## 附录 D：常用命令模板

```powershell
# 确认 SDK 版本（应命中仓库根 global.json 的 10.0.100）
dotnet --version

# 构建到隔离目录（避免可执行文件被运行中实例占用）
dotnet build src/{App}/{App}.csproj -o .tmp/out

# 运行测试
dotnet test tests/{Project}.Tests/{Project}.Tests.csproj

# 交叉编译（不发布）检查其他平台是否可编译（§17.1、§17.12）
dotnet build src/{App}/{App}.csproj -c Release -r win-x64   --no-self-contained -o .tmp/out/win-x64
dotnet build src/{App}/{App}.csproj -c Release -r linux-x64 --no-self-contained -o .tmp/out/linux-x64
dotnet build src/{App}/{App}.csproj -c Release -r osx-arm64 --no-self-contained -o .tmp/out/osx-arm64

# 发布三平台产物（脚本见 scripts/publish.*，§17.11）
dotnet publish src/{App}/{App}.csproj -c Release -r win-x64   --self-contained -o .tmp/dist/win-x64
dotnet publish src/{App}/{App}.csproj -c Release -r osx-arm64 --self-contained -o .tmp/dist/osx-arm64
dotnet publish src/{App}/{App}.csproj -c Release -r linux-x64 --self-contained -o .tmp/dist/linux-x64

# 改了 .res/logo.svg 后重新生成 exe 图标（产物需一并提交，见 §8.5.2）
dotnet run build/IconGen.cs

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

---

**跨平台规范落地要点速览**

- **§17.1**：`RuntimeIdentifiers` 三处一致，条件包按 OS 引入，主 TFM 保持 `net10.0`。
- **§17.2**：路径全用 `Path.Combine`，应用数据目录走 `IAppPaths`，文件名不靠大小写区分。
- **§17.3**：UTF-8 无 BOM + `.gitattributes` 统一换行，写文件显式编码。
- **§17.4**：字体走令牌回退链，文本不用写死像素宽高。
- **§17.5**：快捷键按平台生成 `KeyGesture`，本地化文案不写死 `Ctrl+S`。
- **§17.6**：窗口装饰/圆角/主题/DPI/多显示器按平台处理，macOS 补系统菜单项。
- **§17.7**：托盘/通知统一服务，Linux 无托盘必须降级。
- **§17.8**：文件对话框走 `StorageProvider`，过滤器三平台齐备，Shell 操作用 `IShellService`。
- **§17.9**：外部进程用 `ArgumentList`，显式工作目录/编码/终止策略。
- **§17.10**：平台分支收敛在 `Services/Platform/` + DI，VM/View/Core 不写 `#if`。
- **§17.11**：三平台图标同一 SVG 派生，发布脚本入库且幂等。
- **§17.12**：三平台冒烟矩阵，PR 说明影响平台。