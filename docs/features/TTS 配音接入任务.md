# TTS 配音接入任务书

> 状态：P0 / P1 已落地（T1–T4 完成，T5 已验证 IndexTTS 主链路，T8–T10 补齐引擎引导 / 降级提示 / 中断验证）
> 更新：2026-10-27
> 适用模块：`Subline.Core` / `Subline.Ai` / `Subline.App`

## 1. 目标与范围

把 `models/IndexTTS1.5` 与 `models/VoxCPM2` 两个本地 TTS 模型接入现有队列流程，用 `crispasr.exe` 合成配音。

**本期范围（P0 + P1）**

- 字幕文件任务（`.srt` / `.ass` / `.ssa`）输出**配音音频** `{stem}.dub.wav`。
- 支持两种本地模型：IndexTTS1.5（`indextts`）、VoxCPM2（`voxcpm2-tts`）。
- 支持参考音色（参考 WAV / voice pack）、语速、三种时间轴对齐策略。
- 复用现有队列步骤（`Step.Tts`）、任务日志与调试日志（`IDebugTrace`）。

**不在本期范围**

- 视频换配音、混流回视频、BGM 混合（需要扩展 `VideoExecution` 与 FFmpeg 混流步骤）。
- 云端 TTS。

> 模型来源：已从「用户手工放入 `models/` + 目录扫描」改为**安装式调用**——配音模型与识别模型一样登记在
> `models.json`（`kind=tts`），在「模型管理」中下载到 `models/tts/<id>/`，安装完成后才出现在配音模型下拉里。
>
> 引擎：早期只有 crispasr（识别 + 配音共用）。T11 起改为「模型声明引擎」，audio.cpp 作为第二套配音引擎接入，
> 用于只有 audio.cpp 实现的 Ming 3.0 TTS；两条链路的对外契约（`ITtsService` / `ITtsHost`）保持不变。

## 2. 已实测事实（crispasr 0.8.43, CPU 版, 2026-10-24）

| 项 | 结论 |
|---|---|
| 模型加载 | `--backend indextts -m indextts-gpt-q8_0.gguf --codec-model indextts-bigvgan.gguf`；`--backend voxcpm2-tts -m voxcpm2-f16.gguf` |
| 后端能力 | 两者均为 `tts + voice-cloning`，**不支持 `--tts-speed`**，必须提供参考音色 |
| 常驻服务 | `--server --host 127.0.0.1 --port N`，就绪 **26–64 s**（IndexTTS q8_0，实测波动） |
| 合成接口 | `POST /v1/audio/speech`，返回 `200 audio/wav`，**24 kHz / mono / pcm_s16le** |
| 音色 | `--voice <参考.wav>` 于启动参数指定，请求体**不带** `voice`。`--voice-dir` + 请求 `voice` 的 profile 模式实测会生成异常长音频（17 字 → 18 s），已弃用 |
| 授权 | 请求带 `voice` 时**必须**带 `consent_attestation`，否则 `400 consent_required` |
| 生成性能 | CPU 版约 **5 倍实时**（3.5 s 音频 ≈ 19 s；18.3 s 音频 ≈ 91 s） |
| 未带 voice | 使用启动参数 `--voice` 的参考音频 |

实测命令（IndexTTS）：

```text
crispasr --backend indextts -m <models>\IndexTTS1.5\indextts-gpt-q8_0.gguf
         --codec-model <models>\IndexTTS1.5\indextts-bigvgan.gguf
         --voice-dir <voices> --server --host 127.0.0.1 --port 8132 --threads 4
         --i-have-rights --no-spoken-disclaimer --accept-marking-responsibility
```

请求体（已实测通过）：

```json
{
  "input": "待合成文本",
  "voice": "xiangke",
  "response_format": "wav",
  "consent_attestation": "I have the speaker consent for this voice reference"
}
```

## 3. 设计决策

