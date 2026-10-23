# 远程 AI 文本纠错（一期）任务文档

> 目录：`docs/remote-proofread/`
> 状态：阶段 1–5 完成
> 关联规范：<../ASR 字幕文本受控编辑规范：纠错、大小写与标点恢复.md>

## 1. 背景与目标

转写（sherpa-onnx / SenseVoice）输出的是**无标点、大小写不规范、含少量识别错误**的文本。本任务把转写结果交给远程 AI（OpenAI Chat Completions 兼容协议），执行：

1. 文本纠错（同音/近形错字、专名、术语）
2. 英文大小写恢复
3. 标点恢复（中文全角 / 英文半角）

一期只处理**视频 / 音频转写产物**，输出覆盖 `{stem}.srt` 与 `{stem}.txt`。

## 2. 非目标（一期不做）

- 字幕文件（`.srt` / `.ass` 输入）的纠错（需要新增 SRT 解析与 planner 支持）
- 翻译、配音、字幕切行重排
- 术语表编辑 UI（`TextEditSettings.Glossary` 先留接口）
- 多轮复核 / 自我修正
- 远程失败时回退本地标点模型（**禁止隐式降级**）

## 3. 关键决策

| 项目 | 决策 | 理由 |
|---|---|---|
| 交互模型 | 逐块、单轮、无历史；块内失败重试 1 次 | 服务端无状态；避免 token 线性增长 |
| 输出契约 | 只返回 `edits` 指令，不返回整段文本 | 对齐既有规范；本地可逐条校验，杜绝整段改写 |
| 定位方式 | `id`（cue 编号）+ `start/end` 相对该 cue；`original` 必须精确匹配 | 分块边界不污染偏移；失配时可回退唯一匹配 |
| 分块 | 约 1200 字符/块；单条超长独立成块；附前后各 1 条上下文 | 控制单次请求体积与超时 |
| 校验 | confidence ≥ 0.85；`replace` 长度差 ≤ 2；`case` 仅大小写；`insert_punct` 仅标点；单 cue 编辑字符占比 ≤ 30% | 防止润色式改写 |
| 失败 | 未配置远程平台/密钥 → 任务失败；单块失败 → 保留原文并计数；全部失败 → 任务成功 + 警告 | 转写本身有效，不因纠错丢结果 |
| 参数入口 | 转写节的 `proofread` Toggle（一个总开关），模型用「模型管理」的 Active 平台 | 避免「多模型靠遍历顺序决定行为」 |
| 进度 | 合并进 `Step.Asr`：转写 0–85%，纠错 85–100% | 一期不新增队列步骤 |
| 本地标点 | 纠错启用时强制 `PunctuationWriteToText=false`，本地标点只用于断句 | 避免双重标点 |
| 并发 | 一期串行（逐块） | 先保证可预测与限流，二期再评估 2 路 |

## 4. 阶段总览

| 阶段 | 内容 | 状态 | 文档 |
|---|---|---|---|
| 1 | Core 契约与参数 | [x] 完成 | [01-core-contracts.md](01-core-contracts.md) |
| 2 | AI 文本编辑器（分块/解析/校验） | [x] 完成 | [02-ai-text-editor.md](02-ai-text-editor.md) |
| 3 | 执行编排与落盘 | [x] 完成 | [03-orchestration.md](03-orchestration.md) |
| 4 | UI 与三语文案 | [x] 完成 | [04-ui-i18n.md](04-ui-i18n.md) |
| 5 | 测试与真实素材验收 | [x] 完成 | [05-testing.md](05-testing.md) |

每个阶段完成时：更新本表状态 + 阶段文档底部的完成记录（构建结果、SmokeTest 结果、截图路径）。

## 5. 总体验收标准

- `dotnet build Subline.sln -m:1`：0 警告 0 错误
- `.tmp/SmokeTest`：0 FAIL，覆盖契约解析、分块、校验、失败保留原文
- 真实素材（3 分钟中文 + 英文各一条）：
  - 字幕条数与时间轴零漂移
  - 人工抽查 20 条，无润色式改写
  - 标点、大小写、错字修复可量化
- 取消任务不覆盖已生成的 ASR 原始字幕
- 日志与 UI 不记录字幕全文
- 三语文案键一致（331 条，`audit-keys.py` 无 missing/extra），截图验收

## 6. 风险与对策

| 风险 | 对策 |
|---|---|
| 模型返回非 JSON / 夹带解释 | 解析容错（去 ```` ```json ````）；块级重试 1 次；仍失败保留原文 |
| 端点不支持 `response_format` | 400 时去掉该字段重试一次（只降级一次） |
| 偏移错位 | `original` 必须与 `text[start..end]` 一致；失配时块内唯一 `IndexOf` 兜底；仍失败丢弃该 edit |
| 模型润色 | 单 cue 编辑字符占比阈值 + 逐条类型/长度校验 |
| 长句变长 | 只在同一条 cue 文本内插入换行，不重排时间轴 |
| 跨块术语不一致 | 块间重叠 1 条；二期术语表 |
| 隐私 | 首次启用提示；日志不记录正文 |

## 7. 代码入口索引（撰写时）

| 位置 | 作用 |
|---|---|
| `src/Subline.Core/ParamSchema.cs` | 转写节字段（`AsrSection`） |
| `src/Subline.Core/MediaParameterResolver.cs` | `ResolveAsr` 参数解析 |
| `src/Subline.Core/AsrSettings.cs` | ASR 设置模型 |
| `src/Subline.Ai/ILlmClient.cs` | 远程调用契约 |
| `src/Subline.Ai/HttpLlmClient.cs` | 请求体与重试 |
| `src/Subline.Ai/Speech/TranscriptionContracts.cs` | 转写请求/结果 |
| `src/Subline.Ai/Speech/SubtitleWriter.cs` | cue / SRT / 纯文本 |
| `src/Subline.App/ViewModels/MainViewModel.cs` | `RunTaskAsync` / `RunAsrAsync` 编排 |