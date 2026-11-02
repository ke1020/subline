# C# 14 AI 编码规范

> 版本:v1.0  
> 适用目标框架:.NET 10 / C# 14(`LangVersion` = `14.0`)  
> 适用对象:使用 AI 编码助手(Copilot、Cursor、Claude Code、Codex 等)生成、补全、修改 C# 代码的所有场景  
> 约束级别:**必须**(MUST)/ **应当**(SHOULD)/ **可以**(MAY)

---

## 0. 文档目的

AI 生成的代码与人类手写代码在失败模式上有显著差异:AI 倾向于**臆造 API**、**过度使用新语法**、**忽略可空性**、**批量产出无法编译或语义漂移的代码**。本规范的目标不是限制 AI 的能力,而是让 AI 产出的 C# 14 代码**可编译、可审查、可维护、与项目既有风格一致**。

规范中的每一条都可以直接转化为代码评审检查项或 AI 上下文文件(AI instructions)中的规则条目。

---

## 1. 项目基线配置

**1.1(必须)** 项目文件必须显式声明以下属性,AI 不得在未确认的情况下修改它们:

```xml
<PropertyGroup>
  <TargetFramework>net10.0</TargetFramework>
  <LangVersion>14.0</LangVersion>
  <Nullable>enable</Nullable>
  <ImplicitUsings>enable</ImplicitUsings>
  <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
  <AnalysisLevel>latest-recommended</AnalysisLevel>
  <EnforceCodeStyleInBuild>true</EnforceCodeStyleInBuild>
</PropertyGroup>
```

**1.2(必须)** 禁止 AI 通过 `#pragma warning disable`、`[SuppressMessage]` 或 `<NoWarn>` 静默压制警告。确需压制时,必须由人类确认并附上原因注释。

**1.3(必须)** AI 生成的新代码必须通过 `dotnet build` 与 `dotnet format --verify-no-changes`,不得以"逻辑正确"为由跳过编译验证。

---

## 2. AI 生成代码的通用原则

| 编号 | 原则 | 说明 |
|---|---|---|
| 2.1 | **最小改动** | 只改与任务直接相关的代码,不顺手"优化"周边文件、不重排 using、不重命名无关符号。 |
| 2.2 | **不臆造 API** | 引用的每一个类型/方法/参数名都必须能在当前解决方案、已引用的 NuGet 包或 .NET 10 BCL 中确认存在。不确定时先搜索再写。 |
| 2.3 | **复用优先** | 先搜索项目内已有的工具方法、扩展方法、`Result<T>`/`Option<T>` 等约定,禁止重复造轮子。 |
| 2.4 | **显式优于隐式** | 优先使用可读的显式写法,新语法糖只在能明显提升可读性时使用。 |
| 2.5 | **不生成占位实现** | 禁止提交 `throw new NotImplementedException()`、`// TODO: implement` 作为"完成"。 |
| 2.6 | **遵循既有风格** | 同一文件内的命名、异常处理、日志方式必须与周边代码一致,风格冲突时以文件既有风格为准。 |
| 2.7 | **可审查性** | 单次 AI 生成的变更应当能在一个 PR 内被人完整阅读(建议 ≤ 400 行有效变更)。 |

---

## 3. C# 14 语言特性使用规范

### 3.1 可空引用类型(必须)

- 所有公开 API 的引用类型参数、返回值必须显式标注可空性。
- 禁止用 `null!` 掩盖真实的空值风险;仅在构造函数/初始化器已确保赋值的字段上允许使用。
- 新增代码中 `!`(null-forgiving)的使用必须附带一行注释说明为何安全。

```csharp
// 禁止
public string GetName(User user) => user.Profile.Name;

// 必须
public string GetName(User user)
{
    ArgumentNullException.ThrowIfNull(user);
    return user.Profile?.Name ?? string.Empty;
}
```

### 3.2 `field` 关键字(应当)

C# 14 允许在属性访问器内用 `field` 直接引用编译器生成的 backing field。它适合**轻量校验/规范化**,不适合承载业务逻辑。

```csharp
// 推荐:轻量规范化
public string Name
{
    get;
    set => field = value?.Trim() ?? throw new ArgumentNullException(nameof(value));
}

// 不推荐:业务逻辑塞进访问器
public decimal Total
{
    get => field;
    set => field = value * taxRate * discount + shipping; // 应改为方法或领域对象
}
```