1. **默认去掉可听的 AI 声明前缀**：固定追加 `--no-spoken-disclaimer` + `--accept-marking-responsibility`；**保留水印与 C2PA**（不加 `--no-watermark`），标记责任由使用方承担。
2. **server 按需常驻 + 自动拉起 / 热重启**：一个（后端 + 模型 + 音色）组合启动一个进程；配音任务启动前自动确保服务就绪，模型 / 音色 / 推理设备变更时自动重启（会话 key 不同即重启）。首选项仍保留「启动 / 停止服务」作为诊断手段，但用户不必先手动启动。进程异常退出时状态栏显示退出码，「启动服务」变为「重新启动」。
3. **逐条合成**：每条字幕一次请求，得到独立时长，便于对齐与失败重试；进度按条上报。
4. **对齐用后处理实现**：`indextts` / `voxcpm2` 不支持语速参数，统一用 ffmpeg `atempo` 变速。
5. **安装式模型**：配音模型登记在 `models.json`（`kind=tts`，含 `backend`、主权重与可选 codec 文件），由「模型管理」下载到 `models/tts/<id>/`；`TtsModelLocator` 只解析清单中**已安装**的条目，不再扫描 `models/` 下的任意目录，避免"能选但跑不起来"的半成品目录。
6. **可执行文件外置但位置固定**：`crispasr` 一律取应用目录 `tools/crispasr/<rid>/<variant>/`，不提供自定义路径，也不查 PATH；同一 RID 下的构建按首选项中手动选择的 CPU / GPU 设备挑选。
   - 为什么不做自定义路径：引擎不是单个 exe，同目录下还有按 GPU 后端编译的 ggml 运行库；允许指针指向任意目录，最典型的失败是「选了却缺依赖、启动即崩」，比固定路径更难支持。`--version` 探测只用于展示版本号，不作为可用性门槛。
   - 未安装时（对应未完成清单 T9）：提示条写明**应放置的具体目录**（`EngineLocator.GetInstallDirectory(variant)` 计算，随平台 / 设备变化），并提供「打开目录」与「重新检测」；没有下载源时不再把「下载引擎」置灰了事，用户拖入二进制后点「重新检测」即可，不必重启应用。
  > 2026-11-06 起入口调整：引擎安装（下载 / 打开目录 / 重新检测 / 取消）统一收到「模型管理 → 本地模型」顶部的缺失引擎卡片（`EngineInstallCardViewModel`），首选项只保留只读状态，详见界面体验清单 U44。

## 4. 任务分解与验收

### T1 Core 契约（已完成）

- [x] 新增 `Subline.Core/TtsSettings.cs`：`TtsAlignMode`（`Hybrid` / `Subtitle` / `Audio`）+ `TtsSettings`。
- [x] `MediaParameterResolver.ResolveTts` 只解析任务级参数 `speed` / `alignMode`；模型与参考音色属全局引擎配置。
- [x] `ParamSchema.TtsSection` 保留语速、对齐策略与一行「音色与模型见首选项」的说明；移除 `bgm`。

### T2 Ai TTS 服务（已完成）

- [x] `Subline.Ai/Tts/TtsContracts.cs`：`ITtsService` / `TtsRequest` / `TtsResult`。
- [x] `TtsModelLocator`：从模型清单解析已安装的配音模型（`backend` + 主权重 + codec），识别 `indextts` / `voxcpm2-tts` / `qwen3-tts`。
- [x] `CrispAsrTtsHost`：进程启动、空闲端口、`/health` 等待、请求、异常日志、`Dispose` 杀进程。
- [x] `TtsSynthesisService`：逐条合成 → 测时长 → 对齐 → 拼接 → 写 `{stem}.dub.wav`（音频驱动时另写 `{stem}.dub.srt`）。
- [x] `WavFile`：24 kHz mono PCM 读写、静音填充、按时间轴拼接。
- [x] DI 注册；调试日志经 `IDebugTrace` 记录启动命令、请求、每句耗时、对齐结果。

### T3 App 集成（已完成）

- [x] `AppSettings.TtsModelId` / `TtsVoicePath` / `TtsDevice`；首选项「通用」页统一配置模型下拉、参考音色与推理设备（CPU / GPU）。引擎固定使用 `tools/crispasr` 下的构建，不再支持自定义路径或 PATH 查找。
- [x] `RunTtsAsync` 替代 `Toast.TtsNotAvailable`；步骤进度、日志、调试日志、`FinishedAt` 正常。
- [x] 服务生命周期：首选项内「启动服务 / 停止」+ 状态点（未启动 / 启动中 / 运行中 / 配置已变更需重启 / 异常退出）。
- [x] 配音任务自动拉起与热重启：未运行或配置与运行中会话不一致时，任务入口先 `EnsureTtsServiceAsync` 拉起/重启，失败才报错并给出原因。

