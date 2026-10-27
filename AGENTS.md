# Avalonia 桌面应用 AI 编码规范（修订版）

> 适用模板：`avalonia.mvvm`（Avalonia 12.x，MVVM 架构，Desktop）
> 目标读者：AI 编码助手（Claude Code / Cursor / Copilot 等）与团队成员
> 规范性质：**强制项**（MUST）、**推荐项**（SHOULD）、**禁止项**（MUST NOT）

> **版本说明**：本文档面向 Avalonia 12.x，示例代码以 Avalonia 11.0 起长期稳定的 API（编译绑定、`StyledProperty`、`ControlTheme`、`TopLevel.StorageProvider`、`Dispatcher.UIThread`、`Avalonia.Headless.XUnit`）为基础编写。Avalonia 12 若对个别 API 有调整（重点：Headless 测试辅助类、`StorageProvider` 文件过滤器字段、`ItemsRepeater`/虚拟化面板、`ControlTheme` 选择器），以实际编译警告与官方 12.x 文档为准；AI 生成代码时 MUST NOT 编造未经编译验证的 API。
>
> **本次修订**：新增调试/测试临时产物（日志、脚本、临时文件等）统一写入项目根目录 `.tmp/` 的约束，涉及 2.2、14、17、18 章。

---

## 目录

1. 目的与适用范围
2. 项目创建与结构
3. 命名约定
4. MVVM 分层职责
5. ViewModel 编写规范
6. View（XAML）编写规范
7. 数据绑定规范
8. 命令与异步规范
9. 依赖注入与生命周期
10. 导航与对话框
11. 样式、资源与主题
12. 自定义控件
13. 平台相关代码
14. 错误处理与日志
15. 性能与资源
16. 测试规范
17. AI 行为准则（生成代码的硬性规则）
18. 常见陷阱与自检清单

---

## 1. 目的与适用范围

本文档规定使用 Avalonia + `avalonia.mvvm` 模板编写桌面应用时的代码规范，供 AI 生成代码时遵循，也用于人工评审。所有新增代码 MUST 遵守本文档；修改既有代码 SHOULD 逐步向本规范靠拢。

规范围绕四条主线展开：**命名与分层**、**编译绑定**、**异步与线程**、**依赖注入与生命周期**。调试与测试期间产生的一切临时产物统一收敛到项目根目录 `.tmp/`，避免污染源码树。

---

## 2. 项目创建与结构

### 2.1 创建命令

```bash
dotnet new avalonia.mvvm -o MyApp
```

- MVVM 框架 MUST 统一使用 **CommunityToolkit.Mvvm**（模板支持选择；若默认生成 ReactiveUI，AI MUST 先替换为 CommunityToolkit.Mvvm 再继续生成业务代码）。
- 目标框架、Avalonia 版本以模板默认值为准，AI MUST NOT 擅自降级或引入不兼容包。
- 由于 CommunityToolkit.Mvvm 依赖源生成器，`csproj` 中 MUST 保证 `LangVersion` 支持 `partial` 属性/方法（模板默认即可）。

具体模板参数以 `dotnet new avalonia.mvvm --help` 为准。

### 2.2 目录结构

MUST 保持如下结构（模板已生成，新增文件按此归类）：

```
MyApp/
├── MyApp.sln
├── src/
│   ├── MyApp.App/             # Avalonia 桌面外壳（唯一含 UI 的程序集）
│   │   ├── Program.cs         # 入口
│   │   ├── App.axaml / App.axaml.cs   # 应用级资源、主题、启动逻辑、DI 组装
│   │   ├── ViewLocator.cs     # ViewModel → View 解析
│   │   ├── ViewModels/
│   │   │   ├── ViewModelBase.cs
│   │   │   └── MainWindowViewModel.cs
│   │   ├── Views/
│   │   │   ├── MainWindow.axaml(.cs)
│   │   │   └── ...
│   │   ├── Services/          # UI 相关服务（导航、对话框、IUiDispatcher）
│   │   ├── Styles/            # 全局样式、主题资源字典、Icons.axaml
│   │   ├── Assets/            # 图片、字体、图标
│   │   └── MyApp.App.csproj
│   ├── MyApp.Core/            # 纯领域模型、参数模型、选项对象（零 UI、零 IO）
│   ├── MyApp.Media/           # 媒体处理（进程封装、参数构建、进度解析）
│   ├── MyApp.Ai/              # 大模型/外部 API 客户端抽象与实现
│   └── MyApp.Cli/             # 命令行入口，复用 Core/Media/Ai
├── .tmp/                      # 调试/测试临时产物（日志、脚本、导出数据），不入版本库
├── .gitignore
└── README.md
```

- View 与 ViewModel MUST 分目录存放。
- 每个功能模块的 View/ViewModel SHOULD 按功能命名，避免出现 `Page1ViewModel`、`TestView` 之类无意义名称。
- 若项目规模扩大到多模块，SHOULD 按功能拆分子目录（如 `ViewModels/Orders/`、`Views/Orders/`），并同步调整 `ViewLocator` 的映射规则，禁止半途切换命名约定。

### 2.2.1 多程序集分层（项目规模上升后 MUST 遵守）

- 依赖方向 MUST 单向：`App → Media / Ai → Core`，`Cli → Media / Ai → Core`；`Media` 与 `Ai` MUST NOT 互相引用。
- `Core` MUST 只包含 POCO/领域模型/选项对象，MUST NOT 引用 Avalonia、`System.Diagnostics.Process`、`HttpClient` 等基础设施类型。
- `Media` / `Ai` MUST NOT 引用 Avalonia 或任何 UI 线程设施（`Dispatcher`、`Control`）；跨线程回调用 `IProgress<T>` 等 BCL 抽象向外暴露。
- 每个非 App 程序集 MUST 提供自己的 `AddXxx(...)` 扩展方法（`IServiceCollection`），由 `App.axaml.cs` 与 `Cli` 各自组装，禁止在 App 里 new 具体实现。
- 密钥/凭证 MUST NOT 进入 `Core` 的选项对象；选项只放端点、模型名、超时、重试等非敏感配置，密钥走 `ISecretStore` 之类抽象。
- 程序集名与根命名空间 SHOULD 保持 `MyApp.*`；若外壳需要不同的可执行文件名，用 `AssemblyName` 单独设置，`RootNamespace` 保持一致，避免 XAML `using:` 前缀大范围改动。
- 解决方案根 MUST 只保留 `*.sln`、`.gitignore`、`README.md`、`AGENTS.md`、`docs/`、`src/`、`tests/` 与 `.tmp/`，不得在根目录散落工程文件。
- `tests/` MUST 为独立测试程序集（如 `tests/MyApp.Tests/`），只引用被测的 `Core` / `Media` / `Ai` / App 程序集，MUST NOT 反向被产品代码引用。

### 2.3 调试与测试临时产物

- 调试、测试、排查问题期间产生的**日志、脚本、临时文件**（含导出数据、抓包记录、截图、临时工程、一次性 SQL、压测脚本等）MUST 统一写入项目根目录 `.tmp/` 下，MUST NOT 在源码目录、`bin/`、`obj/`、用户主目录或系统临时目录中生成。
- `.tmp/` MUST 加入 `.gitignore`；其内容 MUST NOT 提交到版本库，`git status` 中不应出现 `.tmp/` 下的文件。
- `.tmp/` 内容 SHOULD 按用途分子目录（如 `.tmp/logs/`、`.tmp/scripts/`、`.tmp/exports/`），文件名 SHOULD 带时间戳或任务标识，便于事后清理。
- `.tmp/` MUST NOT 被业务代码引用，也 MUST NOT 作为应用的运行时数据目录；正式运行时的日志、配置、缓存 MUST 写入平台标准的应用数据目录（如 `%AppData%`、`~/.local/share`），不得写入 `.tmp/` 或安装目录。
- 调试任务结束后 SHOULD 清理 `.tmp/` 中不再需要的产物；AI 生成脚本时，脚本自身 SHOULD 在结束时打印产物路径，便于用户定位与清理。

---

## 3. 命名约定

| 类型 | 规则 | 示例 |
|---|---|---|
| 窗口 | `XxxWindow` | `MainWindow`、`SettingsWindow` |
| 用户控件/页面 | `XxxView` | `OrderListView`、`SettingsView` |
| ViewModel | `XxxViewModel`，与 View 前缀对应 | `OrderListViewModel` |
| Model | 领域名词 | `Order`、`Customer` |
| Service | `IXxxService` / `XxxService` | `IOrderService` / `OrderService` |
| 导航/对话框服务 | `INavigationService` / `IDialogService` | — |
| 命令属性 | `XxxCommand`（由 `[RelayCommand]` 自动生成） | `SaveCommand` |
| 可观察属性 | PascalCase 属性 | `SelectedOrder` |
| 私有字段 | `_camelCase` | `_orderService` |
| XAML 文件 | `.axaml` 扩展名 | `OrderListView.axaml` |
| 资源键 | 语义化 + 前缀 | `AppPrimaryBrush`、`AppContentPadding` |

- XAML 控件 `x:Name` MUST 使用 PascalCase（如 `SearchBox`）。
- AI MUST NOT 创建与 View/ViewModel 命名不对应的文件，否则 `ViewLocator` 将无法解析。

---

## 4. MVVM 分层职责

| 层 | 职责 | 禁止 |
|---|---|---|
| **View (.axaml)** | 布局、样式、绑定、可视化状态 | 业务逻辑、直接访问服务/数据库、`x:Name` + 后台代码做业务判断 |
| **ViewModel** | 状态、命令、输入校验、调用 Service、向 View 暴露属性 | 引用 `Avalonia.Controls` 具体控件类型、直接操作 UI 元素 |
| **Model** | 纯数据结构/领域对象 | 引用 Avalonia 类型 |
| **Service** | IO、网络、文件、导航、对话框、平台调用 | 引用 View/ViewModel |

- ViewModel MUST NOT 引用控件类型（如 `TextBox`、`Button`）。需要交互时通过属性/命令/服务完成。
- View 的 code-behind（`.axaml.cs`）MUST 仅保留构造函数和纯 UI 相关代码（如原生窗口句柄、拖拽），业务逻辑一律放 ViewModel。
- Model MUST 为 POCO，不依赖 Avalonia。
- 依赖方向 MUST 单向向内：View → ViewModel → Service → Model。任何反向引用（Service 引用 ViewModel、Model 引用 Service）MUST 视为架构违规。

---

## 5. ViewModel 编写规范

### 5.1 基类与继承

- 所有 ViewModel MUST 继承 `ViewModelBase`（模板生成，继承 `ObservableObject`）。
- ViewModel MUST 使用 `CommunityToolkit.Mvvm` 的源生成器，不手写 `INotifyPropertyChanged`。

### 5.2 可观察属性

```csharp
public partial class OrderListViewModel : ViewModelBase
{
    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SaveCommand))]
    private Order? _selectedOrder;

    [ObservableProperty]
    private ObservableCollection<Order> _orders = new();

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    public bool HasError => !string.IsNullOrEmpty(ErrorMessage);
}
```

- 可观察属性 MUST 用 `[ObservableProperty]` 标注 `private` 字段，禁止手写 `SetProperty`。
- 集合属性 MUST 使用 `ObservableCollection<T>`（或 `AvaloniaList<T>`），并初始化，避免 null。
- 属性需要联动/校验时 MUST 使用 `partial void OnXxxChanged(...)` 钩子或 `[NotifyCanExecuteChangedFor]` / `[NotifyPropertyChangedFor]`，禁止在 setter 里写重逻辑。
- 派生属性 MUST 通过 `[NotifyPropertyChangedFor(nameof(Derived))]` 或 `OnXxxChanged` 手动通知。

### 5.3 命令

```csharp
[RelayCommand(CanExecute = nameof(CanSave))]
private async Task SaveAsync(CancellationToken token)
{
    try
    {
        IsBusy = true;
        await _orderService.SaveAsync(CurrentOrder, token);
        StatusMessage = "保存成功";
    }
    catch (OperationCanceledException) { /* 用户主动取消，静默 */ }
    catch (Exception ex)
    {
        _logger.LogError(ex, "保存订单失败");
        ErrorMessage = "保存失败，请稍后重试";
    }
    finally { IsBusy = false; }
}

private bool CanSave() => CurrentOrder is not null && !IsBusy;
```

- 命令 MUST 用 `[RelayCommand]` 生成，异步命令 MUST 返回 `Task` 并接受 `CancellationToken`。
- 命令中 MUST NOT 出现 `async void`。
- 命令执行期间 SHOULD 通过 `IsBusy` / `CanExecute` 防止重复提交。
- 命令内部的异常 MUST 被 try/catch 捕获并转换为用户可读状态（见第 14 章）。

### 5.4 构造函数与依赖

```csharp
public partial class OrderListViewModel : ViewModelBase
{
    private readonly IOrderService _orderService;
    private readonly INavigationService _navigation;
    private readonly ILogger<OrderListViewModel> _logger;

    public OrderListViewModel(
        IOrderService orderService,
        INavigationService navigation,
        ILogger<OrderListViewModel> logger)
    {
        _orderService = orderService;
        _navigation = navigation;
        _logger = logger;
    }
}
```

- ViewModel MUST 通过构造函数注入依赖（Service、日志等），禁止 `new` 具体服务或使用服务定位器。
- ViewModel MUST NOT 在构造函数中做耗时操作或 IO；初始化放 `InitializeAsync()` 或由命令/导航回调触发。

### 5.5 集合更新

- 更新集合 SHOULD 修改集合本身（`Add`/`Remove`/`Clear` + `Add`），而非整体替换，避免 UI 重建与闪烁。
- `ObservableCollection` 的修改 MUST 发生在 UI 线程（见第 8 章）。

---

## 6. View（XAML）编写规范

### 6.1 基本结构

```xml
<UserControl xmlns="https://github.com/avaloniaui"
             xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
             xmlns:vm="using:MyApp.ViewModels"
             x:Class="MyApp.Views.OrderListView"
             x:DataType="vm:OrderListViewModel">
    <Grid RowDefinitions="Auto,*">
        <TextBox Text="{Binding SearchText}" Watermark="搜索..." />
        <ListBox Grid.Row="1" ItemsSource="{Binding Orders}" />
    </Grid>
</UserControl>
```

- 每个 View MUST 设置 `x:DataType`，以启用编译绑定。
- `xmlns:vm` MUST 指向正确的 ViewModels 命名空间。
- 布局 SHOULD 优先使用 `Grid`，避免深层嵌套 `StackPanel`。
- 布局尺寸 SHOULD 使用 `Auto`/`*`/比例，避免大量硬编码像素宽高。

### 6.2 设计与预览

- View SHOULD 提供 `<Design.DataContext>`，以便设计器实时预览：

```xml
<Design.DataContext>
    <vm:OrderListViewModel />
</Design.DataContext>
```

- 若 ViewModel 构造函数依赖注入且无参构造不可用，SHOULD 提供设计时构造函数或 mock 实现，禁止因此放弃设计时预览。

### 6.3 资源与样式

- View 级资源放 `<UserControl.Resources>`，应用级放 `App.axaml`。
- 重复样式 SHOULD 提取为 `Styles` 或 `ControlTheme`，禁止在多个 View 中复制大段样式。
- 颜色/字体/间距 SHOULD 使用资源键或主题变量，禁止散落魔法值。

### 6.4 代码后置

- `.axaml.cs` MUST 只做 `InitializeComponent()` 和纯 UI 初始化。
- 禁止在 code-behind 中写业务逻辑或直接操作 ViewModel 状态（通过绑定/命令替代）。

