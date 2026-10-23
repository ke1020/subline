# 阶段 1：Core 契约与参数

## 目标

把「是否纠错」变成可持久化、可解析的参数，并定义编辑策略模型；此阶段不发起任何网络请求。

## 改动清单

### 1.1 新增 `src/Subline.Core/Text/TextEditSettings.cs`

```csharp
namespace Subline.Core;

public sealed record TextEditSettings(
    int MaxCharsPerChunk = 1200,
    double MinConfidence = 0.85,
    double MaxEditRatio = 0.30,
    string? Glossary = null,
    string Language = "auto");
```

- 仅放策略参数，不放密钥、不放 provider。
- `Glossary` 一期只留接口，UI 不暴露。

### 1.2 `src/Subline.Core/AsrSettings.cs`

- 在 record 末尾追加 `bool Proofread = false`，保持现有调用兼容。
- `MediaParameterResolver.ResolveAsr` 读取 `"proofread"`：

```csharp
Proofread: string.Equals(Value(group, overrides, "proofread"), "true",
    StringComparison.OrdinalIgnoreCase)
```

### 1.3 `src/Subline.Core/ParamSchema.cs`

- `AsrSection` 第三字段由 `Select("proofreadModel", "Param.SmartProofread", ...)` 改为：
  - `Toggle("proofread", "Param.SmartProofread")`
- 删除 `AsrSection` 中的 Qwen / DeepSeek / GPT 模型列表（模型统一由 Active 远程平台决定）。
- 字幕类型的独立 `ProofreadSection` 暂不改动（二期接入 SRT 后统一）。
- 注意：参数面板已支持 `ParamFieldKind.Toggle`（`ToggleFieldViewModel`），无需新增控件。

### 1.4 `src/Subline.Core/BatchData.cs`

- 三处 `Set(video/audio/subtitle, "proofreadModel", ProofreadOff)`：
  - 视频、音频改为 `Set(..., "proofread", "false")`。
  - 字幕保留 `proofreadModel`（其节一期不执行），避免影响现有字幕面板。

### 1.5 本地化

- `Param.SmartProofread` 文案改为「远程纠错（错字 / 大小写 / 标点）」/ 英文 / 日文对应。
- 三份 `Strings.*.json` 键集合保持一致。

## 验收

- [x] 构建 0 警告 0 错误
- [x] 新参数默认关闭
- [x] `proofread=true` 时 `ResolveAsr(...).Proofread == true`
- [x] 转写节渲染为 Toggle，勾选后 `SegmentRange`/参数持久化正常
- [x] 旧 `FileOverrides` 中 `proofreadModel` 不导致崩溃（被忽略）

## 完成记录

- 构建：`.tmp/logs/build-p1b.log`（0 警告 0 错误）
- SmokeTest：`.tmp/logs/smoke-p1b.log` — 259 PASS / 0 FAIL，新增三条断言：
  - `ASR 默认关闭远程纠错`
  - `ASR 开启远程纠错`
  - `旧 proofreadModel 参数被忽略`
- UI 验收：`.tmp/scripts/p1-proofread-uia.ps1` → `.tmp/logs/p1-proofread-uia.log`
  - 三语下 `proofread` 均渲染为 `ControlType.CheckBox`，默认 `Off`
  - OCR 确认文案：中文「远程纠错（错字 / 大小写 / 标点）」、英文「Remote proofread (typos / casing / punctuation)」、日文「リモート校正（誤字／大小文字／句読点）」，均未截断
  - 截图：`.tmp/shots/p1-proofread-{zh-Hans,en,ja}.png`
  - 已知限制：Avalonia UIA 对 CheckBox 的 `TogglePattern.Toggle()` 抛异常（`不支持的模式`），交互行为以 SmokeTest 断言为准
- 注：`Param.SmartProofread` 原下拉模型列表已移除，转写节现在只有「转写模型」「语言」「远程纠错」+ 条件追加的标点字段