**约束:** 一旦属性需要惰性求值、缓存、跨字段校验或依赖注入,必须改为手写 backing field,不得继续使用 `field`。

### 3.3 扩展成员 extension blocks(可以,须克制)

C# 14 的扩展块支持扩展属性、扩展静态成员与扩展运算符。使用规则:

1. **仅用于无法修改源类型的场景**(第三方类型、BCL 类型)。
2. **扩展块必须放在 `*Extensions` 命名的静态类中**,并按接收者类型分文件。
3. **禁止用扩展属性隐藏高开销计算**(扩展属性会被误认为字段访问)。
4. **扩展静态成员不得与同名实例成员造成解析歧义**。

```csharp
public static class StringExtensions
{
    extension(string text)
    {
        public bool IsBlank => string.IsNullOrWhiteSpace(text);
        public int WordCount => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
    }
}
```

### 3.4 隐式 Span 转换(必须警惕)

C# 14 中 `T[]` → `Span<T>` / `ReadOnlySpan<T>`、`string` → `ReadOnlySpan<char>` 的转换在更多上下文(重载解析、泛型推断)中生效。这带来了两个风险:

- **重载歧义**:同时存在 `Foo(string)` 与 `Foo(ReadOnlySpan<char>)` 时,调用点行为可能变化;
- **意外捕获/装箱**:把 `Span<T>` 传给 `params object[]` 或委托会失败或产生额外分配。

**规则:**

1. 新增重载时,禁止仅以 `string` / `ReadOnlySpan<char>` 或 `T[]` / `Span<T>` 作为唯一区分。
2. AI 修改既有方法签名前,必须检查解决方案内所有调用点的解析结果是否变化。
3. 使用 `Span<T>` 的方法必须是同步的,禁止在 `async` 方法中跨 `await` 持有 `Span<T>`。

```csharp
// 禁止:仅靠 span/array 区分重载
public static void Write(byte[] data) { }
public static void Write(Span<byte> data) { }   // 调用点极易歧义

// 推荐:显式方法名区分
public static void WriteArray(byte[] data) { }
public static void WriteSpan(ReadOnlySpan<byte> data) { }
```

### 3.5 空条件赋值(应当)

```csharp
// C# 14 允许
user?.Profile = new Profile();
stats?.Counter += 1;
```

**规则:**

1. 仅用于**幂等的、丢失可接受**的赋值(如缓存、可选配置)。
2. 涉及业务状态变更时,禁止用空条件赋值静默跳过——必须显式判空并做出决策(抛异常、返回失败结果或记录日志)。
3. 禁止在同一语句中混用多个 `?.` 左值与副作用方法调用。

```csharp
// 禁止:失败被静默吞掉
order?.Status = OrderStatus.Paid;

// 必须
if (order is null)
{
    return Result.Fail("订单不存在");
}
order.Status = OrderStatus.Paid;
```

### 3.6 `nameof` 未绑定泛型(可以)

```csharp
nameof(List<>)        // "List"
nameof(Dictionary<,>) // "Dictionary"
```

仅用于日志、诊断消息、异常文本。禁止用于反射查找类型(应使用 `typeof(List<>).Name`)。

### 3.7 partial 构造函数与 partial 事件(应当)

用于**源生成器**场景(如 `[GeneratedRegex]`、社区 MVVM Toolkit、序列化器生成代码)。

- 手写业务代码中,**禁止**为了拆文件而使用 partial 构造函数;
- partial 构造函数必须且只能有一个实现体;
- partial 事件必须成对声明,且事件访问器逻辑必须可审查。

### 3.8 用户自定义复合赋值运算符(可以)

C# 14 允许单独定义 `operator +=` 而不定义 `operator +`。仅当复合运算**确有意义且与 `+` 语义不同**(如矩阵原地累加、状态机转移)时才使用,并在 XML 注释中说明与 `+` 的差异。

### 3.9 其他小特性

- **`\e` 转义符**:用于表示 ESC(U+001B),仅限终端控制字符场景,并附注释。
- **`ref struct` 泛型反约束 `allows ref struct`**:引入 `ref struct` 的泛型 API 必须在 XML 注释中说明对调用方的约束,且禁止在 `async` / 迭代器方法中使用。

---

## 4. 代码风格

### 4.1 命名