---

## 7. 数据绑定规范

- MUST 使用 **CompiledBinding**。模板默认开启；若关闭，`csproj` MUST 显式设置：

```xml
<PropertyGroup>
  <AvaloniaUseCompiledBindingsByDefault>true</AvaloniaUseCompiledBindingsByDefault>
</PropertyGroup>
```

- `DataTemplate` 内 MUST 同样声明 `x:DataType`，否则内部绑定退化为反射绑定：

```xml
<ListBox.ItemTemplate>
    <DataTemplate x:DataType="vm:OrderItemViewModel">
        <TextBlock Text="{Binding Number}" />
    </DataTemplate>
</ListBox.ItemTemplate>
```

- 绑定模式 SHOULD 显式声明：`{Binding Foo, Mode=TwoWay}`；只读展示用 `OneWay`/`OneTime`。
- 命令绑定 MUST 使用生成的 `XxxCommand`（如 `Command="{Binding SaveCommand}"`）。
- MUST NOT 使用 `Binding` 绑定到不存在或非 public 的成员；AI 生成前须核对 ViewModel 成员。
- 需要转换时 SHOULD 使用 `IValueConverter` 或 `FuncValueConverter`，并在资源中注册；禁止在 View 中直接调用方法完成转换。
- 列表绑定 MUST 设置 `ItemsSource`，禁止绑定到非集合类型。
- 优先在 ViewModel 中预先计算派生属性，而非用多层 Converter / MultiBinding 堆叠。

---

## 8. 命令与异步规范

### 8.1 异步

- 所有 IO/网络/文件操作 MUST 为异步（`async/await`）。
- 异步命令 MUST 支持 `CancellationToken`，并在 ViewModel 持有对应 `CancellationTokenSource` 以便取消。
- MUST NOT 使用 `.Result` / `.Wait()` 阻塞 UI 线程。
- 长时间任务 SHOULD 在 ViewModel 暴露 `IsBusy` 绑定到 `ProgressBar`/禁用按钮。
- `async void` 仅允许用于事件处理器（如 `Click`），且必须在内部 try/catch 处理异常。

### 8.2 线程

- UI 更新 MUST 在 UI 线程进行；后台线程更新 UI 时 MUST 使用 `Dispatcher.UIThread.Post/InvokeAsync`。
- **`ObservableCollection<T>` 的增删改 MUST 在 UI 线程执行**——后台取数据、UI 线程填充，或统一通过 `Dispatcher.UIThread.InvokeAsync` 包装。这是运行时崩溃最常见来源之一。
- 低优先级后台任务（日志、埋点）SHOULD 使用 `DispatcherPriority.Background`。
- ViewModel MUST NOT 直接引用 `Dispatcher`；确需跨线程回调时，SHOULD 通过注入的 `IUiDispatcher` 之类抽象转发，或在 Service 层封装（便于单元测试）。

```csharp
// 抽象示例，避免 ViewModel 强依赖 Avalonia 线程设施
public interface IUiDispatcher
{
    Task InvokeAsync(Action action);
    Task<T> InvokeAsync<T>(Func<T> func);
}
```

---

## 9. 依赖注入与生命周期

### 9.1 注册与解析

- 应用 MUST 使用 `Microsoft.Extensions.DependencyInjection` 管理依赖。
- 在 `App.axaml.cs` 中构建 `ServiceProvider`，并注册 View/ViewModel/Service：

```csharp
public partial class App : Application
{
    public static IServiceProvider Services { get; private set; } = default!;

    public override void OnFrameworkInitializationCompleted()
    {
        var services = new ServiceCollection();

        // Service
        services.AddSingleton<INavigationService, NavigationService>();
        services.AddSingleton<IDialogService, DialogService>();
        services.AddSingleton<IUiDispatcher, AvaloniaUiDispatcher>();
        services.AddSingleton<IOrderService, OrderService>();
        services.AddLogging(b => b.AddDebug());

        // ViewModel：根级单例，页面级 Transient
        services.AddSingleton<MainWindowViewModel>();
        services.AddTransient<OrderListViewModel>();

        // View
        services.AddSingleton<MainWindow>();

        Services = services.BuildServiceProvider();

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = Services.GetRequiredService<MainWindow>();
            window.DataContext = Services.GetRequiredService<MainWindowViewModel>();
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }
}
```

- 生命周期 MUST 按需选择：

| 类型 | 生命周期 | 理由 |
|---|---|---|
| 无状态服务（导航、对话框、工具类） | `Singleton` | 减少分配、共享状态 |
| 有状态业务服务（缓存、会话） | `Singleton` 或 `Scoped` | 需谨慎，避免长持有资源 |
| 页面级 ViewModel | `Transient` | 每次导航独立状态 |
| 根 ViewModel（`MainWindowViewModel`） | `Singleton` | 应用级状态 |
| `HttpClient` | `IHttpClientFactory` | 避免套接字耗尽 |
| `DbContext` / 可释放资源 | `Scoped` 或 `Transient` | 避免长生命周期持有 |

- 禁止在业务代码中使用 `ServiceLocator` 或 `new` 具体实现（除非是值对象/POCO）。
- 需要长时间存活订阅的对象 MUST 实现 `IDisposable` 并在 DI 中正确释放；`Singleton` ViewModel 禁止在构造时订阅短命对象。

### 9.2 ViewLocator

- 保持模板 `ViewLocator` 的命名约定：`XxxViewModel` → `XxxView`。AI 新增页面 MUST 遵守该约定。
- 若需自定义 `ViewLocator`，MUST 统一在 `ViewLocator.cs` 中处理，禁止分散在 View 中。
- 当 View 本身需要构造注入时，`ViewLocator` MUST 通过 `App.Services.GetService(type)` 解析，而非 `Activator.CreateInstance`：

```csharp
public sealed class ViewLocator : IDataTemplate
{
    public Control? Build(object? data)
    {
        if (data is null) return null;

        var viewName = data.GetType().FullName!
            .Replace("ViewModels", "Views", StringComparison.Ordinal)
            .Replace("ViewModel", "View", StringComparison.Ordinal);
        var type = Type.GetType(viewName);

        if (type is null)
            return new TextBlock { Text = $"未找到视图: {viewName}" };

        var view = (Control)App.Services.GetRequiredService(type);
        view.DataContext = data;
        return view;
    }

    public bool Match(object? data) => data is ViewModelBase;
}
```

- 在 `App.axaml` 注册：

```xml
<Application.DataTemplates>
    <local:ViewLocator />
</Application.DataTemplates>
```

---

## 10. 导航与对话框

> ViewModel MUST NOT 直接 `new Window().Show()` 或 `new OpenFileDialog().ShowAsync()`。所有与窗口/文件选择器的交互 MUST 通过注入的服务完成，以保证可测试性。

### 10.1 导航服务

页面切换 MUST 通过宿主 `ContentControl` + 导航服务实现：

```csharp
public interface INavigationService
{
    Task NavigateToAsync<TViewModel>(object? parameter = null) where TViewModel : ViewModelBase;
    Task GoBackAsync();
    bool CanGoBack { get; }
}

public interface INavigationAware
{
    Task OnNavigatedToAsync(object? parameter);
    Task OnNavigatedFromAsync();
}
```

- `NavigationService` 实现 MUST 通过 DI 解析目标 ViewModel（保证构造函数注入生效）。
- 导航服务 MUST 在栈中维护页面状态，`GoBackAsync` 必须能返回上一页。
- 需要参数的页面 ViewModel MUST 实现 `INavigationAware`，导航服务 MUST 在切换前后调用对应钩子。
- 根 View 中 MUST 用 `ContentControl` 承载当前页面，并绑定到导航服务的 `Current`：

```xml
<ContentControl Content="{Binding Navigation.Current}" />
```

- 页面切换导致旧 ViewModel 释放时，MUST 取消其进行中的 `CancellationTokenSource`，禁止后台任务在页面离开后继续操作状态。

### 10.2 对话框服务

- 文件选择器 MUST 使用 Avalonia 的 `TopLevel.StorageProvider`，封装在 `IDialogService` 中：

```csharp
public interface IDialogService
{
    Task<bool> ConfirmAsync(string title, string message);
    Task<string?> PickOpenFileAsync(string title, params string[] patterns);
    Task<string?> PickSaveFileAsync(string title, string defaultName, params string[] patterns);
}
```

- `IDialogService` 的 UI 实现 MUST 在主窗口 `TopLevel` 上执行，禁止在多线程后台直接调用。
- 需要显示模态对话框（`Window.ShowDialog`）的复杂场景 SHOULD 由 `IDialogService` 暴露专用方法（如 `ShowEditOrderDialogAsync(Order order)`），而非让 ViewModel 自己构造窗口。
- 用户可见的按钮文案 MUST 通过资源或常量提供，禁止在服务内部散落中文/英文字符串。

---

## 11. 样式、资源与主题

- 应用 MUST 在 `App.axaml` 中统一设置主题与全局样式：

```xml
<Application.Styles>
    <FluentTheme />
    <StyleInclude Source="avares://MyApp/Styles/AppStyles.axaml" />
</Application.Styles>
```

- 主题 SHOULD 支持浅色/深色切换，使用 `ThemeVariant` 与资源键，禁止硬编码颜色：

```xml
<ResourceDictionary xmlns="https://github.com/avaloniaui">
    <SolidColorBrush x:Key="AppPrimaryBrush">#3B82F6</SolidColorBrush>
    <Thickness x:Key="AppContentPadding">16</Thickness>
</ResourceDictionary>
```

- 需要跟随主题变化的资源 MUST 使用 `DynamicResource` 引用；不变的结构化资源可用 `StaticResource`。
- 图标 MUST 使用矢量资源，禁止位图与字体图标，具体约定见 11.1。
- 全局资源键 SHOULD 语义化命名（如 `AppPrimaryBrush`、`AppPadding`）。
- 重复的可复用外观 SHOULD 用 `ControlTheme` 定义（见第 12 章），不要用多层 `Style` 选择器硬堆。

### 11.1 图标规范（Subline 项目约定）

**唯一图标源：Fluent System Icons**（<https://github.com/microsoft/fluentui-system-icons>，MIT License）。

- 所有图标 MUST 以 `PathGeometry` 资源集中在 `src/Subline.App/Styles/Icons.axaml`，并通过 `App.axaml` 的 `ResourceDictionary.MergedDictionaries` 全局引入。
- 资源键命名 MUST 为 `Icon.<语义名>`（PascalCase），如 `Icon.Add`、`Icon.Dismiss`、`Icon.ChevronLeft`；同一语义只允许存在一个键。
- View 中使用 MUST 通过 `PathIcon` + `StaticResource` 渲染：

```xml
<PathIcon Data="{StaticResource Icon.Add}" Width="12" Height="12" />
```

- 颜色 MUST 由 `Foreground`（含继承、`DynamicResource` 画刷、`Binding`）决定，MUST NOT 在路径资源内写死填充色，以保证换肤与禁用态生效。
- 尺寸约定（`PathIcon.Width/Height`，单位 px）：窗口按钮 9–10；工具栏按钮 11–12；列表行内图标 11–12；侧栏导航 12–13；空状态大图标 20+。图标 MUST 用 `Width/Height` 控制大小，禁止用 `FontSize`、`ScaleTransform` 之类变形手段。
- **禁止**用 Unicode 符号充当图标（如 `✕ ↑ ↓ ▣ ♪ ≡ ◈ ‹ › ⇄ ＋`）、禁止 Segoe Fluent/MDL2 字体图标、禁止在 View 内写内联路径字符串、禁止在 C# 中返回图标字符拼进文本属性。
- 领域类型图标（视频/音频/字幕/全部）MUST 经 `src/Subline.App/Converters/BatchFileIconConverter.cs`（资源键 `FileTypeIcon`）从 `BatchFileType` 映射：

```xml
<PathIcon Data="{Binding Type, Converter={StaticResource FileTypeIcon}}"
          Width="11" Height="11" Foreground="{Binding AccentBrush}" />
```

- 新增图标流程（MUST 按此执行，不得凭记忆手写路径）：
  1. 从 npm CDN 取官方 SVG：`https://cdn.jsdelivr.net/npm/@fluentui/svg-icons@latest/icons/{snake_name}_{size}_{variant}.svg`（如 `add_16_regular.svg`）；`raw.githubusercontent.com` 的目录链接易 404，不作为首选。
  2. 读取 SVG 中 `<path d="..." />` 的 `d` 值。
  3. 追加到 `Icons.axaml`：`<PathGeometry x:Key="Icon.Xxx" FillRule="NonZero" Figures="..." />`（属性写法，禁止作为元素文本内容，XAML 编译器不支持）。
  4. 如需新语义键，同步在 11.1 与本文件清单外的说明中保持一致，禁止重复添加近乎相同的图形。
- 校验：新增/替换图标后 MUST 通过 `dotnet build`（0 警告 0 错误）+ 截图目视确认图标清晰、居中、无空白方块与错位。

#### 11.1.1 已踩过的坑与避坑策略

> 详细复现与解决过程见 `.ai/troubleshooting/fluent-icons-integration.md`；遇到同类现象 MUST 先查该文档再试新方案。

| 现象 | 根因 | 规避策略 |
|---|---|---|
| `<StreamGeometry x:Key="Icon.X">路径</StreamGeometry>` 编译报 `AVLN2000: No Content property` | `StreamGeometry` 无可赋值的内容属性，XAML 编译器不支持元素文本写法 | 一律写成属性形式：`<PathGeometry x:Key="Icon.X" FillRule="NonZero" Figures="..." />` |
| 从 `raw.githubusercontent.com` 批量下载出现大量 404，并生成 14 字节假 SVG | 资产目录名/文件名不能由图标语义名反推，编号与变体不一致 | 只用 `https://cdn.jsdelivr.net/npm/@fluentui/svg-icons@latest/icons/{snake}_{size}_{variant}.svg`；下载后 MUST 校验内容含 `<svg` 且体积 > 200 B，否则重下 |
| 并行下载、`WebClient`、`api.github.com`、`registry.npmjs.org` 均被沙箱拦截 | 运行环境网络白名单有限 | 一次一个 `curl -o` 串行下载，源限定 `cdn.jsdelivr.net` / `unpkg.com`；批量脚本 MUST 逐个校验 |
| 转换器里 `Application.Current.TryFindResource(...)` 报 `CS1061` | 该方法是 `Avalonia.Controls.ResourceNodeExtensions` 的扩展方法 | 转换器文件 MUST `using Avalonia.Controls;` |
| 按钮内放两个 `PathIcon`（播放/暂停切换）编译报 `AVLN3000: Unable to set Content multiple times` | `ContentControl` 只允许一个内容元素 | 用 `<Panel>` 包住多个图标，按 `IsVisible` 切换显示 |
| 用 `sed` 批量改写资源标签"执行成功"但文件未变化 | 换行符/多行结构导致静默不匹配 | 结构化改写 MUST 用脚本并打印匹配数量，数量为 0 立即停下排查，禁止假定成功 |
| 移除 ViewModel 中的字符图标后编译通过，但界面出现空白/错位 | 遗留的 `TypeIcon`、`FileVisuals.Icon()`、`MiniStartGlyph` 等字符串属性仍被旧绑定或拼接引用 | 删除图标属性 MUST 全局搜索绑定与字符串拼接（含 `OnPropertyChanged` 调用）；「图标 + 文本」场景改为 `PathIcon` + `TextBlock` 两段布局 |
| 同一文件连续并行 `edit` 报 "File has been modified since it was last read" | 并行写冲突 | 同一文件 MUST 串行编辑；批量改动前先重新读取 |
| 截图黑屏/找不到窗口/只截到左上角 | 后台进程随 shell 退出、未按 DPI 放大 | `explorer.exe` 分离启动 + 独立截图脚本 + 按 `GetDpiForWindow/96` 放大，成品放 `.tmp/` 并清理 |

