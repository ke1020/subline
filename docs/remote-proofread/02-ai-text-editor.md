# 阶段 2：AI 文本编辑器

## 目标

在 `Subline.Ai` 内实现「cue 列表 → 分块 → 远程 edits → 本地校验与应用」的完整链路，可脱离 UI 单测。

## 2.1 扩展远程调用契约

`src/Subline.Ai/ILlmClient.cs`：

```csharp
public sealed record LlmRequest(
    string UserPrompt,
    string? SystemPrompt = null,
    double? Temperature = null,
    bool JsonMode = false);
```

`src/Subline.Ai/HttpLlmClient.cs`：

- `temperature` 使用 `request.Temperature ?? _options.Temperature`
- `JsonMode` 时附加 `response_format: { "type": "json_object" }`
- 若返回 400 且响应体提示不支持 `response_format`，去掉该字段**重试一次**（仅一次）
- 每次请求仍走现有 429/5xx 指数退避；4xx 不重试
- 日志与异常消息不包含 prompt 正文

## 2.2 新增 `src/Subline.Ai/Text/`

| 文件 | 职责 |
|---|---|
| `ITextEditService.cs` | 对外接口与结果类型 |
| `RemoteTextEditor.cs` | 分块、请求、校验、应用 |
| `EditPrompt.cs` | system prompt 与请求 JSON 构造 |
| `EditResponseParser.cs` | 解析 `edits`、容错、校验 |
| `TextEditProgress.cs` | 块级进度 |

接口：

```csharp
public interface ITextEditService
{
    Task<TextEditResult> EditAsync(
        IReadOnlyList<SubtitleCue> cues,
        TextEditSettings settings,
        IProgress<TextEditProgress>? progress,
        CancellationToken cancellationToken);
}

public sealed record TextEditResult(
    IReadOnlyList<SubtitleCue> Cues,
    int EditCount,
    int RejectedEdits,
    int FailedChunks,
    int TotalChunks);
```

## 2.3 请求契约（对既有规范的扩展）

在既有规范（`edits` 指令）基础上增加 `id`，偏移相对该 cue，而不是整块拼接文本：

```json
{
  "items": [
    { "id": 1, "text": "第一句原文" },
    { "id": 2, "text": "第二句原文" }
  ]
}
```

返回：

```json
{
  "edits": [
    { "id": 1, "type": "insert_punct", "start": 6, "end": 6,
      "original": "", "replacement": "。", "reason": "句末句号", "confidence": 0.96 }
  ]
}
```

- `id` 为块内从 1 开始的序号，必须来自输入。
- `start/end` 按 UTF-16 code unit 计（C# `string` 索引），`0 <= start <= end <= text.Length`。
- 模型不得输出时间戳、SRT、整段文本或解释。

system prompt 以既有规范为蓝本，追加：

1. 只输出 `{ "edits": [...] }`，无编辑输出 `{ "edits": [] }`；
2. 每条 edit 必须带输入中的 `id`；
3. `original` 必须逐字符等于 `text[start..end]`；
4. 不确定就返回空 edits。

## 2.4 分块

- 按 cue 顺序累计字符数，达到 `MaxCharsPerChunk`（默认 1200）切块。
- 单条 cue 超过上限时独立成块（不拆 cue）。
- 每块附带**前一条** cue 作为上下文（不要求模型编辑它；其 `id` 标记为 `context: true` 或直接用负 id）。
- 一期串行发送；`progress` 按完成块数上报。

## 2.5 本地校验（逐条）

| 校验 | 处理 |
|---|---|
| `id` 不属于本块 | 丢弃 |
| `start/end` 越界或 `start > end` | 丢弃 |
| `original != text[start..end]` | 尝试块内唯一 `IndexOf(original)` 定位；失败丢弃 |
| `confidence < 0.85` | 丢弃 |
| `replace` 长度差 > 2 | 丢弃 |
| `case` 替换后字母序列不一致 | 丢弃 |
| `insert_punct` 替换含非标点/空格/换行 | 丢弃 |
| 同一 cue 编辑字符占比 > 30% | 丢弃该 cue 的全部 edits |
| 同一位置冲突 | 保留首条，丢弃后续 |

- `replace` / `case` 按 `start` 降序应用，避免偏移漂移；`insert_punct` 同位置先应用。
- 应用后不改变 cue 的 `Start` / `End`，不新增/删除 cue。

## 2.6 失败与重试

- JSON 解析失败 / `edits` 全被校验丢弃 → 同一请求重试 1 次。
- 仍失败：该块保留原文，`FailedChunks++`，继续下一块。
- 取消：每块前后 `ThrowIfCancellationRequested()`；已应用块保留在内存，不写盘。
- 远程未配置 / 无密钥：由调用方（阶段 3）预检并抛错，不在此层静默处理。

## 2.7 DI

`AddSublineAi` 中注册：

```csharp
services.AddSingleton<ITextEditService, RemoteTextEditor>();
```

## 验收

- [x] 构建 0 警告 0 错误
- [x] SmokeTest（FakeLlmClient）覆盖：合法 edits、` ```json ` 包裹、缺 id、多 id、越界、original 失配、confidence 低、改写超阈值、非法 JSON 重试、抛异常保留原文、取消
- [x] 时间轴与 cue 条数在编辑后不变

## 完成记录

- 新增：`src/Subline.Ai/Text/{ITextEditService,RemoteTextEditor,EditPrompt,EditResponseParser,TextEditProgress}.cs`
- 扩展：`LlmRequest` 增加 `Temperature` / `JsonMode`；`HttpLlmClient` 支持 `response_format` 与 400 降级（仅一次）
- DI：`AddSublineAi` 注册 `ITextEditService → RemoteTextEditor`
- 构建：`.tmp/logs/build-p2b.log`（0 警告 0 错误）
- SmokeTest：`.tmp/logs/smoke-p2b.log` — 281 PASS / 0 FAIL，新增 21 条断言语义覆盖：
  - 应用标点与大小写、计数/块数、时间轴与条数不变、请求 JSON 模式、提示词含块内 id
  - JSON 围栏兼容、缺 id 丢弃、越界 id 丢弃、越界区间丢弃、原文唯一重定位、多义原文丢弃
  - 低置信度丢弃、超比例改写丢弃、同位置冲突保留首条
  - `insert_punct` 只允许标点、`case` 只允许大小写、`replace` 长度差受限
  - 解析失败重试一次、异常保留原文、支持取消、按字符数分块
- 实现细节偏差：单块远程异常时**不在编辑层重复重试**（`HttpLlmClient` 已做 429/5xx 退避），直接计 `FailedChunks`；仅解析失败或全部被校验丢弃时重试一次
- 已知：`MaxCharsPerChunk` 下限被钳制为 200，避免极小值导致请求碎裂