| 元素 | 规则 |
|---|---|
| 类型、方法、属性、事件 | `PascalCase` |
| 参数、局部变量 | `camelCase` |
| 私有字段 | `_camelCase` |
| 常量 | `PascalCase`(禁止全大写下划线) |
| 接口 | `I` 前缀 |
| 异步方法 | `Async` 后缀(返回 `Task`/`ValueTask` 时) |
| 泛型参数 | `T`、`TKey`、`TResult` |

AI **禁止**发明缩写,除非该缩写是项目既有术语(如 `Ctx`、`Repo` 已在项目中使用)。

### 4.2 文件与命名空间

- 一个文件一个公开类型(嵌套类型、record 的伴生类型除外)。
- 使用 file-scoped namespace:`namespace Foo.Bar;`
- `using` 指令置于文件顶部,`System.*` 在前,按字母序,不使用 `global using` 除非在 `GlobalUsings.cs` 统一声明。

### 4.3 格式

- 4 空格缩进,不使用 Tab。
- 所有控制流语句必须使用大括号,包括单行 `if`。
- 方法签名参数超过 4 个或行长超过 120 字符时换行,每参数一行。
- 表达式体成员(`=>`)仅用于单行、无副作用的成员;`void` 方法带副作用时使用块体。

```csharp
// 推荐
public int Count => _items.Count;
public void Add(Item item) { _items.Add(item); }   // 有副作用 → 块体更清晰

// 禁止
public void Add(Item item) => _items.Add(item);
```

### 4.4 注释

- 公开 API 必须有 XML 文档注释,描述**为什么**而非**做什么**。
- 禁止生成复述代码的注释:`// 将 i 加 1`。
- 禁止生成"AI 风格"的冗长块注释、装饰性分隔线、`// ====` 标题。

---

## 5. 异步编程

**5.1(必须)** 所有 I/O 密集方法提供带 `CancellationToken` 的重载,并向下传递。

**5.2(必须)** 禁止 `async void`,事件处理器除外。

**5.3(必须)** 库代码使用 `ConfigureAwait(false)`;应用层(ASP.NET Core、控制台入口)可省略。

**5.4(必须)** 禁止 `.Result`、`.Wait()`、`.GetAwaiter().GetResult()` 阻塞异步代码。

**5.5(应当)** 高频、可同步完成的路径使用 `ValueTask`,但禁止对 `ValueTask` 多次 `await`。

**5.6(必须)** `Task.Run` 不得用于包装同步 I/O 来"制造异步"。

```csharp
// 禁止
public async Task<Data> LoadAsync() => await Task.Run(() => File.ReadAllText(path));

// 必须
public async Task<Data> LoadAsync(CancellationToken ct)
    => await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
```

---

## 6. 性能与内存

**6.1(应当)** 热路径上优先 `ReadOnlySpan<char>` / `ReadOnlySpan<byte>` 处理字符串与缓冲区,减少 `Substring` 分配。

**6.2(必须)** 小缓冲(< 256 字节)可用 `stackalloc`,但不得在循环内累积分配或在 `async` 方法中使用。

**6.3(必须)** 禁止为了"看起来高效"而引入 `ArrayPool<T>`、`MemoryPool<T>`——必须附带基准测试或火焰图证据,且确保 `Return` 在所有路径上执行(推荐 `try/finally`)。

**6.4(应当)** LINQ 链在热路径中超过 3 个操作符时应改为显式循环;冷路径可保留 LINQ 可读性。

**6.5(必须)** 结构体实现 `IEquatable<T>` 并重写 `GetHashCode`,避免默认反射式比较。

---

## 7. 安全

**7.1(必须)** 禁止字符串拼接 SQL;统一使用参数化查询或 ORM。

**7.2(必须)** 用户输入在进入日志前必须脱敏(密码、令牌、身份证、卡号);禁止用插值把整个对象 `ToString()` 写入日志。

**7.3(必须)** 禁止硬编码密钥、连接字符串、证书;统一通过 `IConfiguration` / 密钥管理服务获取。

**7.4(必须)** 反序列化外部数据时:禁用 `TypeNameHandling.All`(Newtonsoft)或使用 `JsonSerializerOptions` 的默认安全配置;`BinaryFormatter` 全面禁止。

**7.5(应当)** 所有外部输入在边界处校验(长度、范围、格式),内部不再重复校验。

**7.6(必须)** 加密操作统一调用项目封装(`ICryptoService`),禁止 AI 自行 `new AesManaged()` 或拼接加密模式。

---

## 8. 测试

**8.1(必须)** 新增公开行为必须附带单元测试;AI 不得声称"逻辑简单无需测试"。

