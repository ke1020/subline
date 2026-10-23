# 阶段 3：执行编排与落盘

## 目标

把文本编辑器接入现有 ASR 链路，保证进度、取消、失败与文件覆盖行为可预测。

## 3.1 转写结果携带 cues

`src/Subline.Ai/Speech/TranscriptionContracts.cs`：

```csharp
public sealed record TranscriptionResult(
    string SubtitlePath,
    string TextPath,
    int CueCount,
    TimeSpan Duration,
    string VadMode,
    IReadOnlyList<SubtitleCue> Cues);
```

- `TranscriptionService.TranscribeAsync` 在写盘前保留 `cues`，一并返回。
- 避免纠错阶段回读 SRT（无解析器、且会丢格式）。

## 3.2 `RunAsrAsync` 时序

`src/Subline.App/ViewModels/MainViewModel.cs`：

```text
1. 解析模型目录、ffmpeg、输出目录（现状）
2. proofread 启用时：PunctuationWriteToText 强制 false
3. TranscribeAsync（进度 0–85%）
4. proofread 启用时：
   a. 预检 ILlmProfileStore.Active + IScuritStore 密钥
      失败 → InvalidOperationException(Toast.ProofreadNoProvider) → FailTask
   b. ITextEditService.EditAsync（进度 85–100%）
   c. 成功 → 覆盖 srt / txt
5. 步骤标记完成
```

- 进度映射：`ASR 0–0.85`，`纠错 0.85–1.0`；仍记在 `Step.Asr` 上。
- 本地标点仍参与断句（`EndsSentenceHint`），只是不写进字幕文本。

## 3.3 落盘规则

- 仅当纠错成功（至少一块成功且未被取消）才覆盖：
  - `{stem}.srt` ← `SubtitleWriter.ToSrt(cues)`
  - `{stem}.txt` ← `SubtitleWriter.ToPlainText(cues)`
- UTF-8 无 BOM，行尾与现有 `TranscriptionService` 一致。
- 取消 / 全部块失败：不覆盖，保留 ASR 原始产物。
- 不生成 `.bak` / `.orig` 等额外文件。
- 长句变长只在同一条 cue 文本内插入 `\n`，不重建时间轴。

## 3.4 失败分类

| 情况 | 行为 |
|---|---|
| 未配置 Active 平台 / 无密钥 | 抛错 → `FailTask`，提示去「模型管理 → 远程 API」 |
| 单块 JSON 失败（重试后） | 保留该块原文，`FailedChunks++`，继续 |
| 部分块失败 | 任务成功，Toast 提示「N 块未纠错」 |
| 全部块失败 | 任务成功，Toast 警告，文件保持 ASR 原文 |
| 用户取消 | `OperationCanceledException` → `ResetTask`，不写盘 |
| HTTP 401/403 | 不重试，`FailTask`，提示检查密钥 |

## 3.5 队列与提示

- 沿用 `Step.Asr`，不新增 `MediaStepKind`。
- `UpdateQueueHint` 在纠错阶段可显示「正在纠错…」（可选，不阻塞）。
- 字幕类型（无 ASR）不进入此链路，保持现有模拟行为。

## 验收

- [x] 构建 0 警告 0 错误
- [x] 纠错成功后 srt/txt 被覆盖，条数与时间轴不变
- [x] 取消后文件仍是 ASR 原始结果
- [x] 无密钥时任务失败且提示可定位
- [x] 单块失败时任务成功并提示
- [x] 日志无字幕正文

## 完成记录

- `TranscriptionResult` 新增 `Cues`，`TranscriptionService` 写盘后原样返回内存 cues（不回读 SRT）
- `MainViewModel` 注入 `ITextEditService`；`RunAsrAsync`：
  - 纠错启用时预检 `ILlmProfileStore.Active` + `ISecretStore` → 缺失抛 `Toast.ProofreadNoProvider`
  - 转写进度映射 0–85%，纠错 85–100%（仍记在 `Step.Asr`）
  - 纠错启用时强制 `PunctuationWriteToText = false`
  - 至少一块成功且有改动才覆盖 srt/txt；全部块失败只 Toast、不覆盖；部分失败 Toast `Toast.ProofreadPartial`
- 抽出 `SubtitleWriter.WriteAsync(path, path, cues, ct)`，转写与纠错落盘共用（UTF-8 无 BOM）
- 新增三语 Toast：`Toast.ProofreadNoProvider` / `Toast.ProofreadPartial` / `Toast.ProofreadFailed`
- 构建：`.tmp/logs/build-p3.log`（0 警告 0 错误）
- SmokeTest：`.tmp/logs/smoke-p3.log` — 285 PASS / 0 FAIL，新增：
  - 纠错落盘覆盖旧文件、SRT 无 BOM、内容与 cues 一致、时间轴不变（`.tmp/proofread-flow/`，测试后清理）
- 待补：真实素材端到端（阶段 5）