### T4 文案与规范（已完成）

- [x] 三语文案：TTS 参数、失败提示、任务日志。
- [x] `AGENTS.md` 补充 TTS 章节（合规开关、产物命名、对齐策略）。

### T5 验证（部分完成）

实测环境：`crispasr` CPU 版 + IndexTTS1.5（q8_0），参考音色 5.7 s，3 条中文字幕。

- [x] 调试日志产出完整（启动命令、逐句耗时、对齐结果）。
- [x] `Hybrid`：2 条变速贴合、1 条回写，总时长 11.40 s，生成 `test.dub.srt`。
- [x] `Subtitle`：3 条全部变速贴合，总时长 10.50 s（与最后一条字幕结束一致），不产出 srt。
- [x] `atempo` 调用成功，单条合成 2.9–3.8 s 音频耗时 14–19 s（CPU）。
- [ ] 长句（> 60 字）与语速 80 / 120 待人工试听确认。
- [ ] `Audio` 模式与 VoxCPM2 待实测（5 GB f16，预期更慢）。
- [x] 取消中断的运行态验证见下方 T10（自动用例覆盖合成中途取消、服务中途被杀、取消后重跑）。

### T6 后续（不做）

- VoxCPM2 CPU 性能实测（q8_0 约 2.6 GB，预期明显慢于 IndexTTS）。
- server 跨任务复用与空闲超时回收。
- 视频换配音 / BGM 混流。
- 音色库管理 UI（当前直接选参考音频文件）。

### T7 安装式模型（已完成）

- [x] `models.json` 新增 `indextts-1.5-gpt-q8_0`（含共用 `indextts-bigvgan.gguf` 声码器）与 `voxcpm2-q8_0`；**所有**配音模型（含原有 `qwen3-tts-*`）统一 `subdirectory: "tts"`，落盘 `models/tts/<id>/`。
- [x] 配音模型补到 6 个档位：Qwen3-TTS 0.6B / 1.7B × base / CustomVoice，外加 IndexTTS 1.5 与 VoxCPM2。1.7B 权重只含 talker 与说话人编码器，清单把 `cstr/qwen3-tts-tokenizer-12hz-GGUF` 的 tokenizer 作为附加文件一起装，启动时经 `--codec-model` 传入；后端 id 取自 `crispasr --list-backends-json`（`qwen3-tts-1.7b-base` / `qwen3-tts-1.7b-customvoice`）。
- [x] 旧布局自动迁移：`IsInstalled` 发现规范目录不存在时，若 `models/` 下某个目录已含清单声明的全部文件，就把这些文件搬进 `models/tts/<id>/`（其余权重不动），避免升级后重新下载。
- [x] `ModelDescriptor.Backend`：清单显式声明引擎后端（`indextts` / `voxcpm2-tts` / `qwen3-tts`），不再靠文件名猜测。
- [x] 配音模型下拉与 `--backend` 解析只认已安装条目；模型管理页卸载后下拉同步消失。
- [x] `atempo` 不再强制 24 kHz，保留输入采样格式——VoxCPM2 输出 48 kHz，与未变速段拼接时不再报"采样格式不一致"。

### T8 引擎安装与未安装引导（对应未完成清单 T9，已完成）

> 入口已于 2026-11-06 调整：安装 UI 从首选项移到「模型管理 → 本地模型」顶部（缺失才显示，装好即消失），首选项「引擎」页只剩状态与配置。见界面体验清单 U44。

- [x] `IsTtsEngineMissing` 只判断「未安装且无安装任务在跑」，不再要求存在可下载构建——没有下载源时也能看到提示条。
- [x] 无下载源时提示条文案改为「应放置的目录 + 放完点重新检测」（`Pref.Tts.EngineBannerManual`，参数为实际目录）；按钮从「下载引擎」切换为「打开目录」。
- [x] 底部状态行拆成两个入口：`ShowTtsEngineDownload`（有下载源才出现「下载引擎」）/ `ShowTtsEngineManual`（「打开目录」+「重新检测」）；「重新检测」走 `RefreshTtsEngineInfoAsync`，不必重启应用。
- [x] 固定路径作为设计决定写死在 §3 第 6 条，不再提供自定义路径 / PATH 回退。