### 11.2 本地化文案（Subline 项目约定）

支持语言固定为 **简体中文（zh-Hans，回退语言）/ English（en）/ 日本語（ja）**，不新增第四种。

- 词典 MUST 位于 `src/Subline.App/Localization/Strings.{zh-Hans,en,ja}.json`，并在 `Subline.App.csproj` 中以 `<AvaloniaResource>` 嵌入；三份词典的键集合 MUST 完全一致（增删键三份同改）。
- 运行时由 `Localizer` 加载词典并注入 `Application.Current.Resources`，键名统一加前缀 `L.`；XAML 一律写 `{DynamicResource L.XXX}`，**禁止**在 XAML/ViewModel 中硬编码用户可见文案。
- ViewModel 内文案 MUST 通过注入的 `Localizer`（`Localize("Key")` / `Localize("Key", args)`）取值；`Label` 之类属性 MUST 在语言切换后重新求值并通过 `NotifyLanguageChanged()` 触发通知。
- 选择器选项：`ParamOption.Value` 是稳定标识（沿用历史中文字符串，用于匹配 `BatchData`/`FileOverrides`），**禁止翻译或改写**；显示文案走 `ParamOption.LabelKey` 对应的 `Opt.*` 键。
- 语言选择的持久化文件为 `%AppData%/Subline/settings.json`（`{"language":"en"}`）；读取 MUST 容忍 BOM 与大小写差异（`JsonSerializerDefaults.Web` + 去 BOM），解析失败回退到系统语言。
- 不翻译：演示/示例文件名、编码器与模型名（`H.264`、`NVENC`、`Faster-Whisper`）、品牌名（`Subline`）、语言自称（`简体中文`/`English`/`日本語`）。
- 新增文案后 MUST 通过 `dotnet build`（0 警告 0 错误）并核对三语言截图，重点检查侧边栏与列表行是否因文案变长截断。

### 11.3 首选项（Preferences，Subline 项目约定）

- 首选项是**唯一**的配置聚合入口，结构为**左侧 tab 列 + 右侧内容区**：`Border.modal` 内 `Grid ColumnDefinitions="172,*"`，左侧 `Button.pref-tab`（含 `.active`）列表，右侧 `ScrollViewer` 承载当前 tab 内容。
- tab 集合 MUST 由 ViewModel 提供（`PreferencesTabs`，元素为 `PreferencesTabViewModel`），XAML 用 `ItemsControl` + `DataTemplate x:DataType="vm:PreferencesTabViewModel"` 渲染；**禁止**在 XAML 里硬编码 tab 或用多层 `IsVisible` 拼接整页。
- `PreferencesTabViewModel` MUST 继承 `ObservableObject` 而**非** `ViewModelBase`——`ViewLocator` 只把 `ViewModelBase` 子类当页面解析，继承它会被误当成页面渲染。
- tab 按钮 MUST 设置 `AutomationProperties.Name="{Binding LabelKey}"`，弹窗入口按钮 MUST 设置 `AutomationProperties.Name="OpenPreferences"`；这是 UIA 自动化截图/自测唯一定位手段。
- 当前 tab 与内容页 MUST 用 `IsGeneralTabActive` / `IsVideoTabActive` 这类布尔属性驱动 `IsVisible`，**禁止**用 `Converter` 比较枚举。
- 停留的 tab MUST 持久化（`AppSettings.PreferencesTab`，取值 `"general"` / `"video"`），下次打开恢复到上次位置。
- 语言设置 MUST 位于「通用」页，**不再**单独提供设置弹窗；新增配置项时首选在对应 tab 内追加分组，而不是再加一级弹窗。
- 「通用」页的**首项** MUST 是「模型存储目录」（`ModelsRootText` / `BrowseModelsRootCommand` / `ResetModelsRootCommand`），其后才是语言与网络代理；MUST NOT 再放回「视频处理」页。
- 「通用」页的**第二项** MUST 是「全局输出目录」（`OutputDirectoryText` / `BrowseOutputDirectoryCommand` / `ResetOutputDirectoryCommand`，含只读的 `OutputDirectoryEffectiveText` 显示生效路径）；留空表示应用目录下的 `output`，保存时 MUST 规范化为绝对路径（相对路径以应用目录为基准），非法路径回落默认值。
- 「视频处理」页只管理 `ffmpeg` / `ffprobe` 可执行文件路径与检测状态：留空即自动查找；路径输入框水位提示 MUST 用 `PlaceholderText`（Avalonia 12 已弃用 `Watermark`）。标点模型路径与写入开关**不得**再出现在首选项里（见 11.12）。
- 检测状态 MUST 收敛为单一枚举状态机（`NotChecked` / `Detecting` / `Found` / `NotFound`）+ 派生的 `XxxStatusText` / `IsFfmpegStatusOk` / `IsFfmpegStatusWarn` 只读属性，状态变化统一走一个 `NotifyFfmpegStatus()` 广播；**禁止**分散多个布尔字段各自通知。

### 11.4 设置存储（Subline 项目约定）

- 配置读写 MUST 通过 `ISettingsStore`（`Current` 属性 + `Save()`），实现为 `JsonSettingsStore`，落盘 `%AppData%/Subline/settings.json`；**禁止**在 ViewModel / `Localizer` 里直接读写文件或自建 `AppSettings` 副本。
- `AppSettings` 为 POCO（`Language` / `FfmpegPath` / `FfprobePath` / `PreferencesTab`），MUST NOT 承载密钥；序列化 MUST 用 `new JsonSerializerOptions(JsonSerializerDefaults.Web)`（camelCase + 忽略大小写）并去 BOM。
- `ISettingsStore` MUST 在 `App.axaml.cs` 中**先于**其他服务构造并注册，因为 `Localizer` 与 `AddSublineMedia(o => ...)` 的选项初始化都依赖 `Current`。
- 需要「立即生效」的配置（如 ffmpeg 路径）MUST 写回 `Current` 并调用 `Save()`，同时同步到 Options 对象（`FfmpegOptions.FfmpegPath`）并调用 `IFFmpegLocator.Reset()` 清缓存。

### 11.5 媒体执行链路（Subline 项目约定）

- 队列真正执行时 MUST 走 `IMediaJobPlanner`（`MediaJobPlan`）+ `IMediaProcessor`，**禁止**在 ViewModel 里拼 ffmpeg 参数或调 `Process`。
- `IMediaJobPlanner.CreatePlan(type, sourcePath, group, overrides)` 只做参数解析与输出路径编排；`Subtitle` 或空 `SourcePath` 返回 `null`，此时 ViewModel 走 `RunSimulatedAsync` 保留演示数据的模拟进度。
- 输出目录 MUST 由 `OutputDirectoryResolver` 统一解析（`MediaJobPlanner.ResolveOutputDirectory(sourcePath, outputRoot)`）：根为「全局输出目录」（默认应用目录下的 `output`），每个任务占一个以源文件主名命名的子目录（非法字符替换为 `_`，超长截断）。媒体、转写与字幕纠错产物 MUST 共用同一任务目录，MUST NOT 再写回源文件同目录。
- 媒体产物命名：`{stem}_transcode.{ext}`、`{stem}_part{N}.{ext}`，抽音为 `{stem}.{audioExt}`。
- **截取片段 MUST 重新编码**（携带 `Video`/`Audio` 设置时不得用 `-c copy`）：`-c copy` 会从最近关键帧起切导致时长漂移，且源/目标容器音频不兼容时直接报 `Invalid audio stream`。
- **片段 MUST 保持源画面尺寸**：`MediaJobPlanner.ForSegment` 复制转码设置时必须清空 `TargetWidth`/`TargetHeight`/`ScaleFilter`/`CropFilter`/`FrameRate`，只沿用编码器、质量、容器、音频与字幕设置。片段是「先剪出来」的中间产物，不得套用转码节的输出规格（否则 1920×1080 源会被剪成 1280×720）。
- `-ss` MUST 放在 `-i` 之前，配合 `-t`，`TargetDuration` 用于进度加权。
- `FFmpegArgumentBuilder` 的 `CommonPrefix` MUST 含 `-progress pipe:1 -nostats`，否则 `FFmpegProgress` 收不到进度。
- `FFmpegEncoderCatalog` 仅凭 `-encoders` 判断硬件可用并不可靠（无驱动的机器也会列出 `h264_nvenc`）：`MediaProcessor` MUST 在硬件编码失败时用软件编码器（`H264Software`/`HevcSoftware`）重试同一 `MediaJobStep`。
- `MediaProcessor` 取消 MUST 返回 `MediaJobResult(Canceled: true)`（不抛异常），失败时 MUST 删除半成品文件。
- 字幕纠错 / 翻译 MUST 走 `ISubtitleCorrectionService`（`Subline.Ai.Subtitles`）：`SubtitleDocumentReader` 读取 SRT / ASS(SSA) → 按「字符预算 4000 + 条数上限 120」切批（短字幕自然只有一批）→ 每批只提交纯文本行 → 接收模型返回的文本 → 沿用源时间轴另存 UTF-8 无 BOM 的 `{stem}.*.srt` 与 `.txt`。MUST NOT 要求模型返回行号 JSON 协议。
- 每批返回 MUST 校验行数：与输入条数一致才采用；不一致时 MUST 追加一次「严格 N 行」要求重试；仍不一致 MUST 把该批二分后继续重试（ASR 字幕常被时间轴切成半句，模型容易合并成整句，小批更稳），只有拆到 `MinSplitLines` 条以下仍失败才回退这一小段原文，回退条数计入 `RevertedCount`。MUST NOT 写出错位字幕，也 MUST NOT 因单段对不齐中断整个任务。网络 / HTTP 异常 MUST 直接抛出让任务失败，MUST NOT 静默回退。
- system 提示词 MUST 原样使用 `translatePrompt` 对应的提示词库内容（缺失时回落 `CorrectionTranslationDefaults`），MUST NOT 追加 SRT / JSON 等格式约束文案；格式适配由代码完成。纠错+翻译时目标语言作为 user prompt 首行输入，MUST NOT 改写提示词。
- 模型输出 MAY 带 Markdown 围栏或 `1.` 序号前缀，服务 MUST 清理；输出条数与原文不一致时 MUST 抛错提示用户，MUST NOT 静默写出错位字幕。
- 调试模式（`AppSettings.DebugMode`，首选项「通用」页末尾的开关）开启时，任务执行 MUST 统一采集调试信息并写入任务输出目录的 `{stem}.debug.log`：任务元信息与运行环境、生效参数（参数组 + 文件覆盖）、媒体步骤参数与完整 ffmpeg 命令行 / stderr / 退出码 / 耗时、ASR 分段与逐段识别结果、大模型请求与原始返回。字幕纠错/翻译 MAY 额外写 `{stem}.{suffix}.llm.txt`。任务日志 MUST 给出 `{stem}.debug.log` 路径。
- 调试采集 MUST 通过 `Subline.Core.Diagnostics.IDebugTrace` 抽象完成：Core / Media / Ai 层 MUST NOT 直接写盘，MUST NOT 依赖 `AppSettings`；关闭调试模式时调用方 MUST 传 `null`，各层 MUST NOT 因此产生额外文件或改变主流程。落盘统一由 App 层的 `TaskDebugLog` 负责。
- 调试日志写盘失败 MUST 静默忽略并只在任务日志中提示，MUST NOT 让任务失败；调试日志 MUST 与任务产物同目录，MUST NOT 写入 `.tmp/`、安装目录或用户主目录等其他位置。
- 纠错 / 翻译产物 MUST 为 `{stem}.corrected.srt/.txt`（仅纠错）或 `{stem}.{lang}.srt/.txt`（纠错+翻译），MUST NOT 覆盖 ASR 的原始 `{stem}.srt`。
- 提示词 MUST 取 `translatePrompt` 参数对应的 `IPromptLibraryStore` 条目，缺失时回落 `CorrectionTranslationDefaults`；模型 MUST 取 `translateModel` 对应的远程档案，未配置时 MUST 抛出可读错误（`Toast.TranslateModelMissing`），MUST NOT 静默跳过。
- 参数面板只暴露**常见需求**：视频为输出格式 / 编码器 / 质量 / 分辨率 / 帧率 / 裁剪 / 音频编码 / 音频码率 / 字幕轨，再加片段与抽音；音频为格式 / 采样率 / 声道 / 响度 / 码率，再加片段与转写。MUST NOT 在 `ParamSchema` 中加 profile、level、pixel format、GOP、B 帧、色彩/HDR、位深、真峰值、limiter 等专业项，也不暴露 faststart（MP4/MOV 默认开启）。
- 专业能力保留在 `MediaJobPlan` + `MediaParameterResolver` 层（`profile`/`level`/`pixFmt`/`rateControl`/`bitrate`/`maxrate`/`bufsize`/`gop`/`bframes`/`scaleFilter`/`color*`/`bitDepth`/`channelLayout`/`sampleFmt`/`truePeak`/`lra`/`highpass`/`limiter` 仍可解析，未配置时全部走 auto）。UI 不暴露不等于参数失效，扩展时必须先改 Schema 再谈 UI。
- 容器由编码器强制：ProRes → `mov`、DNxHR → `mxf`、FFV1 → `mkv`，忽略用户选择的容器；MXF 容器 MUST 带 `-sn`。
- 码率单位：`ParseBitrateKbps` 中 `M` = 1000 kbps、`k` = 1 kbps；CBR/VBR 未填码率时回落 CRF，不得默认塞 6000k。
- HEVC level 走 `-x265-params level-idc=`（仅 libx265）；`hevc_nvenc` 走 `-level`，且 HDR 的 `hdr-opt` 只对 libx265 生效。

### 11.6 任务队列拖拽排序（Subline 项目约定）

- 队列行 MUST 用 `Icon.ReOrderDotsVertical` + `Border.q-handle` 作为拖拽手柄（位于行首，取代原序号列），行尾提供 `Icon.Dismiss` 删除按钮；**禁止**再提供上移/下移按钮。
- 拖拽状态 MUST 收敛在 `MainViewModel.BeginQueueDrag / UpdateQueueDropTarget / CompleteQueueDrag / CancelQueueDrag`，code-behind 只负责把指针坐标换算成行索引，MUST NOT 直接改集合顺序。
- `Border.q-row` 与手柄 MUST 有可命中背景（`Transparent` 也算），否则指针事件不触发；拖拽视觉用 `.dragging`（源行降透明）与 `.drop-target`（目标行高亮）类。
- 运行中的任务 MUST NOT 可拖拽或删除（`CanDrag` / `CanRemove`）；删除任务后对应文件状态回退为 `Pending`，队列序号 MUST 连续。
- 拖拽用 `PointerPressed` + `Pointer.Capture` + `PointerMoved` 实现，MUST NOT 依赖 `DragDrop.DoDragDrop`（与文件拖入的 OLE 拖放互相干扰）；UI 自动化无法模拟该拖拽，验证以 ViewModel 断言 + 截图为据。
- 每个队列任务 MUST 记录执行日志（`QueueTaskViewModel.Logs`，元素为 `TaskLogEntryViewModel`）；行尾 `Icon.Logs` 按钮（`ShowLogCommand`）MUST 在成功、失败、取消、运行中都可打开「执行详情」浮层，MUST NOT 只有失败才可查看。
- 日志 MUST 覆盖：任务开始、源文件与输出目录、每个步骤的起止、媒体产出一览、ffmpeg 错误输出末尾（完整 `ErrorTail`，不能只留 toast 摘要）、ASR / 纠错翻译的结果统计、最终耗时。日志写入点 MUST 收敛在 `BeginTask` / `BeginStep` / `CompleteStep` / `FinishTask` / `FailTask` / `ResetTask`，MUST NOT 在 View 层拼日志文本；`BeginTask` MUST 先 `ClearLogs()` 再重新计时。
- 「运行日志」侧栏入口（`ShowLogs`）MUST 打开当前任务或最近一个带日志的任务，MUST NOT 只弹 toast。