**8.2(必须)** 测试必须可重复、无外部依赖(时间用 `TimeProvider`,随机用注入的种子,文件用内存实现)。

**8.3(必须)** 禁止 `Thread.Sleep`;异步等待使用 `await Task.Delay(timeout, ct)` 配合 `TestContext` 或 `FakeTimeProvider`。

**8.4(应当)** 一个测试一个断言主题;参数化优先使用 `[Theory]` + `[InlineData]`。

**8.5(必须)** 针对 C# 14 新特性(field 属性、扩展属性、空条件赋值)至少覆盖"null 输入"与"默认值"路径。

---

## 9. 依赖管理

**9.1(必须)** 新增 NuGet 包必须由人类确认;AI 不得自行添加依赖。

**9.2(必须)** 不得引入与现有包功能重叠的库(如同时存在 `Newtonsoft.Json` 与 `System.Text.Json`)。

**9.3(应当)** 优先使用 BCL(.NET 10)提供的能力,而非第三方轻量封装。

---

## 10. AI 上下文文件模板

在仓库根目录维护 `.github/copilot-instructions.md`(或 `CLAUDE.md` / `.cursorrules`),至少包含:

```markdown
## 技术栈
- .NET 10, C# 14, <框架>, <ORM>, <测试框架>

## 强制规则
- 目标框架与 LangVersion 不得修改
- 可空引用类型已开启,禁止使用 null!
- 新增公开 API 必须带 XML 注释与单元测试
- 异步方法必须接收 CancellationToken
- 禁止新增 NuGet 依赖
- 禁止 #pragma warning disable

## 目录约定
- src/<Project>/ 生产代码
- tests/<Project>.Tests/ 测试
- 扩展方法统一放在 <Project>.Extensions 命名空间

## C# 14 使用边界
- field 关键字:仅用于属性访问器内的轻量规范化
- 扩展块:仅用于第三方类型,放在 *Extensions 静态类
- 空条件赋值:禁止用于业务状态变更
- 新增重载禁止仅以 string/ReadOnlySpan<char> 区分
```

---

## 11. 代码评审清单(AI 产出专用)

评审 AI 生成的 PR 时,逐项核对:

- [ ] `dotnet build` 与 `dotnet format --verify-no-changes` 通过
- [ ] 无新增警告压制(`#pragma`、`SuppressMessage`、`NoWarn`)
- [ ] 无臆造 API(所有新引用符号可导航)
- [ ] 公开 API 可空性标注完整
- [ ] 异步方法传递 `CancellationToken`,无 `.Result` / `.Wait()`
- [ ] 新增 C# 14 特性用法符合第 3 节边界
- [ ] 无重载歧义风险(尤其 span / array)
- [ ] 无占位实现、无复述性注释
- [ ] 新增行为有对应测试
- [ ] 无新增依赖、无硬编码密钥
- [ ] 变更范围与任务描述一致,无夹带修改

---

## 12. 附录:AI 常见错误速查

| 错误 | 典型表现 | 修正 |
|---|---|---|
| 臆造 API | 调用不存在的 `StringExtensions.IsNumeric` | 搜索后再写,或自行实现 |
| 过度新语法 | 每个属性都改写为 `field` 形式 | 仅在需要规范化时使用 |
| 忽略可空 | 对可能为 null 的值直接解引用 | 显式判空或使用 `?.` + 默认值 |
| 空条件赋值滥用 | `order?.Status = Paid;` 吞掉失败 | 显式判空并返回结果 |
| span 重载歧义 | 同时暴露 `Foo(byte[])` 与 `Foo(Span<byte>)` | 用方法名区分 |
| 异步假象 | `Task.Run(() => File.ReadAllText(...))` | 改用原生异步 API |
| 注释噪声 | `// 遍历列表` | 删除,或改为解释"为什么" |
| 风格漂移 | 新文件用 Tab、旧文件用 4 空格 | 以文件既有风格为准 |
| 夹带重构 | 修一个 bug 顺手重排 20 个文件 | 拆分 PR |

---

**结语:** C# 14 的新特性(field 属性、扩展块、隐式 span 转换、空条件赋值)显著提升了表达力,但也放大了 AI 生成代码的隐式行为与歧义风险。本规范的核心判断标准始终是:**这段代码能否被一位不了解上下文的工程师在 10 分钟内完整审查并确信其正确性。** 不能满足这一标准的 AI 产出,无论语法多么现代,都应被打回。