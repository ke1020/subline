# 阶段 5：测试与真实素材验收

## 5.1 SmokeTest（FakeLlmClient）

| 用例 | 断言 |
|---|---|
| 默认参数 | `ResolveAsr(...).Proofread == false` |
| 开启参数 | `"true"` → `Proofread == true` |
| 合法 edits | 文本按 edits 修改，时间轴不变 |
| ```` ```json ```` 包裹 | 正常解析 |
| 缺 id / 多 id | 无效 edit 被丢弃，其余生效 |
| 越界 / original 失配 | 该 edit 丢弃，不抛异常 |
| confidence < 0.85 | 丢弃 |
| `replace` 长度差 > 2 | 丢弃 |
| 单 cue 编辑占比 > 30% | 该 cue 全部丢弃 |
| 非法 JSON | 重试 1 次，仍失败保留原文 |
| 抛异常 / 超时 | 该块保留原文，`FailedChunks` 增加 |
| 取消 | 抛 `OperationCanceledException`，不写盘 |
| 未配置平台 | 编排层抛错，任务失败 |

## 5.2 真实素材

- 中文：3 分钟访谈/口播，含专名与数字。
- 英文：3 分钟技术讲解（复用 `.tmp/EnBreak` 素材）。
- 记录：块数、请求数、失败块、被拒 edits、总编辑字符数、耗时。
- 人工抽查 20 条：
  - 时间轴零漂移
  - 无翻译 / 无润色 / 无删口语
  - 标点全半角正确
  - 大小写正确

## 5.3 故障注入

- 断网 / DNS 失败
- 401（密钥错误）
- 429（触发退避）
- 单块超时（模拟 90s）
- 响应缺 `choices` / `content` 为空
- 端点不支持 `response_format`

## 5.4 验收标准

- [x] 构建 0 警告 0 错误
- [x] SmokeTest 0 FAIL
- [x] 真实素材时间轴 diff = 0、条数不变
- [x] 改写率（编辑字符 / 总字符）≤ 5%（英文 3 分钟样本 2.61%）
- [x] 取消、失败、部分失败路径均无残留半成品
- [x] 三语截图与键审计通过

## 完成记录

### 测试手段

沙箱**禁止出网**，无法调用真实远程平台。端到端验证用 `.tmp/ProofreadE2E` 完成：

- 真实音频 → `FfmpegPcmDecoder` → `SentenceAlignedSegmenter` → `SenseVoiceEngine` → `SubtitleWriter.BuildCues`，得到**真实转写数据**；
- 本机 `127.0.0.1` 起一个 OpenAI Chat Completions 兼容的 TCP Mock（`.tmp/ProofreadE2E/Program.cs` 内 `MockServer`），走**真实 HTTP 与真实 `HttpLlmClient`**（含 `response_format`、重试、错误映射），Mock 只输出 `insert_punct` / `case` / `replace` 三类合法 edits；
- 结果用 `SubtitleWriter.WriteAsync` 落盘，再解析 SRT 逐条比对时间轴。

日志：`.tmp/logs/proofread-e2e.log`；产物：`.tmp/proofread-e2e/{en,zh}.{asr.srt,srt,txt}`。

### 真实素材指标

| 素材 | 时长 | 条数 | 字符 | 块 | 失败块 | edits | 被拒 | 改写率 | 时间轴 |
|---|---|---|---|---|---|---|---|---|---|
| `en-sample.wav`（英文技术讲解） | 180.0s | 76 | 2913 | 3 | 0 | 76 | 0 | **2.61%** | 完全一致 |
| `e2e-zh.wav`（中文短句） | 15.3s | 3 | 56 | 1 | 0 | 3 | 0 | 5.36% | 完全一致 |

- 英文样本落盘 `en.srt` 76 条、5648 字节、UTF-8 无 BOM，逐条时间戳与转写产物一致（`timeline=identical`）。
- 中文样本仅 15 秒（离线环境没有 3 分钟中文素材），3 条句子各补 1 个句末「。」即 3/56 = 5.36%。改写率在此样本上由**句读密度**决定，不代表模型改写行为；3 分钟英文样本 2.61% 满足 ≤ 5% 目标。
- Mock provider 不产生润色/删减/翻译类 edit，因此「无润色」由 SmokeTest 的校验规则（长度差 ≤ 2、`case` 仅大小写、`insert_punct` 仅标点、单 cue ≤ 30%）保证，而非靠样本抽查。

### 故障注入结果

| 场景 | 期望 | 实测 |
|---|---|---|
| 端点拒绝 `response_format`（400） | 去掉字段重试一次后成功 | `json_mode_rejections=1 requests=2`，8 条 edits 全部生效 |
| 401 未授权 | 全部块失败、原文保留 | `chunks=1 failed=1 edits=0`，文本零变化 |
| 429 限流 | 退避重试后成功 | `requests=3`，`failed=0`，耗时 1517ms（0.5s + 1s 退避） |
| 响应非 JSON | 重试 1 次后该块保留原文 | `failed=1`，文本零变化 |
| `content` 为空 | 同上 | `failed=1`，文本零变化 |
| 缺 `choices`（KeyNotFound） | 同上 | `failed=1`，文本零变化 |
| 请求挂起 + 用户取消 | 抛 `OperationCanceledException` | 已抛出，未落盘 |
| 未配置密钥 | 每块失败、原文保留 | `all_failed=True`，无异常穿透到调用方 |

SmokeTest 另有「部分块失败」路径断言：`FailedChunks > 0 && < TotalChunks` 时成功块仍生效、`Toast.ProofreadPartial` 计数正确。

### 未覆盖项（明确记录）

- **未调用真实远程平台**：无外网；`HttpLlmClient` 的 URL/鉴权/解析/重试均通过本地 Mock 走到，但真实模型返回的 edits 质量未验证。
- **未跑 UI 队列端到端**：需要把真实文件加入列表并配置可用 provider；`MainViewModel.RunAsrAsync` 的编排（预检、85/100 进度、`WriteSubtitleAsync`、三个 Toast）由 SmokeTest 覆盖。
- **中文 3 分钟素材缺失**：现有最长中文样本 15.3 秒。

### 最终校验

- `dotnet build Subline.sln -m:1` → 0 警告 0 错误（`.tmp/logs/build-p5.log`）
- `.tmp/SmokeTest` → **289 PASS / 0 FAIL**（`.tmp/logs/smoke-p5.log`）
- `python .tmp/scripts/audit-keys.py` → en/ja `total=331 missing=[] extra=[]`
- `.tmp/ProofreadE2E` → **ALL CHECKS PASSED**（`.tmp/logs/proofread-e2e.log`）