### 11.7 片段时间输入（Subline 项目约定）

- 时间格式统一为 `HH:MM:SS[.mmm]`；输入侧接受纯秒数 `90`、`分:秒` `1:30`、`时:分:秒` `00:01:30.5`。解析与格式化 MUST 走 `Subline.Core.SegmentTimecode`（`TryParseRange` / `TryParseRanges` / `Format`），禁止在 ViewModel 里自行 `Split` 或拼字符串。
- `MediaParameterResolver.TryParseTimecode` 的解析顺序 MUST 为：冒号分段（2 段按「分:秒」、3 段按「时:分:秒」）→ 纯数字按秒 → 最后才回落 `TimeSpan.TryParse`。**禁止**把 `TimeSpan.TryParse` 放在最前：它会把 `90` 解析成 90 天、把 `1:30` 解析成 1 小时 30 分。
- 规范化 MUST 在写入参数前完成（`SegmentsFieldViewModel.Push()` 先 `Normalize()` 再 `ApplySegments`），输入框失焦即被改写为 `HH:MM:SS`；UI 层 MUST NOT 用 Converter 做时间格式化。
- 校验状态 MUST 收敛在 `SegmentViewModel.ErrorKey`（派生 `IsInvalid` / `ErrorText`），由 `SegmentsFieldViewModel.HasInvalid` / `InvalidText` 汇总；错误键只用 `Inspector.Segments.InvalidFormat`（格式无法识别）与 `Inspector.Segments.InvalidRange`（`end <= start`）。
- 非法行 MUST 同时给出三重反馈：输入框 `Classes.invalid`（`TextBox.seg-input.invalid` → RedBrush 边框）、`ToolTip.Tip` 显示 `ErrorText`、分组标题显示「有 N 段无效」；**禁止**静默丢弃非法片段（`MediaJobPlanner` 仍会跳过 `end <= start`，但 UI 必须提前暴露）。
- 「添加片段」MUST 承接上一段：起点 = 上一段结束时间，时长 = 上一段时长；无上一段时从 `00:00:00` 起 30 秒。
- 支持整段粘贴：`start - end`（分隔符 `-`/`–`/`—`/`~`/`→`/`,`/`，`）与多条（`;`/`；`/换行）；首条填入当前行，其余插入到其后。粘贴 MUST 在 `SegmentViewModel.OnStartChanged/OnEndChanged` 中先于 `Push()` 尝试，命中即整体替换。
- 片段输入的可编辑性受该参数节开关约束（节关闭时输入框禁用）；验证以 ViewModel 断言（`.tmp/SmokeTest`）+ 参数面板截图为据。

### 11.8 参数节顺序、折叠与执行顺序（Subline 项目约定）

- 参数节**显示顺序**的唯一真源是 `MainViewModel.GetSectionOrder(BatchFileType)`（内部字典 `_sectionOrder`），驱动 `BuildInspector()` 的渲染顺序与 `BatchFileItemViewModel.RefreshChips()` 的行内操作芯片顺序。
- 参数节**执行顺序**的唯一真源是 `ParamSchema.ExecutionOrder(BatchFileType)`（经 `MainViewModel.GetExecutionOrder` 暴露），驱动 `BuildSteps()` 的队列步骤与 `IMediaJobPlanner.CreatePlan(..., sectionOrder)`。拖拽**只改显示顺序**，MUST NOT 改变执行顺序。
- 默认顺序：视频 `extractAudio → asr → translate → tts → transcode → extractSegments`（6 节）；音频 `asr → translate → tts → transcode → extractSegments`（5 节）；字幕 `translate → tts`（2 节）。`ParamSchema` 的节数组与 `MediaJobPlanner.VideoOrder` / `AudioOrder` MUST 保持一致。
- 媒体步骤必然整体先于文本步骤：`RunTaskAsync` 先跑 `ExtractAudio` 步骤，再转写，最后跑其余媒体步骤（转码 / 片段）。转写直接从源文件解码，**不依赖**抽音产物；自动补前置只发生在 翻译 / 配音 → 转写。
- 视频 / 音频 / 字幕均**不提供独立「纠错」节**；标点由 ASR 原生标点或外部标点模型处理，`ParamSchema.SubtitleExecution` 不包含 `"proofread"`。
- 参数节 MUST 默认**全部关闭且折叠**（`ParameterSet.Ops` 初始为空，`ParamSectionDef` 不提供默认启用字段）；用户勾选后才参与处理。
- 文件列表行的操作芯片 MUST 只反映**已启用**的节：`BatchFileItemViewModel.RefreshChips()` 跳过 `isOn == false` 的节，`OpChipViewModel` 只有 `Label`（无 `IsOn`），XAML 固定写 `Classes="op-chip on"`。默认态列表行 MUST NOT 出现任何功能芯片（只有「N 项覆盖」这类文件级徽标可保留）；芯片列宽用 `Auto`。
- 「启用」与「折叠」是两个独立状态：`IsEnabled`（复选框）决定是否参与处理，`IsExpanded`（箭头）只决定字段区显隐。勾选时自动展开一次，取消勾选**不**强制收起；未启用的节也允许手动展开查看参数。
- 展开状态 MUST 记忆在 `MainViewModel._sectionExpanded`（按 opKey），切换文件 / 类型后经 `BuildInspector` 恢复；字段区用 `IsVisible="{Binding IsExpanded}"` 直接移除，MUST NOT 用高度动画或 `Opacity` 占位。
- 节头 MUST 为「复选框 + 标题 | 状态文字 | 展开箭头 | 拖拽手柄」四段布局；箭头用 `Icon.ChevronRight` + `Button.sec-arrow`，展开时 `Classes.expanded` 旋转 90°，MUST NOT 用文字符号充当箭头。
- 折叠且已启用时 MUST 在标题下显示参数摘要（`ParamSectionViewModel.SummaryText`，取前 2 个字段的 `DisplayText`，以 ` · ` 连接）；摘要行 `TextBlock.sec-summary` 仅在 `IsSummaryVisible`（折叠 + 已启用 + 非空）显示，`OnParamsEdited` 后经 `RefreshSectionSummaries()` 刷新。
- 用户调整后的顺序 MUST 写入 `AppSettings.SectionOrder`（键 `video` / `audio` / `subtitle`，值为 opKey 列表）并 `Save()`；读取 MUST 经 `NormalizeSectionOrder` 过滤未知键、补齐缺失项，避免旧配置导致节丢失。
- 字幕的两个节（翻译 / 配音）`IsReorderable == false`，不显示手柄，也不参与排序。
- 新增参数节 MUST 同时更新 `ParamSchema` 能力池 + 对应类型数组 + `ExecutionOrder`、`BuildSteps` 的 `opKey → Step.*` 映射，以及三语词典。
- 拖拽交互：`Border.sec-handle` 手柄 `PointerPressed` → `BeginSectionDrag`，移动经 `UpdateSectionDropTarget` 高亮目标节，释放走 `CompleteSectionDrag`（`MoveSectionTo` + 持久化 + 重建面板），`PointerCaptureLost` 走 `CancelSectionDrag`。code-behind 只负责把指针坐标换算成节索引（`SectionIndexAt`），MUST NOT 直接改顺序。
- 视觉：源节 `.dragging`（降透明），目标节 `.drop-target`（强调边框 + 提亮底色）；手柄 `Cursor=SizeNorthSouth`，图标只能用 `Icon.ReOrderDotsVertical`。
- 验证：ViewModel 断言（默认顺序、默认折叠、勾选自动展开、拖动标记、拖后芯片跟随显示顺序而队列步骤保持执行顺序、设置落盘）+ 参数面板截图；UI 自动化无法模拟该指针拖拽，**不得**以自动化点击结果作为通过依据。

### 11.9 插入指示、清空列表与动效（Subline 项目约定）

- 拖拽语义是**插入位**而非「替换目标」：`UpdateSectionDropTarget(int index, bool insertAfter = false)` / `UpdateQueueDropTarget(...)` 同时维护 `IsDropTarget`、`IsDropBefore`、`IsDropAfter` 三个标记；`CompleteXxxDrag` 按 `IsDropAfter` 计算 `target + 1` 后交给 `MoveXxxTo`。
- `MoveSectionTo` / `MoveTaskTo` MUST 处理「移除源后再插入」的索引偏移：`slot > from` 时 `slot--`，`slot == from` 直接早退。否则向后拖动会差一位。
- code-behind 只负责把指针坐标换算成行索引并给出插入方向（半行高以下视为 `insertAfter`），MUST NOT 直接改集合顺序；`CancelXxxDrag` MUST 一次性清理 `IsDragging` / `IsDropTarget` / `IsDropBefore` / `IsDropAfter`。
- 插入指示统一用 `Panel.insert-mark` 组合：内含 `Border.insert-line`（高 2、两端淡出的 `LinearGradientBrush`、带发光 `BoxShadow`）与两个 `Ellipse.insert-dot`（直径 6、`AccentBrush`，左右各一），整组 `IsHitTestVisible=False`；`Height=8` + `Margin="-10,-4,-10,-4"` 让标记中心正好落在行/节边界且不改变布局（参数节版 margin 为 `-12,-4,-12,-4` 以抵消 `Padding=12`）。放在行/节的 `Panel` 顶层并以上下 `VerticalAlignment` 区分；显示状态 MUST 绑定 `Opacity="{Binding IsDropXxx, Converter={StaticResource BoolToOpacity}}"` 而非 `IsVisible`，以便淡入淡出，且不会因显隐切换引发布局跳动。
- 「清空列表」按钮文案 MUST 走 `Toolbar.ClearList`（中文「清空列表」），由 `MainViewModel.ClearFilesCommand` 实现：列表为空时只提示 `Toast.ListEmpty`；非空时 MUST 先取消 `_runCts`、`CancelQueueDrag()`，再清空 `_files` / `_queue` 并复位 `ActiveFile` / `IsFileMode` / `QueueRunning`，最后统一 `RebuildGroups` / `BuildInspector` / `RefreshQueue` / `NotifyCounts` / `RefreshSelectionCounts`。按钮 MUST 带 `AutomationProperties.Name="ClearList"` 供 UIA 自测定位。
- 列表为空 MUST 显示空状态（`IsFilesEmpty` → `L.Empty.NoFiles` / `L.Empty.NoFilesHint` + `Icon.Files`），禁止留下整片空白；`IsFilesEmpty` MUST 在 `NotifyCounts()` 中广播，任何增删文件路径都无需单独通知。
- 动效 MUST 用 `Transitions`（`BrushTransition` / `DoubleTransition` / `TransformOperationsTransition`）实现，时长统一 0.15–0.20s 并带 `Easing="CubicEaseOut"`；MUST NOT 在 code-behind 用计时器逐帧改属性，也 MUST NOT 用 `Style.Animations` 做列表行入场——列表一旦 `RefreshQueue` / 重建，动画会对**所有**行重播，表现为整表闪动，必须改用元素级 `Transitions`。
- Toast MUST 用 `Classes.toast-visible="{Binding IsToastVisible}"` 驱动（样式默认 `Opacity=0` + `RenderTransform=translateY(10px)`，`.toast-visible` 置为 `Opacity=1` + `translateY(0px)`），实现上滑淡入淡出；MUST NOT 用 `IsVisible` 切换，否则失去过渡且会遮挡命中区域（同时 MUST 保留 `IsHitTestVisible=False`）。
- `TextBox` 文本垂直居中 MUST 同时设置 `VerticalContentAlignment=Center`；仅有 `TextAlignment=Center` 只影响水平方向。
- 需要背景过渡（`BrushTransition Property="Background"`）的控件，静止态透明背景 MUST 用 `ClearBrush`（`#00000000`）；`Transparent` 是白色透明，插值中途会闪亮灰（详见 §18.1）。
- Fluent 默认交互画刷（`ButtonBackgroundPointerOver`、`SystemControlHighlightList*`、`TextControlBackgroundPointerOver`、`ComboBoxBackgroundPointerOver`）已在 `App.axaml` 重定向为项目色板；新增控件前先确认是否命中这些键。
- 弹窗与遮罩 MUST 用类驱动而非 `IsVisible`：`Border.modal` 默认 `Opacity=0` + `scale(0.96)`，外层 `Grid.overlay` 默认 `Opacity=0` + `IsHitTestVisible=False`；打开时绑 `Classes.modal-visible` / `Classes.overlay-visible`，关闭即移除。**禁止**把 `IsVisible` 与过渡混用——`IsVisible=False` 会直接从可视树移除，过渡没有播放机会。
- `Border.modal` 全局样式含 `MaxHeight="620"`，比它高的弹窗 MUST 在实例上同时覆盖 `Height` 与 `MaxHeight`（否则只改 `Height` 会被静默钳制，表现为内容被底部裁掉）。弹窗内容 MUST 由独立 `UserControl`（如 `Views/ModelsView`）承载，`DataContext` 绑对应子 ViewModel，弹窗只负责外框与尺寸。
- 参数面板伸缩：外层 `Border.inspector` 用 `DoubleTransition Property="Width"`，rail / body 两态 MUST 用 `Opacity` + `IsHitTestVisible` 双向绑定（`IsInspectorCollapsed` / `!IsInspectorCollapsed`）而非 `IsVisible`，否则宽度过渡时内容会瞬间消失。
- 左侧边栏同样分两态：展开 `178`（图标 + 文案 + 计数徽标，`Grid.side-body`）与收起 `56`（仅图标 rail，`Grid.side-rail`，按钮用 `Button.side-icon` 40×32 + `ToolTip`），宽度由 `SidebarWidth` 驱动并经 `Border.sidebar` 的 `DoubleTransition` 过渡。切换按钮为**骑在侧栏右边框正中**的圆形按钮（`Button.side-toggle` 26×26、`RenderTransform="translateX(13px)"`、`Panel.ZIndex=10`、`AutomationProperties.Name="ToggleSidebar"`），展开态显示 `Icon.ChevronLeft`、收起态显示 `Icon.ChevronRight`；垂直位置由样式 `Margin` 对齐第一个菜单项（展开 `0,36,0,0`，收起 `0,15,0,0`，与 `SideIconAll` 同行）。收起态 MUST 保留全部 7 个入口（4 类型 + 模型/首选项/日志）且可点击，禁止只做视觉隐藏。
- 窗口最大化 / 最小化 / 恢复：动画 MUST 作用于**带背景的最外层** `Border.root-content`（`Name="RootFrame"`，即 `Window.Content` 根节点），MUST NOT 只作用于内层 `Grid`——否则缩放时外框与背景纹丝不动，只有内容在动；用 `TransformOperationsTransition RenderTransform` 做 `scale(0.985)→scale(1)` 回弹，`RenderTransformOrigin` MUST 写 `50%,50%`（写 `0.5,0.5` 会被当作**绝对像素**，表现为从左上角抖动）。**根 Border 的 `Opacity` MUST 恒为 1**：`WindowState` 变化期间设 `Opacity < 1`（哪怕只低到 0.55）会强制整棵树创建离屏 alpha 图层，尺寸跳变帧上的图层重建表现为文件列表闪烁；因此 `DoubleTransition Opacity` 不得参与状态切换动画，最小化也 MUST NOT 设 `Opacity=0`（只播 `scale(0.985)` + `await Task.Delay(110)` 再设 `WindowState.Minimized`）。`ToggleMaximize` MUST 在改 `WindowState` **之前**把 `RenderTransform` 设为 `scale(0.985)`，状态回调里再复位为 `scale(1)` 并兜底 `Opacity=1`。