### T9 对齐模式降级提示（对应未完成清单 T10，已完成）

- [x] `TtsResult.TempoAvailable` 暴露 ffmpeg 是否可用；`TtsSynthesisService` 在 trace 里另写一条降级警告。
- [x] `RunTtsAsync` 在「选了字幕驱动 / 混合但没有 ffmpeg」时写 `TaskLog.TtsAlignDegraded`（Warn），Toast 换成 `Toast.TtsAlignDegraded`，不再只报「配音完成」。
- [x] 参数面板的「对齐策略」字段常驻一行警告（`Param.AlignModeNoFfmpeg`，`ParamFieldViewModel.Warning`）；ffmpeg 检测结果变化时由 `NotifyFfmpegStatus` 触发重算，切到「音频驱动」后警告自动消失。

### T10 取消中断的运行态验证（对应未完成清单 T11，已完成）

用例位置：`tests/Subline.Tests/TtsSynthesisInterruptionTests.cs`（xUnit + 假宿主 `FakeTtsHost`，不依赖真实引擎）。

| 场景 | 断言 |
|---|---|
| 合成中途取消（第二句合成中取消） | 抛 `OperationCanceledException`；`.tts/<stem>/` 被删除；无 `{stem}.dub.wav` / `.srt`；已写入的临时片段文件不存在 |
| 服务进程中途被杀（宿主抛 IO 异常） | 异常原样冒泡；`.tts/` 清理；无半成品产物 |
| 取消后重跑 | 换健康宿主重跑成功，产出 `{stem}.dub.wav`，临时片段同样清理 |
| 启动前服务已崩溃 | 直接抛 `InvalidOperationException`（「配音服务已退出」），**不再**预先创建 `.tts/` 空目录 |
| 无 ffmpeg + 字幕驱动 | `TempoAvailable=false`、`StretchedCount=0`、`ReflowedCount=N` 且产出 `.dub.srt`（即 T9 的降级信号） |

结论：

- 临时片段统一在 `finally` 中删除；`PrepareDirectory` 已挪到「服务可用性校验之后」，因此启动前失败也不会留下空的 `.tts/<stem>/`。
- `NormalizedAudioCache`（`FileNormalizedAudioCache`）**不在配音链路上**：参考音色由引擎以 `--voice` 直接读取原始文件，`Subline.Ai/Tts` 下无任何引用，取消后不存在该缓存的残留问题。
- 真实引擎下的长句 / 中断手感仍属人工确认项（见 T5 未勾选项）；自动用例覆盖的是服务层的异常传播与文件清理契约。

运行方式：

```powershell
dotnet test tests/Subline.Tests/Subline.Tests.csproj -c Release
```

### T11 多引擎与 Ming 3.0 TTS（已完成）

背景：`audio-cpp/Ming-3.0-TTS-0.5B-GGUF` 只能在 audio.cpp 上跑（crispasr 到 0.8.49 无 `soprano` / `ming3_tts` 后端），原有「单引擎 = crispasr」假设必须解开。