### 11.10 模型下载与安装（Subline 项目约定）

- 模型清单唯一真源是内嵌 `src/Subline.Ai/Models/models.json`（`EmbeddedResource`，由 `ModelCatalog` 反序列化）；若存在 `%AppData%/Subline/models.json` 则覆盖内置清单，解析失败静默回退。字段：`id` / `name` / `kind`（`asr` / `punctuation` / `tts`，缺省 `asr`）/ `priority` / `languages`（语言代码数组）/ `isStreaming` / `quantization` / `sizeBytes` / `fileName` / `archive`（`tarBz2` / `zip`）/ `requiredFiles`（安装判定所需的文件名数组，可含 `*` / `?` 通配）/ `description`（`zh-Hans` / `en` / `ja` 三语对象）/ `downloadUrls`（数组）。UI MUST 从 `IModelInstaller` + `ModelCatalog` 读取，MUST NOT 在 XAML/ViewModel 里硬编码模型名或下载地址。
- 模型用途经 `ModelDescriptor.Kind`（`ModelKind`）区分：卡片 `KindText` 走 `Models.Kind.Asr` / `Models.Kind.Punctuation` / `Models.Kind.Tts`，设备选择 `ComboBox` 仅对 `Asr` 显示（`IsDeviceSelectable`），MUST NOT 用模型名或 `isStreaming` 推断用途。新增用途时同步补三语 `Models.Kind.*` 键。
- 多下载地址 MUST 按 `downloadUrls` 顺序尝试：单个地址失败后先删除 `.part` 再切换下一个，全部失败才抛 `IOException` 并汇总各地址错误；取消 MUST 立即中止且不再切换地址。
- 模型简介与语言 MUST 在列表卡片中展示：语言经 `Lang.{code}` 键本地化（现有 `zh` / `en` / `ja` / `ko` / `yue` / `es` / `de` / `fr` / `multilingual`），简介按 `Localizer.Current` 从 `description` 取值（缺失回退 `zh-Hans`）；语言切换时 MUST 通知 `LanguagesText` 与 `Description`。新增语言代码三份词典必须同时补齐。
- 安装根目录默认**应用根目录下的 `models/<ModelId>`**（`AppContext.BaseDirectory` + `models`，便携式部署，重装前需自行备份），可由首选项「通用」页首项的「模型存储目录」覆盖（`AppSettings.ModelsRoot` → `ModelOptions.ModelsRoot`，留空回退默认；非法路径回退默认）。`ModelInstaller.ModelsRoot` MUST 从 `ModelOptions` 实时解析（计算属性），MUST NOT 在构造时固化为只读字段，否则设置变更后需重启。下载缓存 `<ModelsRoot>/.downloads/<FileName>`，传输中为 `.part`（续传）；解压暂存 `<ModelsRoot>/.downloads/staging/<Id>-<guid>`。安装判定 = 目录存在且 `requiredFiles` 全部命中；未声明 `requiredFiles` 的旧条目退回「递归含 `*.onnx`」。
- **不引入压缩库**：本机 NuGet 全局包目录不可写（新建目录被拒），`SharpCompress 0.50.7` / `SharpZipLib 1.4.2` 均无法安装，能装的 `0.30.1` 会引入 NU1902 漏洞告警。tar.bz2 MUST 调用系统 bsdtar（`C:\Windows\System32\tar.exe`，已验证 `tar -xjf` 支持 bz2），zip MUST 用 `System.IO.Compression.ZipFile`。
- 解压 MUST 先落到专属 staging，逐条目校验目标路径包含在 staging 内（防 `../` 越界），再若 staging 只有单一顶层目录则上提一层，最后 `Directory.Move` 到安装目录；失败/取消 MUST 清理 staging 与半成品。
- 下载器 MUST 使用 **`Downloader` 5.10.1**（`DownloadService` + `DownloadConfiguration`），MUST NOT 手写 `HttpClient` 分块/续传。固定配置：`ChunkCount=4`、`ParallelDownload=true`、`ParallelCount=2`、`MaxTryAgainOnFailure=3`、`EnableAutoResumeDownload=true`、`DownloadFileExtension=".part"`、`FileExistPolicy=IgnoreDownload`、`CheckDiskSizeBeforeDownload=true`、`MaximumMemoryBufferBytes=64MB`、`RequestConfiguration.Proxy = ProxyFactory.Create(network)`。
- `DownloadFileTaskAsync` **失败/取消不抛异常**：结果只能从 `DownloadFileCompleted` 的 `e.Error` / `e.Cancelled` 或 `service.Status` 判定。取消 MUST 先 `ThrowIfCancellationRequested()`，再把 `e.Error is OperationCanceledException` 转换为 `OperationCanceledException`，否则 UI 会把用户取消误报成「下载失败」。
- 进度 MUST 用 `e.ReceivedBytesSize` / `e.TotalBytesToReceive` 上报（`TotalBytesToReceive <= 0` 时回退 `ModelDescriptor.SizeBytes`），**禁止**用 `ProgressPercentage` 反推已下载字节——该值在下载早期恒为 0，表现为进度条长时间不动。进度经 `IProgress<ModelInstallProgress>` 回传并按 ≥120ms 节流，阶段为 `Downloading → Extracting → Completed`。
- 下载失败 MAY 保留 `.part` 以便续传；取消后 UI 回 `NotInstalled`，再次点击下载由 `EnableAutoResumeDownload` 接管。
- **写盘释放顺序**：若自行写盘，`FileStream` MUST 在 `File.Move` 之前 Dispose。禁止用声明式 `await using var`（释放点在整个语句块末尾），MUST 用显式嵌套 `await using (...) { ... }` 块。（Downloader 下载路径内部已处理重命名）
- 代理唯一入口是 `Subline.Core.Options.NetworkOptions`（`ProxyEnabled` / `ProxyUrl`）+ `Subline.Ai.ProxyFactory`；`ModelInstaller` 经 `RequestConfiguration.Proxy`、`AddHttpClient<ILlmClient>` 的 PrimaryHandler 经 `ProxyFactory.CreateHandler` 装配。UI 入口在首选项「通用」页底部的「网络代理」区（`ProxyEnabled` / `ProxyUrlText` / `ProxyStatusText`），MUST NOT 在下载器内部各自 new `WebProxy`。
- 代理地址 MUST 校验为绝对 `http`/`https` URI 后才能生效；非法时界面提示且回落到直连。保存走 `AppSettings.ProxyEnabled` / `ProxyUrl` 并经 `ISettingsStore.Save()` 落盘。
- 模型管理页（侧栏「工具 → 模型」，页面而非弹窗）的操作按钮随状态切换（下载 / 取消 / 删除 / 重试），取消态 MUST 保持可点击；运行设备 `ComboBox` 仅在该模型已安装时启用。

### 11.11 语音转写（Subline 项目约定）

- 离线转写 GET 走 `Subline.Ai.Speech.ITranscriptionService`（`TranscriptionService`），由 `App` 在 `RunTaskAsync` 中编排：先执行 `ExtractAudio` 媒体步骤，再跑转写，最后执行其余媒体步骤（转码 / 片段）；只开转写（无媒体步骤）时 MUST NOT 落到 `RunSimulatedAsync`。
- 执行拆分复用 `MediaJobPlan` 的 record `with { Steps = ... }`：`ExtractAudio` 与其余步骤各自构建子计划分别调用 `IMediaProcessor.ProcessAsync`（每个 `MediaJobStep` 均从 `plan.SourcePath` 构建参数，步骤间无链式依赖）。
- 配音（`tts`）当前**未接入引擎**：`MediaStepKind` 无 Tts，`RunTaskAsync` 检测到 tts 启用时只提示 `Toast.TtsNotAvailable`，MUST NOT 假装成功或为其模拟进度；接入时再补 `ITtsService` 与步骤。
- 引擎固定为 **sherpa-onnx + SenseVoice int8**（`org.k2fsa.sherpa.onnx` 1.13.8 + `Org.K2fsa.Sherpa.Onnx.Runtime.*`，离线 NuGet 缓存已具备）。模型目录取 `IModelInstaller.ModelsRoot/{AsrModelCatalog.SenseVoiceDirectoryName}`，必需 `model.int8.onnx` + `tokens.txt`；缺模型 MUST 抛出可读异常并走 `FailTask`，不得静默跳过。
- 音频统一由 ffmpeg 解码为 **16 kHz 单声道 f32le**（`FfmpegPcmDecoder`），PCM 从 stdout 直读、`-progress pipe:2` 走 stderr 解析 `out_time_us`，MUST NOT 落临时 PCM 文件。
- `sherpa-onnx` 配置类型使用**公共字段**而非属性（`OfflineModelConfig.SenseVoice` / `OfflineSenseVoiceModelConfig.Model|Language|UseInverseTextNormalization`），识别调用为 `OfflineRecognizer.Decode(OfflineStream)` + `stream.Result.Text`；MUST NOT 编造 `DecodeStream` / `result.Lang` 之类不存在的成员。
- VAD 固定开启（`MediaParameterResolver.ResolveAsr` 恒为 `UseVad: true`，UI 不暴露开关）。VAD 抽象为 `ISpeechSegmenter`：优先 `SileroVadSegmenter`，初始化失败 MUST 回退 `EnergySegmenter`（30ms 帧 RMS + 峰值 12% 阈值 + 350ms 合并），`Vad == 关闭` 时用 `WholeAudioSegmenter`（仅 CLI/测试或分段结果为空时可达）。`SileroVad` 2.1.0 依赖 `Microsoft.ML.OnnxRuntime.Managed` **1.30.0**，而 sherpa 运行时自带原生 `onnxruntime.dll` 1.28.2 → 版本校验必然失败，当前环境实际走能量分段；升级前 MUST NOT 声称使用 Silero 模型。
- 字幕输出到源文件同目录 `Subline/`：`{stem}.srt` + `{stem}.txt`，UTF-8 无 BOM；行长按语言**自动决定**（CJK 22 字、拉丁 42 字，由 `SubtitleWriter.BuildCues` 在 `MaxCharsPerLine <= 0` 时按断行模式取默认值，UI 不暴露行长参数），末条时间 MUST NOT 超出 VAD 片段结束。
- **整句优先**：分段层 `SentenceAlignedSegmenter` 先把 ≤0.6s 的停顿合并、把 >12s 的长段在最安静窗口切开；文本层 `SubtitleWriter.MergeToSentences` 再按 ≤0.8s 停顿或强标点归并成句。切分 MUST 优先落在**子段时间边界**（保留 `RecognizedSegment` 的原始 `Start/End`，时间轴取子段真实区间），仅当单个子段本身超长时才在段内切。
- 行宽允许 **1.2 倍上浮**（`StretchFactor`）：整句长度 ≤ `maxChars × 1.2` 时 MUST 保持单条，禁止为凑行宽把一句话拆成「正文 + 短尾」。无标点可断时按 `ceil(len/2)` 均分，MUST NOT 前满后短（如 22 字 + 3 字）。
- 当前 SenseVoice int8 模型在 sherpa 下**不输出任何标点**（`UseInverseTextNormalization` 0/1 结果一致），因此中文断句 MUST 依赖音频停顿而非标点；`SplitSentences`/`FindBreak` 仅作为带标点文本（英文或未来模型）的补充路径。
- `UseVad == false` 时走 `WholeAudioSegmenter` 整段识别，无停顿信息，字幕只能按行宽切分（可接受的退化），MUST NOT 声称与开启 VAD 效果一致。
- **按语言分支断行**：`SubtitleLineBreakers.Resolve(language, sampleText)` 是唯一入口——`zh` / `zh-hans` / `zh-cn` / `ja` / `yue` / `ko` → `CjkLineBreaker`（按字符切、尊重 VAD 子段边界）；`en` / `es` / `de` / `fr` / `it` / `pt` / `ru` → `LatinLineBreaker`（按词切）；语言为空时按 CJK 字符占比 ≥ 20% 探测，探测不出回落 CJK。MUST NOT 在 `SubtitleWriter` 里再写语言 switch。
- **CJK 规则**：`Split` 先按强标点分句，再优先在 `WeakBreaks`（逗号/顿号/分号/冒号/空格）处断；短组 MUST NOT 为凑长度合并（会破坏「在停顿处断句」），仅在单个子段自身超长时才段内切。
- **Latin 规则（词级动态规划）**：`LatinLineBreaker.Append` 对整句做 DP，总代价 = 行长代价（`LineCost`：贴近 `maxChars` 最优，`maxChars`～`1.2×` 区间轻罚，`< 0.6×` 记碎片罚）+ 断点代价（`CutCost`）。MUST NOT 退回「按字符预算贪心 + 事后均分」。判定口径分三条：
  - **行尾禁止悬空虚词**：`WeakEndings ∪ Connectors` 命中即重罚，集合含冠词/介词/连词/be 与助动词/代词/`there`/`here`/`going`/`supposed`/`lot`，以及 `i'm`/`we're`/`they're`/`don't`/`can't` 等缩写。`WeakEndings` 不收录 `more`/`most`/`very`/`only`/`like` 这类程度副词——它们在行尾可接受。
  - **行首只硬禁冠词与限定词**：`BadLeadings` 仅含 `the/this/that/these/those/my/your/our/their…`，命中重罚；介词（`to/of/in/for…`）只给轻罚，允许「to something more production ready」这类介词短语起行；**连词起行合法**（`And/So/But/Then` 是自然分句起点），MUST NOT 为了躲避连词起行把上一行逼成 `…AND`/`…TO` 结尾。
  - 动词+宾语（`TransitiveVerbs` + `Particles`）不得断行；含数字 token（`HTTP/2`、`1000`、`ASP.NET`）整体不切。
  - 标点恢复默认**只服务切分**，MUST NOT 向字幕文本写入标点；用户在「转写」参数节开启「将标点写入字幕文本」后才可写入（见 11.12）。
- **Latin 分组（存在真实停顿时）**：`LatinGrouper` 以同样的 DP 在 `RecognizedSegment` 边界上分组，断点代价 = 停停顿奖励（`gap`）+ 悬空虚词/坏行首/动词宾语罚分，`SubtitleWriter.AppendBlockCues` 仅在 Latin 模式走它。密集口语（实测几乎所有停顿 < 0.35s，且 `EnergySegmenter` 合并 < 0.35s、`SentenceAlignedSegmenter` 合并 ≤ 0.6s 后子段间隙为 0）时分组退化为按子段直切，真正决定断点的是词级 DP——MUST NOT 假设文本层一定拿得到停顿信息。
- **Latin 句子归并**：停顿 > `LatinSentenceGapSeconds`（1.2s）断句；若停顿 ≤ `LatinBridgeGapSeconds`（3.0s）且「左段以虚词结尾」或「右段以连接词开头」，视为语法未闭合，MUST 桥接为同一句。句内 VAD 子段边界不是断行理由，短组（< `maxChars × 0.6`）MUST 并入相邻组再统一切分。
- 断行质量的离线回归用 `.tmp/EnBreak`：`dotnet run --project .tmp/EnBreak -- --asr ../audio/en-sample.wav segments-en.json` 生成**真实** VAD 分段（3 分钟英文样本），再 `dotnet run --project .tmp/EnBreak` 跑 `BuildCues` 统计条数/中位字符/最大长度/虚词结尾/坏行首/碎片。验收基线：虚词结尾 ≤ 5%、坏行首 ≤ 10%、无 < 24 字符碎片、单行 ≤ `maxChars × 1.2`。MUST NOT 用被本工具输出覆盖过的 `.srt` 当基线（时间轴已被按字数均分、成为环状对比）。
- 进度语义：解码 0–30%、分段 30–40%、逐段识别 40–90%、写盘 100%；`MainViewModel.ApplyAsrProgress` 按步骤进度平均值汇总，MUST NOT 另建计时器模拟。
- 语言标签到 SenseVoice 代码的映射集中在 `AsrModelCatalog.ResolveLanguage`（`中文→zh`、`英文→en`、`自动检测→auto`），MUST NOT 在 ViewModel 内散落 switch。

### 11.12 标点恢复（Subline 项目约定）

- 引擎为 sherpa-onnx **离线标点**（ct-transformer int8，模型目录含 `model.int8.onnx`、`tokens.json`）；模型 `punctuations` 只有中文（`<unk>,_,，,。,？,、`），英文输入同样输出全角标点。
- C# 绑定 1.13.8 **没有任何标点类型**，必须 P/Invoke 原生 `sherpa-onnx-c-api.dll`：
  - `SherpaOnnxCreateOfflinePunctuation` / `SherpaOnnxDestroyOfflinePunctuation`
  - 推理入口是 **`SherpaOfflinePunctuationAddPunct`**（**没有 `Onnx` 前缀**），文本释放用 `SherpaOfflinePunctuationFreeText`
  - 配置结构体：`{ const char* ct_transformer; int32 num_threads; int32 debug; const char* provider; }`，外层再包一个 `model` 字段
- `PunctuationRestorer` 懒加载原生句柄，加载失败只回退原文、不抛给 UI；设置变更时调用 `Reset()` 释放句柄以便重新加载。
- 恢复结果按 `。？!` 切块，块时间按「去标点后的字符数」比例分配；`RecognizedSegment.EndsSentenceHint` 传给 `SubtitleWriter.MergeToSentences` 作为句界，MUST NOT 依赖写入文本的标点来判断。
- 默认不写入字幕文本：剥离标点时 Latin 模式 MUST 用空格替换标点，再压缩连续空格；直接删除会把 `hello，how` 拼成 `hellohow`（实测）。
- 写入模式：CJK 保留全角；Latin 映射 `，→, `、`、→, `、`。→. `、`？→? `、`！→! `，并 Trim 行尾空格。
- 段尾的句末标点按真实句界处理（模型语义判断），MUST NOT 仅按「下一段间隙小」丢弃；否则跨段合并后会丢句号。
- 模型路径 MUST 由 `MainViewModel.SyncPunctuationModel()` 自动解析：取 `ModelCatalog` 中 `Kind == Punctuation` 且 `IModelInstaller.IsInstalled` 的模型目录，结果写入 `PunctuationOptions.ModelPath`，为空即禁用。MUST NOT 保留任何人工路径配置项或历史临时路径回退（`AppSettings` 中无 `PunctuationModelPath`）。调用时机：构造末尾、离开模型管理页、模型存储目录变更、`RunAsrAsync` 前。
- 写入开关 MUST 位于「转写」参数节：`ParamSchema.PunctuationFields` 提供 `punctRestore`（`ParamFieldKind.Note`，只读标注「已启用标点恢复」）与 `punctWrite`（`ParamFieldKind.Toggle`）；仅当 `MainViewModel.IsPunctuationAvailable` 为真时由 `BuildInspector()` 追加到 `asr` 节，MUST NOT 常驻显示。
- 传递链路：`punctWrite` → `MediaParameterResolver.ResolveAsr` → `AsrSettings.PunctuationWriteToText` → `TranscriptionRequest.PunctuationWriteToText` → `PunctuationRestorer.Restore(..., writeToText)`（逐任务生效，不改全局配置）。
- 首选项 MUST NOT 再出现标点模型路径、浏览按钮、写入开关或标点状态框；模型**已进入** `ModelCatalog` 下载清单（`kind: punctuation`）。
- 验证用 `.tmp/PunctFlow`（真实模型跑「仅断句 / 写入」两种模式）与 `.tmp/OfflinePunctProbe`（仅原生调用）；模型缺失时 SmokeTest 走 SKIP 分支，不得因此判失败。

### 11.13 远程模型与密钥（Subline 项目约定）

- 远程模型只支持 **OpenAI Chat Completions 兼容协议**：`POST {endpoint}/chat/completions` + `Authorization: Bearer <key>`；endpoint 应为不带该后缀的绝对 http(s) 基地址（已带后缀则原样使用）。不实现 provider 私有协议。
- provider 列表的唯一真源是 `AppSettings.ApiProviders`（`LlmProviderProfile`：`Id` / `Name` / `Endpoint` / `Model`）+ `ActiveApiProviderId`；为空时 `SettingsLlmProfileStore` 返回内置种子（DeepSeek / OpenAI / 阿里云百炼），MUST NOT 在 XAML 或 ViewModel 里硬编码平台清单。
- `ILlmProfileStore` 是读取入口（`Profiles` / `Active` / `Find` / `Reload` / `Save`）；`SettingsLlmProfileStore` 放 App/Services，`AddSublineAi` 注册 `SingleProfileStore` 作为 CLI 默认。App MUST 在 `AddSublineAi` **之后**再注册自定义实现（DI 取最后一次注册），否则被覆盖。
- 密钥 MUST NOT 进 `settings.json` / `LlmOptions` / `AppSettings`：`DpapiSecretStore` 写入 `%AppData%/Subline/secrets.json`，条目为 `BASE64(DPAPI 密文)`，`DataProtectionScope.CurrentUser` + 固定 entropy `Subline.Secrets.v1`；DPAPI 走 `crypt32.dll` 的 `CryptProtectData` / `CryptUnprotectData` P/Invoke（不引入 `System.Security.Cryptography.ProtectedData` 包），写盘先写 `.tmp` 再 `File.Move(overwrite: true)`。
- `ISecretStore` 含 `Get/Has/Set/Delete`；`EnvironmentSecretStore` 只读（`SUBLINE_LLM_API_KEY` 作为 CI/高阶覆盖），`DpapiSecretStore` 写入失败 MUST 提示用户且不得回退明文；非 Windows 平台 `SetSecret` 抛 `PlatformNotSupportedException`（Keychain 未接入）。
- 密钥条目名固定为 `llm.provider.{providerId}`（`LlmSecrets.For`）；`HttpLlmClient` 先取条目，缺失时回退 `LlmOptions.ApiKeyEnvironmentVariable`。
- `HttpLlmClient` MUST 每次请求从 `ILlmProfileStore` 解析 Active 或指定 id 的 profile（`CompleteAsync(request, profileId)`），MUST NOT 把 endpoint / model 固定进 `HttpClient.BaseAddress`；错误信息与日志 MUST NOT 包含密钥。
- UI：模型管理页「远程 API」标签页支持新增 / 编辑 / 删除 / 设为默认 / 测试连接；Key 输入框只写不读（保存后清空草稿），状态只显示「密钥已保存 / 未保存」，MUST NOT 回显明文；至少保留一个 provider。
- 测试连接 MUST 走真实 `ILlmClient.CompleteAsync(new LlmRequest("ping", ...), providerId)`，MUST NOT 只校验 URI 就标记为已连接。
- 验证：SmokeTest 覆盖默认种子、新增/保存/删除、密钥写入 `InMemorySecretStore`、`DpapiSecretStore` 往返与「文件不含明文」；`dotnet build` 0 警告 0 错误。

### 11.14 语音增强（Subline 项目约定）

- 语音增强使用 sherpa-onnx **GTCRN**，和其它模型一样走模型清单：条目 `gtcrn-simple`（`kind=enhance`、`archive=file`）下载到 `models/enhance/gtcrn-simple/gtcrn_simple.onnx`；`SpeechEnhancer` MUST 通过 `IModelInstaller` + `ModelCatalog` 解析安装目录，MUST NOT 再从 `res/`、`.res/` 或写死路径加载，也 MUST NOT 在 csproj 里单独复制该文件。
- 模型文件 MUST 带 `model_type=gtcrn` 及 `sample_rate` / cache shape / STFT 等元数据；从上游原始导出直接拿到的无元数据文件无法被 sherpa 1.13.8 加载。清单里的下载源是官方 `speech-enhancement-models` release，已验证可直接加载。
- 转写参数节提供 `asrEnhance`（`ParamFieldKind.Toggle`，默认关闭），传递链路为 `ParamSchema` → `MediaParameterResolver.ResolveAsr` → `AsrSettings.EnhanceSpeech` → `TranscriptionRequest.EnhanceSpeech`。
- 增强 MUST 在 ffmpeg 解码后、VAD 分段前对整段 16 kHz 音频执行；识别与字幕时间轴仍使用增强后的采样率与时长。`SpeechEnhancer` 懒加载 `OfflineSpeechDenoiser` 并复用，固定 CPU provider，MUST NOT 在 UI 线程同步执行。
- 增强模型只建议用于嘈杂音频；干净音频上可能轻微改变识别结果，默认 MUST 保持关闭。

---

## 12. 自定义控件

> 需要可换肤、可模板化的控件时，MUST 继承 `Control`（而非 `UserControl`），并配套 `ControlTheme`。

### 12.1 属性定义

```csharp
public class RatingControl : Control
{
    public static readonly StyledProperty<int> ValueProperty =
        AvaloniaProperty.Register<RatingControl, int>(
            nameof(Value), defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<int> MaximumProperty =
        AvaloniaProperty.Register<RatingControl, int>(nameof(Maximum), 5);

    public int Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public int Maximum
    {
        get => GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    static RatingControl()
    {
        AffectsRender<RatingControl>(ValueProperty, MaximumProperty);
    }
}
```

- 面向外部的状态 MUST 用 `StyledProperty`；仅用于内部/派生的状态 SHOULD 用 `DirectProperty`。
- 属性变更 MUST 通过 `AffectsRender` / `AffectsMeasure` / `AffectsArrange` 触发更新，禁止手动调用 `InvalidateVisual` 散落各处。
- 绘制型控件 MUST 重写 `Render(DrawingContext)`；组合型控件 SHOULD 用 `Template`。

### 12.2 ControlTheme

- 自定义控件 MUST 在 `Styles/` 下提供 `ControlTheme`，供应用统一换肤：

```xml
<ControlTheme x:Key="{x:Type local:RatingControl}" TargetType="local:RatingControl">
    <Setter Property="Template">
        <ControlTemplate>
            <StackPanel Orientation="Horizontal">
                <TextBlock Text="{TemplateBinding Value}" />
            </StackPanel>
        </ControlTemplate>
    </Setter>
</ControlTheme>
```

- `ControlTheme` 内的交互样式 MUST 使用 `^` 前缀选择器（`Selector="^:pointerover"`），保证只匹配自身。
- 自定义控件 MUST NOT 从控件内部访问 ViewModel 业务逻辑；交互只能通过属性/命令/绑定。
- 优先用 `StreamGeometry` 静态资源化图形，避免在 `Render` 中每次新建几何对象。

---

## 13. 平台相关代码

- 平台差异 MUST 通过接口 + 平台实现封装，禁止在 ViewModel 中 `if (OperatingSystem.IsWindows())` 散落判断。
- 涉及窗口句柄、托盘、文件选择器等平台能力 MUST 放在 `Services` 层，通过接口注入。
- 使用 Avalonia 内置 API（如 `StorageProvider`、`TopLevel`）优先，避免过度 P/Invoke。
- 需要 P/Invoke 时 MUST 集中在一个平台服务中，并注明最低系统版本与回退行为。

---

## 14. 错误处理与日志

- 所有异步命令、IO 操作 MUST 包裹 try/catch，并在 ViewModel 层将异常转换为用户可读的状态提示（如 `ErrorMessage` 属性）。
- 禁止吞异常（空 `catch`）；必须记录日志或向用户提示。
- `OperationCanceledException` 作为正常取消流程，SHOULD 静默处理，不展示错误。
- 日志 SHOULD 使用 `Microsoft.Extensions.Logging`，通过构造函数注入 `ILogger<T>`。
- 未处理异常 SHOULD 在 `Program.cs`/`App.axaml.cs` 注册全局处理器，记录并友好提示。
- 用户可见的错误文案 MUST 通过资源或常量提供，便于后续本地化。
- **调试/测试期日志落盘**：临时诊断日志 MUST 写入 `.tmp/logs/`（见 2.3），MUST NOT 写到应用目录、源码目录或系统临时目录；正式运行时的持久化日志 MUST 写入平台标准的应用数据目录，两者 MUST NOT 混用同一路径。

---

## 15. 性能与资源

### 15.1 绑定与渲染

- 全工程 MUST 开启编译绑定（第 7 章）。
- `DataTemplate` 内 MUST 声明 `x:DataType`，减少运行时反射。
- 优先在 ViewModel 中预处理派生数据，避免在 XAML 中使用多层 `Converter` / `MultiBinding`。

### 15.2 列表虚拟化

- `ListBox` / `ItemsControl` 默认启用虚拟化；自定义 `ItemsPanel` 时 MUST 使用 `VirtualizingStackPanel`（或 12.x 的等效虚拟化面板）。
- 虚拟化列表 MUST NOT 在外层套 `ScrollViewer`——这会关闭虚拟化并拖垮性能。
- 大列表的 `ItemTemplate` SHOULD 保持简单，复杂交互放到详情页。

### 15.3 资源与线程

- `Geometry`、`Bitmap`、`IBrush` 等资源 SHOULD 静态化/缓存复用，禁止在 `Render` 或高频回调中重复创建。
- 低优先级任务（日志、埋点、统计）SHOULD 使用 `DispatcherPriority.Background`。
- 后台线程完成工作后，MUST 通过 `Dispatcher.UIThread` 回到 UI 线程更新集合与属性。

---

## 16. 测试规范

### 16.1 分层测试

| 层 | 工具 | 重点 |
|---|---|---|
| ViewModel | xUnit + FluentAssertions（可选） | 命令执行、状态流转、校验、异步流程、异常转换 |
| Service | xUnit + mock | 依赖替换、边界、取消 |
| View | `Avalonia.Headless.XUnit` | 绑定是否生效、导航是否正确、控件状态 |
| 端到端 | `Avalonia.Headless` 或 Appium | 关键流程冒烟 |

### 16.2 基本要求

- ViewModel 与 Service MUST 可独立于 UI 测试。
- 依赖 MUST 通过构造函数注入，便于 mock。
- 测试 SHOULD 覆盖：命令执行、状态变更通知、校验逻辑、异步流程、取消。
- View 层一般不做单元测试；关键页面 SHOULD 用 Headless 测试验证绑定与导航。
- 测试产生的快照、截图、失败日志 MUST 输出到 `.tmp/`（建议 `.tmp/test-artifacts/`），MUST NOT 落进测试工程目录或解决方案根目录。

```csharp
[AvaloniaFact]
public void Clicking_load_should_fill_list()
{
    var vm = new OrderListViewModel(
        new FakeOrderService(),
        new FakeNavigationService(),
        NullLogger<OrderListViewModel>.Instance);

    var view = new OrderListView { DataContext = vm };
    var window = new Window { Content = view };
    window.Show();

    view.FindControl<Button>("LoadButton")!.Command!.Execute(null);

    Assert.Single(vm.Orders);
}
```