- [x] **引擎抽象**：`EngineSpec`（id / 显示名 / tools 子目录 / 可执行文件名 / 清单资源 / 变体优先级）+ `EngineCatalog`（按引擎提供清单、安装器、定位器）；`CrispAsrManifest/Installer/Locator` 泛化为 `EngineManifest/Installer/Locator`，按 spec 参数化，crispasr 行为不变。
- [x] **audio.cpp 清单**：新增 `engines.audiocpp.json`（v0.9.4，win-x64 vulkan/cpu、linux-x64 vulkan/cpu、osx-arm64/x64 metal，逐条 sha256 + 体积，下载源 `github.com/0xShug0/audio.cpp/releases/download/v{version}/{file}`）；只收录便携构建，CUDA 变体需要额外 cudart 包，暂不随应用安装。
- [x] **模型清单**：`models.json` 增加 `engine` 字段（缺省 crispasr，未知值直接报错），新增 `ming-3.0-tts-0.5b-q8_0`（`engine=audiocpp`、`backend=ming3_tts`、1.62 GB 单文件）。
- [x] **宿主**：新增 `AudioCppTtsHost`（写 server 配置 → 起 `audiocpp_server` → `/health` 就绪 → 逐句 `POST /v1/audio/speech`）+ `TtsHostRouter`（按 `TtsModelInfo.Engine` / `TtsSession.Engine` 分派，切换引擎先停旧服务）。
- [x] **配音参数**：`EnsureAsync` 增加 `language`；`AppSettings.TtsLanguage` + 首选项「配音语言」下拉（仅 audio.cpp 模型可见）；Ming 的参考音频改为可选（空 = 默认音色 / `task=tts`，有 = 克隆 / `task=clon`）。
- [x] **输出格式**：audio.cpp 返回的 WAV 若非 16-bit mono，用 ffmpeg 归一化；44.1 kHz 原始采样率保留，混流与时长对齐按片段实际格式处理。
- [x] **文案**：三语新增 `Pref.Tts.Language*`、`Pref.Tts.EngineMissingNamed`、`Toast.TtsExeMissingNamed`，并把「固定 tools/crispasr」类文案改为按引擎生成。
- [x] **测试**：`tests/Subline.Tests/TtsEngineIntegrationTests.cs`（模型条目 / engine 解析 / 清单完整性 / 变体排序 / 可选音色与语言能力 / 安装根一致性 / 合成便携包可被定位）；`dotnet test` 122 项通过。
- [x] **修复（2026-11-06）**：引擎安装根统一为 `EngineSpec.ResolveToolsRoot`，定位器额外兜底搜索安装目录；此前 audio.cpp 在安装目录没有 `tools/audiocpp` 时被装到用户数据目录，定位器只查安装目录，表现为「下载完成后没有安装步骤、始终显示未安装」。安装失败原因同时写进卡片文案，不再只靠 toast。

未做（明确留口）：

- 语音设计（`task=vdes` + `instruct`）、Ming 的模板结构化控制（ip 模板 / 方言 / 情感）与 bf16 档位未接；当前只暴露「默认音色 + 语言 + 参考音频克隆」。
- audio.cpp 的实际合成未做运行态验证（本机无法下载 1.7 GB 模型与引擎包）；`/health`、配置字段、请求体依据上游 `docs/models/ming3_tts.md`、`app/server/README.md` 与官方 `server-config-examples` 编写。
- 引擎名沿用了 `CrispAsr*` → `Engine*` 的泛化命名，`ICrispAsrTtsHost` 接口名保留（改动面过大，记为后续重命名）。

## 5. 产物与命名

| 产物 | 说明 |
|---|---|
| `{stem}.dub.wav` | 配音音频，mono 16-bit，采样率跟随引擎（crispasr 24 kHz / Ming 44.1 kHz） |
| `{stem}.dub.srt` | 音频驱动 / 混合模式回写时间轴后的字幕 |
| `{stem}.debug.log` | 调试模式下的完整执行日志 |
| `{out}/.tts/` | 逐句中间产物；任务结束（成功 / 取消 / 异常）一律清理，不留空目录 |

## 6. 已知风险

1. CPU 版合成慢（约 5 倍实时），长字幕任务耗时长，需要进度与取消可用（取消后的清理已由 T10 的自动用例覆盖）。
2. 逐条独立合成可能出现音色轻微漂移；若明显，改为按段落合并合成。
3. 水印 / C2PA 会写入音频元数据，部分播放器可能提示 AI 生成；已按需求保留。
4. 参考音频质量直接决定音色，需在 UI 提示 3–10 秒、单人、无背景音乐。
5. 首次启动 server 含模型加载（实测 IndexTTS 26–64 s，VoxCPM2 更大），任务开始会有等待；切换音色会重新加载一次。
6. `--voice-dir` + 请求 `voice` 的 profile 模式实测会生成异常长音频（17 字 → 18 s），已改为启动参数 `--voice`，MUST NOT 回退到 profile 模式。
7. 单条短句合成约 2.9–3.8 s 音频耗时 14–19 s（CPU），长字幕任务需要数分钟到数十分钟。