> 注：`Avalonia.Headless.XUnit` 的 `[AvaloniaFact]`、`AvaloniaTestApplication` 等辅助 API 在 11.x 与 12.x 间可能有调整，AI 生成测试代码时 MUST 以实际编译结果为准，不得编造属性/方法。

---

## 17. AI 行为准则（生成代码的硬性规则）

AI 在生成或修改代码时 MUST 遵守：

1. **先看后写**：MUST 先阅读现有 `ViewModels/`、`Views/`、`App.axaml`、`ViewLocator.cs`，保持命名与风格一致。
2. **不引入多余框架**：MUST NOT 擅自引入 ReactiveUI、Prism、MvvmLight 等；统一 CommunityToolkit.Mvvm。
3. **不破坏绑定**：修改 ViewModel 成员后 MUST 同步检查所有 XAML 绑定与 `x:DataType`。
4. **命名对齐**：新增 View/ViewModel MUST 符合 `XxxView` / `XxxViewModel` 约定，否则 MUST 同时更新 `ViewLocator`。
5. **异步优先**：任何 IO MUST 异步，并支持取消；禁止 `.Result`/`.Wait()`/`async void`（事件处理器除外）。
6. **不写业务到 code-behind**：业务逻辑、状态管理 MUST 在 ViewModel。
7. **绑定用编译绑定**：MUST 保证 `x:DataType` 存在，不关闭编译绑定。
8. **不硬编码**：颜色、尺寸、字符串提示 SHOULD 使用资源或常量；用户可见文本 SHOULD 支持本地化预留。
9. **DI 一致**：新增 ViewModel/Service MUST 在 `App.axaml.cs` 注册，并保持生命周期合理。
10. **交互通过服务**：窗口、对话框、文件选择器 MUST 通过 `INavigationService` / `IDialogService` 调用，MUST NOT 在 ViewModel 中直接 `new Window()`。
11. **线程安全**：修改 `ObservableCollection` MUST 在 UI 线程；后台任务完成后的 UI 更新 MUST 经 `Dispatcher.UIThread`（或 `IUiDispatcher` 抽象）。
12. **最小改动**：修改 SHOULD 局限在目标文件与必要关联处，禁止无关重构。
13. **给出可运行代码**：生成代码 MUST 可编译；如依赖 NuGet 包，MUST 在 `csproj` 中声明并说明。
14. **不自造 API**：不确定的 Avalonia API MUST 查证对应版本文档，禁止编造控件/属性/方法；Avalonia 12 引入的新 API 若无把握，SHOULD 使用 11.x 稳定 API 并在注释中说明。
15. **注释克制**：仅对非显然逻辑加注释；禁止逐行注释。
16. **危险操作需确认**：删除文件、重命名公共成员、修改 `App.axaml` 全局资源前，AI SHOULD 先说明影响。
17. **临时产物集中存放**：调试/测试产生的日志、脚本、临时文件 MUST 写入项目根目录 `.tmp/` 下，MUST NOT 在源码目录、`bin/`、`obj/`、用户主目录或系统临时目录生成；`.tmp/` MUST 存在于 `.gitignore` 中，生成脚本 MUST 自建所需子目录（如 `.tmp/logs/`、`.tmp/scripts/`）而非假定其存在。

---

## 18. 常见陷阱与自检清单

### 18.1 常见陷阱

| 反模式 | 正确做法 |
|---|---|
| ViewModel 直接 `new Window().Show()` | 通过 `INavigationService` / `IDialogService` |
| ViewModel 引用 `Dispatcher` / `Control` | 通过 `IUiDispatcher` / `IDialogService` 抽象 |
| `{Binding}` 无 `x:DataType` | 编译绑定 + 声明数据类型 |
| 后台线程修改 `ObservableCollection` | `Dispatcher.UIThread.InvokeAsync` 或 `IUiDispatcher` |
| `async void` | `[RelayCommand]` + 返回 `Task` |
| `ViewLocator` 用 `Activator.CreateInstance` 且 View 有依赖注入 | 通过 `App.Services.GetService(type)` |
| `ItemsControl` 外包 `ScrollViewer` | 内置滚动 + 虚拟化面板 |
| 视图里写颜色/尺寸魔法值 | `DynamicResource` + 主题字典 |
| 所有服务都 `Singleton` | 按状态/资源需要选择 `Singleton`/`Scoped`/`Transient` |
| 无状态地反复 `new OrderListViewModel()` 后仍被订阅持有 | 页面离开时取消 `CancellationTokenSource`，订阅用 `IDisposable` 管理 |
| `Control` 内直接取 ViewModel 业务逻辑 | 通过属性/命令/绑定交互 |
| `Render` 里新建 `Geometry`/`Brush` | 缓存为静态字段或资源 |
| 用 `✕`/`↑`/`▣` 等 Unicode 符号或字体图标充当图标 | 使用 `Styles/Icons.axaml` 的 `Icon.*` 资源 + `PathIcon`（见 11.1） |
| 调试日志、临时脚本、导出文件散落在源码目录或系统临时目录 | 统一写入项目根 `.tmp/`，`.gitignore` 忽略 |
| hover 时闪出一层亮灰（取色约 `#414245`）| `Transparent` 实为 `#00FFFFFF`（白色透明），`BrushTransition` 逐通道插值会经过「半透明白」，叠在 `#0B0D11` 上混合成亮灰 | 静止态透明背景 MUST 用 `ClearBrush`（`#00000000`），MUST NOT 用 `Transparent` 参与背景过渡 |
| 把 `.tmp/` 当运行时数据目录 | 运行时数据走平台应用数据目录，`.tmp/` 只放调试/测试产物 |
| 用 11.x 的 `e.Data` / `DataFormats.Files` 取拖放文件 | Avalonia 12 改用 `e.DataTransfer` + `DataFormat.File` + `TryGetFiles()` |
| 用指针坐标判断「是否离开窗口」来隐藏拖拽遮罩 | 拖拽被取消时指针仍在窗口内，遮罩会残留；用延迟隐藏定时器 + `Drop`/`Deactivated` 兜底 |
| 增删文件或切换筛选后只重算列表，不刷新「已选 N 项」 | 集合与筛选变更后 MUST 调用统一的 `RefreshSelectionCounts()`（重算计数 + 通知 `IsAllChecked`） |
| 先 `RebuildGroups()` 再改 `Filter` | 分组会用旧筛选构建；MUST 先确定筛选再重建，且只重建一次 |
| `ComboBox` 下拉显示 `Subline.ViewModels.ParamOptionViewModel` | 直接绑定对象集合却未声明显示模板 | `ComboBox` MUST 配 `<ComboBox.ItemTemplate>` + `x:DataType`，绑定 `Display` |
| 文件行「N 项覆盖」徽标压住右侧操作标签 | 名称放在横向 `StackPanel` 中（子元素按无限宽度测量，徽标溢出单元格） | 名称与徽标 MUST 放进 `Grid ColumnDefinitions="*,Auto"`，让名称在单元格内省略号截断 |
| 英文/日文把列表行 chip（`Transcribe`/`音声認識`）截成半个词 | chip 列宽写死 196，无法适配更长的译法 | 操作 chip 列 MUST 用 `Auto`，名称列保留 `*` |
| 启动后语言不生效，`settings.json` 明明写着 `en` | `System.Text.Json` 默认区分大小写，`language` 与 `Language` 不匹配 | 设置文件读写 MUST 使用 `new JsonSerializerOptions(JsonSerializerDefaults.Web)`（camelCase + 忽略大小写），并去掉 BOM |
| PowerShell 写 `settings.json` 后应用读不到 | `Set-Content -Encoding UTF8` 在 PowerShell 5 会写入 BOM | 脚本改用 `[System.IO.File]::WriteAllText(..., new UTF8Encoding($false))` |
| 日文侧边栏「すべてのファイル」被截断 | 侧栏固定 178，日文比中文长 | 译法 SHOULD 优先保证长度 ≤ 中文；必要时用「すべて」等短词 |
| 脚本里 `mouse_event` 点击 UI 无反应（连侧栏按钮都点不动） | 合成鼠标事件在此环境不可靠，且 Avalonia 未暴露按钮 `Name` | 走 UIA `InvokePattern`：XAML 加 `AutomationProperties.Name`，脚本 `AutomationElement.FromHandle(hwnd)` → `ControlType.Button` → 匹配 `Name` → `Invoke()` |
| `powershell -File xxx.ps1` 从 bash 调用后无任何输出、也无副作用 | 该 shell 对「脚本内 `Start-Process` 启动 GUI 进程」与部分多行/heredoc 命令会整条丢弃（间歇性） | 应用进程用 `explorer.exe "<exe>"` 分离启动；截图拆成独立 `cap-attach.ps1`（只附加已有窗口，不 spawn）；再把 `& script.ps1` 包一层 `run-*.ps1` 并用 `*>&1 \\| Out-File` 落日志后读文件 |
| 想同时设置语言和停留 tab 后截图 | 旧的截图脚本只写 `language`，会把 `preferencesTab` 抹掉 | 截图脚本 MUST 支持 `-PreferencesTab`（或直接 `printf` 写完整 `settings.json`），否则重启后 tab 回落到 general |
| 命令"没报错也没结果"，反复重试偶发成功 | 判断方式错误：靠 stdout 判断成败，而该层对 spawn GUI 的脚本会整条丢弃 | 判据是**副作用**：目标文件是否生成。无 stdout 且无文件 = 命令没执行，改用 `explorer.exe` 启动 + 独立 attach 脚本 |
| `-encoders` 列出了 `h264_nvenc`，实际编码报 `Terminating thread with return code -22` | 无 NVIDIA 驱动/显卡时 ffmpeg 仍会列出硬件编码器 | 硬件编码失败必须回退软件编码器重试（见 11.5），不可只依赖编码器列表判断可用性 |
| 截取片段用 `-c copy`，目标 1.5s 实际输出 2.5s，或报 `Invalid audio stream` | `-c copy` 从最近关键帧起切，且不校验目标容器音频兼容性 | 片段截取 MUST 按目标设置重新编码，`-ss` 放在 `-i` 之前并配 `-t` |
| 原视频 1920×1080，片段却被转成 1280×720 | 片段步骤直接复用了转码节的 `VideoTranscodeSettings`，`scale`/`crop`/`-r` 一并生效 | 片段复制设置时清空 `TargetWidth`/`TargetHeight`/`ScaleFilter`/`CropFilter`/`FrameRate`（`MediaJobPlanner.ForSegment`，见 11.5） |
| 片段输入 `90` 变成 `2160:00:00` | `TimeSpan.TryParse("90")` 把纯数字当「90 天」，且 `1:30` 被当成 1 小时 30 分 | 时间码解析先走冒号分段与纯数字秒，`TimeSpan.TryParse` 只作最后兜底（见 11.7） |
| 最小化/恢复时只有内容在缩放，带背景的外框不动 | 动画加在内层 `Grid` 上，而背景画在根 `Border` 上 | 动画 MUST 加在 `Window.Content` 根 `Border.root-content` 上（见 11.9） |
| 缩放动画从左上角开始抖动，而不是中心缩放 | `RenderTransformOrigin="0.5,0.5"` 被解析成**绝对像素** (0.5,0.5) | 相对原点 MUST 写百分比：`RenderTransformOrigin="50%,50%"` |
| 最大化 / 最小化恢复 / 从最大化恢复时文件列表闪烁 | `WindowState` 变化时把根 `Border.root-content` 的 `Opacity` 设为 0.55 / 0，配合 `DoubleTransition` 会让整棵树创建离屏 alpha 图层，在尺寸跳变帧重建图层，列表面积最大所以最明显 | 状态切换动效只做 `RenderTransform` 的 `scale(0.985)→scale(1)` 回弹，根 Border 的 `Opacity` MUST 恒为 1；最小化不得设 `Opacity=0`（见 11.9） |
| 弹窗设 `Height="720"` 但实际仍是 620 高，内容被底部裁掉 | 全局 `Border.modal` 样式含 `MaxHeight="620"`，实例只改 `Height` 会被静默钳制 | 更高弹窗 MUST 在实例上同时覆盖 `Height` 与 `MaxHeight`（见 11.9） |
| `Border.model-card` 样式重复定义，前者被后者覆盖 | 新增样式时未检查同名选择器 | 新增/修改样式前 MUST grep 选择器，同名只保留一处 |
| 参数面板文件名过长时不省略、溢出压到右侧按钮 | 横向 `StackPanel` 按无限宽测量子元素，`TextTrimming` 永远不触发 | 需要省略号的「图标 + 文本」行 MUST 用 `Grid ColumnDefinitions="Auto,*"`，文本放 `*` 列并设 `TextTrimming="CharacterEllipsis"` |
| 侧栏折叠用 `IsVisible` 切换后宽度过渡不播放、内容瞬间消失 | `IsVisible=False` 会把元素移出可视树，过渡没有机会执行 | 侧栏 MUST 用展开/收起两套形态 + `Opacity`/`IsHitTestVisible` 双向绑定，外层 `Border.sidebar` 只做 `Width` 过渡（见 11.9） |
| 下载完成后 `File.Move` 报「文件正被另一进程使用」 | 声明式 `await using var` 的释放发生在整个语句块结束之后，Move 时 FileStream 仍持有句柄 | 写盘 MUST 用显式 `await using (...) { ... }` 块，块外再 Move（见 11.10） |
| 装库时 `dotnet add package` 报 `Access to the path .../.nuget/packages/... is denied` | 该环境 NuGet 全局包目录不允许新建目录 | 不引入新压缩库：tar.bz2 用系统 bsdtar、zip 用 `ZipFile`；也不得退回到会触发 NU1902 的旧版本（见 11.10） |
| 模型包解压出多余子目录，或条目写出目标目录 | 压缩包内可能带顶层目录，条目名可能是 `../` | 解压到专属 staging，逐条目做包含性校验，再上提单根目录后整体 Move（见 11.10） |
| 模型下载进度条长期停在 0%，字节数不动 | `Downloader` 的 `e.ProgressPercentage` 在下载早期恒为 0，用它反推已下载字节只会得到 0 | 进度 MUST 用 `e.ReceivedBytesSize` / `e.TotalBytesToReceive`，百分比仅作兜底（见 11.10） |
| 用户点取消，UI 弹出「下载失败」而非「已取消」 | `DownloadFileTaskAsync` 失败/取消都不抛异常，取消以 `e.Error = OperationCanceledException` 回调 | 先 `ThrowIfCancellationRequested()`，再把 `e.Error is OperationCanceledException` 转成 `OperationCanceledException`（见 11.10） |
| 测试工程运行时报 `目录名称无效`，路径里多出 `-m:1` | `dotnet run --project X -- -m:1 参数` 会把 `-m:1` 之后的内容当作应用参数 | 应用参数只能放在 `--` 之后，构建参数不得与 `--` 混用（见 11.10） |
| 修改内嵌 `models.json` 后模型列表没变化 | `ModelCatalog.All` 是 `Lazy` 静态缓存，且 `%AppData%/Subline/models.json` 优先级更高 | 改内嵌清单需重新构建；排查时先确认用户目录下没有同名覆盖文件（见 11.10） |
| 切换模型存储目录后列表仍显示旧路径，或下载仍落到旧目录 | `ModelsRoot` 在构造时固化为字段；`ModelsViewModel.Reload()` 只刷安装状态未通知 `LocalHint` / `ModelsRoot` | `ModelsRoot` MUST 为计算属性并在 `Reload()` 中同时 `OnPropertyChanged(nameof(ModelsRoot))` 与 `LocalHint`（见 11.10） |
| 标点模型显示为「已安装」但转写时加载失败 | 只校验了目录内存在 `*.onnx`，`tokens.json` 缺失也算安装成功 | 清单 MUST 声明 `requiredFiles`，`IsInstalled` 逐项校验（见 11.10） |
| 卡片语言位置显示 `Lang.xx` 原文 | 三语词典缺少对应 `Lang.*` 键，`Localizer` 回落为键名 | 新增语言代码必须同时补齐三份词典（见 11.10） |
| `new SileroVad.Vad()` 抛「native ONNX Runtime 是 1.28.2 但托管是 1.30.0」 | SileroVad 2.1.0 依赖 `Microsoft.ML.OnnxRuntime.Managed` 1.30.0，而 sherpa-onnx 运行时自带原生 1.28.2，二者必须同版本 | 历史记录：本地 sherpa 引擎与 `SpeechSegmenterFactory` 已随「识别模型全部走 crispasr」删除，SileroVad 依赖也已移除；识别分段改由 crispasr 自带 VAD 完成（见 11.11） |
| 编译报 `OfflineSenseVoiceModelConfig` 无 `Tokens` / `OfflineRecognizer` 无 `DecodeStream` / `result.Lang` 不存在 | sherpa-onnx C# 绑定用公共**字段**，且 `tokens.txt` 走 `OfflineModelConfig.Tokens` | 历史记录：`SenseVoiceEngine` / `TransducerEngine` 已删除；现在只剩 `SpeechEnhancer`（GTCRN）与 `PunctuationRestorer` 直接用 sherpa-onnx 绑定（见 11.11） |
| 只开了「语音转写」的任务进度条空转、输出无字幕 | `RunTaskAsync` 原逻辑在 plan 为 null 时直接落到 `RunSimulatedAsync` | 判据改为「plan 为 null 且 asr 为 null」才模拟（见 11.11） |
| 参数节折叠后仍留一大片空白 / 收起动画不播放 | 字段区只用 `Opacity` 隐藏，元素仍参与布局 | 折叠 MUST 用 `IsVisible="{Binding IsExpanded}"` 直接移出可视树（见 11.8） |
| 折叠摘要显示 `Faster-Whisper large-v3`，实际跑的是 SenseVoice | `BatchData.CreateGroupParams` 只给音频组设了 `asrModel` 等键，视频组缺键 → UI 回落到 Schema 首项，`ResolveAsr` 回落引擎默认目录 | 每个类型组的共享默认值 MUST 在 `BatchData` 显式补齐（见 11.8 / 11.11） |
| 「配音」勾选后任务直接成功、没有音频输出 | TTS 引擎尚未接入，`tts` 不在 `MediaStepKind` 中 | 检测到 tts 启用只提示 `Toast.TtsNotAvailable`，不得模拟成功（见 11.11） |
| 字幕出现「…附近新开了一家」+「咖啡馆」这种碎尾条 | 无标点模型下按 `maxChars` 硬切成「前满后短」，尾条只有 2–3 字 | 整句 ≤ `maxChars × 1.2` 时保持单条；无标点可断时按 `ceil(len/2)` 均分（见 11.11） |
| 打开 VAD 后一句仍被拆成多条字幕 | VAD 每 320ms 静音就切段，未做句子级归并；SenseVoice int8 不输出标点，文本层无从断句 | 分段层 `SentenceAlignedSegmenter` 合并 ≤0.6s 停顿，文本层 `MergeToSentences` 按 0.8s 停顿归并（见 11.11） |
| 英文字幕大量以 `TO`/`THE`/`A`/`AND` 结尾 | 按字符数硬切，不识别词边界与「虚词绑定后文」 | 英文走 `LatinLineBreaker` 词级 DP：行尾命中 `WeakEndings ∪ Connectors`（含缩写、`going`、`there`）重罚；行首只硬禁冠词/限定词，连词起行合法（见 11.11） |
| 为了躲开 `AND`/`SO` 起行，反而把上一行逼成 `…AND`/`…TO` 结尾 | 把连词也放进 `BadLeadings` 重罚，两个约束互相打架 | 行首允许连词、行尾禁止悬空：`BadLeadings` 只收冠词与限定词，介词用轻罚（见 11.11） |
| 英文出现「AND WE'RE GOING TO」这类 18–24 字符碎片行 | 相邻行尾部过短，未做均分；或 `SubtitleWriter` 按 VAD 子段分组时把短组留在首/尾 | Latin 分支 `LatinGrouper` 的 `GroupCost` 对 < `maxChars × 0.6` 加碎片罚，词级 DP 用 `LineCost` 统一约束行长（见 11.11） |
| 用真实的密集口语 srt 做英文断行回归，指标忽好忽坏 | 该 `.srt` 已被本工具输出覆盖（时间轴按字数均分、行宽已达 `1.2×` 上限），形成环状对比 | 回归 MUST 先用 `--asr` 从音频重新生成 `segments-en.json` 真实分段，再跑 `BuildCues`（见 11.11） |
| 中文断句不再落在 VAD 停顿处，改在句子中间 | 把 Latin 的短组合并 / 词级 DP 逻辑套用到 CJK，把子段边界抹平 | `LatinGrouper` 与 `LatinLineBreaker` MUST 只在 Latin 模式生效，CJK 始终尊重子段时间边界（见 11.11） |
| 列表行挂着「抽音」「转码」等芯片，但对应参数节并未启用 | `RefreshChips` 未过滤 `isOn`，`OpChipViewModel` 仍带 `IsOn` 绑定 | 芯片只从已启用节生成，默认态列表行不显示任何功能芯片（见 11.8） |
| 侧栏切换按钮想「骑在边框上」，写 `Margin="0,36,-13,0"` 却仍整个贴在侧栏内侧 | `Grid` 的 `Auto` 列按子元素期望尺寸测量，负 `Margin` 不会让元素真正溢出到相邻列 | 浮动跨边界元素 MUST 用 `RenderTransform="translateX(13px)"`（或 `Canvas` 定位）+ `Panel.ZIndex`，不要依赖负 `Margin`（见 11.9） |
| 启动即闪退，stderr 为 `System.FormatException: Invalid value 13 for TranslateX` | `TransformOperations` 的 `translateX`/`translateY` 必须带单位，裸数字在运行期解析失败（编译期不报错） | 一律写 `translateX(13px)` / `translateY(10px)` |
| 给 `Button` 设 `BoxShadow` 编译报 `AVLN2000: Unable to resolve ... BoxShadow` | `BoxShadow` 是 `Border`/`Panel` 的属性，`Button` 没有 | 需要阴影时外套一层 `Border`，或改用 `BorderBrush` + 背景色区分层次 |
| 扫描 `sherpa-onnx-c-api.dll` 只查 `SherpaOnnx*` 前缀，误判「离线标点没有推理入口」 | 推理函数名是 `SherpaOfflinePunctuationAddPunct`，**没有 `Onnx`**；创建/销毁才带 `SherpaOnnx` | 扫描导出表时同时匹配 `Sherpa`，或用 PE 导出表解析（`.tmp/scripts/pe-exports.py`）（见 11.12） |
| 标点恢复「仅断句」后英文字幕出现 `hellohow are you` | 直接删除全角标点，`hello，how` 之间没有空格 | 剥离标点时 Latin 模式用空格替换并压缩连续空格（见 11.12） |
| 标点模型给英文输出 `，。？`，写入字幕后中英混排 | 模型 `punctuations` 只有中文标点 | 写入模式按语言映射：CJK 保留全角，Latin 映射半角并补空格（见 11.12） |
| 从首选项删掉标点路径后转写不再恢复标点 | 路径来源被一并删除，`PunctuationOptions.ModelPath` 永远为空 | 路径 MUST 由 `MainViewModel.SyncPunctuationModel()` 从已安装模型自动解析，不得保留人工路径回退（见 11.12） |
| 标点模型未安装却仍在转写参数区显示写入开关 | `BuildInspector` 无条件追加 `ParamSchema.PunctuationFields` | 仅当 `IsPunctuationAvailable` 为真时追加；Toggle/Note 字段必须在 `switch` 与 `Window.DataTemplates` 中同时注册（见 11.12） |
| `settings.json` 或日志里出现 API Key 明文 | 把密钥塞进 `AppSettings` / `LlmOptions`，或把输入框内容直接写日志 | 密钥只走 `ISecretStore`（`DpapiSecretStore` 加密落盘），`settings.json` 只存 provider 的非敏感字段（见 11.13） |
| 自定义平台保存后在重启后消失，或「当前使用」总是第一个 | App 在 `AddSublineAi` 之前注册 `SettingsLlmProfileStore`，被后注册的 `SingleProfileStore` 覆盖 | App 侧 `ISecretStore` / `ILlmProfileStore` 注册 MUST 放在 `AddSublineAi` 之后（DI 取最后一次注册）（见 11.13） |
| 给一个已填 `/chat/completions` 的 endpoint 又拼一次后缀，请求 404 | URL 拼接未判断既有后缀 | `HttpLlmClient.BuildUri` 先 `TrimEnd('/')`，已以 `/chat/completions` 结尾则原样使用（见 11.13） |


> 拖放与遮罩生命周期的详细复现记录见 `.ai/troubleshooting/avalonia-drag-drop-overlay.md`。
> Windows 截图验收链路的完整根因分层与可复用脚本见 `.ai/troubleshooting/windows-ui-screenshot-pipeline.md`。
> 窗口状态与弹窗动效的实现与验证过程见 `.ai/troubleshooting/avalonia-window-transitions.md`。

### 18.2 提交前自检清单

- [ ] 新文件位于正确目录，命名符合 `XxxView` / `XxxViewModel`
- [ ] ViewModel 继承 `ViewModelBase`，使用 `[ObservableProperty]` / `[RelayCommand]`
- [ ] View 设置了 `x:DataType`，绑定成员存在且拼写正确
- [ ] `DataTemplate` 内也声明了 `x:DataType`
- [ ] 异步命令返回 `Task`，支持 `CancellationToken`，无 `async void` / `.Result` / `.Wait()`
- [ ] 新增 Service/ViewModel 已在 DI 中注册，生命周期合理
- [ ] 窗口/对话框/文件选择器通过 `INavigationService` / `IDialogService` 调用
- [ ] `ObservableCollection` 的修改在 UI 线程
- [ ] 无业务逻辑写入 code-behind
- [ ] 无硬编码颜色/尺寸（或已提取资源/主题变量）
- [ ] 异常已捕获并记录日志/提示用户，`OperationCanceledException` 被正确静默
- [ ] 自定义控件使用 `StyledProperty` + `ControlTheme`，属性变更走 `Affects*`
- [ ] 图标全部来自 `Styles/Icons.axaml` 的 `Icon.*` 资源并用 `PathIcon` 渲染，无 Unicode 符号/字体图标/内联路径
- [ ] 列表虚拟化未被外层 `ScrollViewer` 破坏
- [ ] 调试/测试日志、脚本、临时文件均写入根目录 `.tmp/`（含 `.tmp/logs/`、`.tmp/scripts/` 等），未污染源码目录、`bin/`、`obj/`、用户目录或系统临时目录
- [ ] `.tmp/` 已在 `.gitignore` 中，`git status` 无 `.tmp/` 下的文件
- [ ] 代码可编译，依赖包已在 `csproj` 声明
- [ ] 未引入模板外的 MVVM 框架
- [ ] Avalonia 12 中如有不确定的 API 已核对官方文档，无编造

---

## 19. TTS 配音（crispasr）

### 19.1 依赖与模型

- TTS MUST 通过外部可执行文件 `crispasr` 调用，MUST NOT 在进程内链接 TTS 推理库。
- 可执行文件 MUST 只解析 `AppContext.BaseDirectory/tools/crispasr/<rid>/<variant>/`；MUST NOT 支持自定义路径或 `PATH` 查找。同一 RID 下的多个构建按用户手动选择的 CPU / GPU 设备挑选（CPU → `cpu` 构建并加 `--no-gpu`；GPU → `cuda`/`rocm`/`vulkan`/`metal` 构建，设备交给引擎自选）。
- 模型 MUST 从模型根目录下的子目录扫描（`models/<目录>/*.gguf`），按文件名推断后端：含 `indextts` 或存在 `*bigvgan*.gguf` → `indextts`；`voxcpm2*.gguf` → `voxcpm2-tts`。MUST NOT 把本地 gguf 模型登记成需要下载的 `models.json` 条目。

### 19.2 调用方式

- MUST 使用常驻 server 模式（`--server --host 127.0.0.1 --port <空闲端口>`），通过 `POST /v1/audio/speech` 逐条合成；MUST NOT 为每条字幕启动一次进程（模型加载成本过高）。
- 参考音色 MUST 通过启动参数 `--voice <参考音频>` 指定，请求体 MUST NOT 携带 `voice` 字段——实测 voice profile 模式会生成异常长音频（17 字 → 18 s），导致时间轴完全失真。
- 切换模型、参考音色或推理设备 MUST 重启 server（会话 key = 可执行文件 + 模型 + 音色 + 设备）；启动超时或进程退出 MUST 释放子进程。
- 合成请求 MUST 携带 `consent_attestation`，启动参数 MUST 包含 `--i-have-rights`。
- 默认去掉可听声明前缀：MUST 追加 `--no-spoken-disclaimer --accept-marking-responsibility`；MUST NOT 追加 `--no-watermark`（保留水印与 C2PA 溯源）。
- 进度 MUST 按已合成条数上报；取消 MUST 通过 `CancellationToken` 中断请求，server 进程 MAY 保留以便后续任务复用。

### 19.3 时间轴与产物

- 每条字幕独立合成，MUST 裁掉首尾静音后再参与对齐。
- 对齐策略 MUST 支持三种：`Hybrid`（漂移 ≤15% 变速，超出回写）、`Subtitle`（强制变速贴合槽位）、`Audio`（自然语速并回写）。
- 变速 MUST 用 ffmpeg `atempo`（`indextts` / `voxcpm2` 不支持 `--tts-speed`）；ffmpeg 不可用时 MUST 退化为音频驱动并回写时间轴。
- 产物 MUST 为 `{stem}.dub.wav`（24 kHz mono）；时间轴被回写时 MUST 另存 `{stem}.dub.srt`；中间片段 MUST 写入输出目录 `.tts/` 并在任务结束清理。
- 配音输入 SHOULD 使用上游纠错/翻译产物，但产物目录 MUST 仍按原始任务源文件计算。
- 译文与配音串联时，执行顺序 MUST 为「纠错/翻译 → 配音」。

### 19.4 合规与提示

- UI MUST 提示参考音频要求（3–10 秒、单人、无背景音乐）；缺失音色、模型或可执行文件时 MUST 给出可读错误，MUST NOT 静默跳过步骤。
- 任务日志 MUST 记录所用模型、音色与产物路径；调试模式 MUST 把启动命令、请求文本、逐条耗时与对齐结果写入 `{stem}.debug.log`。

---

## 一句话总结

用 `avalonia.mvvm` 创建项目，统一 **CommunityToolkit.Mvvm + 编译绑定 + 构造函数注入 + 异步命令 + 导航/对话框服务抽象**，View 只做展示、ViewModel 承载状态与逻辑、Service 封装外部依赖与平台交互；AI 生成代码必须遵守 **命名、绑定、异步、DI、线程安全、临时产物归集 `.tmp/`** 六条主线，且对 Avalonia 12 的具体 API 以实际编译与官方文档为准。

---