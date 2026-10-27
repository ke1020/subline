# Subline 应用设计文档

> 版本：v0.1（设计稿）  
> 技术栈：Avalonia 12 + .NET 10 + C# / MVVM  
> 目标平台：Windows / macOS / Linux 桌面

---

## 1. 产品定位

面向内容创作者的**本地优先**字幕工作台：导入视频 → 提取音频 → ASR 识别 → LLM 纠错/翻译 → TTS 配音 → 合成输出。支持本地模型与远程 API 混用，全流程可人工编辑、可中断恢复、可缓存复用。

**核心设计原则**

1. **一条 Timeline 贯穿始终**，不是五段串行的 Wizard。
2. **所有产物带 hash**，上游变更自动让下游标记 stale。
3. **UI 与计算解耦**，重活跑在 Worker 进程，UI 永不阻塞。
4. **每一步都可人工干预**，LLM 与 TTS 只提供「建议」，用户确认才是终态。

---

## 2. 总体架构

```
┌────────────────────────────────────────────┐
│  Subline.Desktop (Avalonia UI)        │
│  MVVM · CommunityToolkit.Mvvm              │
└───────────────┬────────────────────────────┘
                │ gRPC (本地回环) / Named Pipe
┌───────────────▼────────────────────────────┐
│  Subline.Worker (后台宿主)             │
│  · Pipeline Engine（DAG + 任务队列）         │
│  · FfmpegService / AsrService / LlmService  │
│  · TtsService / RenderService               │
│  · ModelManager（下载/加载/卸载）            │
│  · ArtifactStore（缓存 + hash）              │
└───────────────┬────────────────────────────┘
                │ 子进程 / HTTP
   ┌────────────┼─────────────┬──────────────┐
   ▼            ▼             ▼              ▼
ffmpeg    Python 运行时   本地模型服务     远程 API
(CLI)   (whisper/cosy…)  (Ollama/SD)   (OpenAI/阿里…)
```

**为什么拆 Worker 进程**

- ffmpeg 与 Python 模型崩溃不拖垮 UI；
- 长任务不占 UI 线程，取消/暂停语义清晰；
- 未来可把 Worker 跑在另一台 GPU 机器上（换 gRPC 端点即可）。

**通信协议**：本地 gRPC（`Grpc.Net.Client` + `protobuf`），消息三类：
- `Command`：UI → Worker（StartTask / CancelTask / Retry / UpdateConfig）
- `Event`：Worker → UI（Progress / Log / ArtifactReady / TaskFailed）
- `Query`：UI → Worker（GetModelStatus / ProbeMedia / EstimateCost）

---

## 3. 核心数据模型

所有模型定义在 `Subline.Core` 中，作为 UI 与 Worker 的共享契约。

### 3.1 Project

```csharp
public sealed class Project
{
    public Guid Id { get; init; }
    public string Name { get; set; }
    public string FilePath { get; set; }          // .sfproj (JSON)

    public MediaAsset? Media { get; set; }
    public List<Track> Tracks { get; set; } = new();
    public List<SubtitleItem> Subtitles { get; set; } = new();

    public PipelineConfig Config { get; set; } = new();
    public ArtifactIndex Artifacts { get; set; } = new();

    public DateTimeOffset CreatedAt { get; init; }
    public DateTimeOffset UpdatedAt { get; set; }
}
```

### 3.2 MediaAsset / Track

```csharp
public sealed class MediaAsset
{
    public string Path { get; init; }
    public TimeSpan Duration { get; init; }
    public int Width, Height;
    public double Fps;
    public string VideoCodec, AudioCodec;
    public long FileSize;
    public double AudioSampleRate;
    public int Channels;
    public DateTimeOffset ImportedAt { get; init; }
}

public enum TrackKind { OriginalAudio, SeparatedVocal, SeparatedBgm, Tts, MixedOutput }

public sealed class Track
{
    public Guid Id { get; init; }
    public TrackKind Kind { get; init; }
    public string SourcePath { get; init; }        // 产物 wav 路径
    public double GainDb { get; set; }             // 混音增益
    public bool Muted { get; set; }
}
```

### 3.3 SubtitleItem（带状态机）

```csharp
public enum SubtitleState
{
    Raw,          // ASR 原始输出
    Corrected,    // LLM 纠错/翻译完成
    Confirmed,    // 人工确认（LLM 不得覆盖）
    TtsReady,     // TTS 已生成
    TtsStale      // 文本变更后 TTS 过期
}

public sealed class SubtitleItem
{
    public Guid Id { get; init; }
    public int Index { get; set; }
    public TimeSpan Start { get; set; }            // 毫秒精度整数存储
    public TimeSpan End { get; set; }

    public string RawText { get; set; }            // 不可变，留痕
    public string Text { get; set; }               // 当前生效文本
    public string? Translation { get; set; }
    public string? Speaker { get; set; }

    public string Locale { get; init; }            // zh-CN / en-US …
    public SubtitleState State { get; set; }
    public bool IsConfirmed { get; set; }
    public string TextHash { get; set; }           // 用于 TTS 缓存失效
}
```

**要点**：`RawText` 永不覆盖，任何编辑都写 `Text`，便于「对比原文」和回滚。

### 3.4 PipelineConfig

```csharp
public sealed class PipelineConfig
{
    public AudioExtractConfig Audio { get; set; } = new();
    public AsrConfig Asr { get; set; } = new();
    public LlmConfig Llm { get; set; } = new();
    public TtsConfig Tts { get; set; } = new();
    public RenderConfig Render { get; set; } = new();
    public SeparationConfig Separation { get; set; } = new();
}
```

每种 Config 都带 `ModelId` + 参数字典，序列化为 JSON 后参与 hash。

### 3.5 ArtifactIndex（缓存与失效）

```csharp
public sealed class Artifact
{
    public Guid Id { get; init; }
    public ArtifactKind Kind { get; init; }        // ExtractedAudio / AsrSrt / CorrectedSrt / TtsWav / FinalMp4
    public string OutputPath { get; init; }
    public string InputHash { get; init; }         // 上游输入 + 配置的 SHA256
    public string ProducerVersion { get; init; }   // 模型版本 + 参数字符串
    public DateTimeOffset CreatedAt { get; init; }
}

public sealed class ArtifactIndex
{
    private readonly Dictionary<Guid, Artifact> _map = new();

    public bool IsStale(Artifact a, string currentInputHash)
        => a.InputHash != currentInputHash;

    public Artifact? TryGet(ArtifactKind kind) => ...;
}
```

**失效传播规则**

| 变更 | 失效的下游 |
|---|---|
| Media 替换 | 全部 |
| AudioExtractConfig 变更 | Asr / Llm / Tts / Render |
| Subtitle.Text 变更 | 该条 Tts、以及 Render |
| TtsConfig 变更 | 全部 Tts、Render |
| RenderConfig 变更 | 仅 Render |

UI 上用**黄色「过期」标记**提示，而非静默重跑。

---

## 4. 管线引擎

### 4.1 DAG 定义

```
Import
  └─► ExtractAudio
        ├─► SeparateVocal ──► (vocal.wav, bgm.wav)
        └─► AsrChunked
              └─► MergeChunks
                    └─► NormalizeSubtitles（断句）
                          ├─► LlmCorrect ──► 人工确认
                          └─► LlmTranslate ──► 人工确认
                                └─► TtsSynthesize
                                      └─► AlignTimeline（时间轴重建）
                                            └─► MixAudio
                                                  └─► RenderVideo
```

每个节点是一个 `IPipelineNode`，声明 `Inputs / Outputs / CanRun(state)`。

```csharp
public interface IPipelineNode
{
    string Id { get; }
    IReadOnlyList<string> DependsOn { get; }
    Task<NodeResult> ExecuteAsync(PipelineContext ctx, CancellationToken ct);
    string ComputeInputHash(PipelineContext ctx);
}
```

### 4.2 任务队列与状态机

```csharp
public enum TaskState { Pending, Running, Succeeded, Failed, Cancelled, Stale }
```

**实现要点**

- `System.Threading.Channels.Channel<PipelineTask>` 作为队列；
- `BackgroundService` 消费队列，按 `MaxConcurrency` 控制（GPU 任务串行，API 任务可并发）；
- 每个 Task 有 `ParentId`，失败可**单条重试**而不重跑整批；
- 状态落盘到 `project.tasks.jsonl`，崩溃后重启可恢复 `Pending` 与 `Running`（Running 转为 Pending）。

### 4.3 分块识别

```csharp
public sealed class ChunkedAsrNode : IPipelineNode
{
    public async Task<NodeResult> ExecuteAsync(PipelineContext ctx, CancellationToken ct)
    {
        var chunks = VadSplitter.Split(ctx.Audio, maxLenSec: 120, minSilenceMs: 300);

        // 并行识别，按全局时间偏移合并
        var results = await Parallel.ForEachAsync(
            chunks,
            new ParallelOptions { MaxDegreeOfParallelism = ctx.Config.Asr.Concurrency },
            async (chunk, _) => await _asr.RecognizeAsync(chunk, ct));

        var merged = ChunkMerger.MergeWithOverlap(results, overlapMs: 500);
        return NodeResult.Ok(merged);
    }
}
```

**边界处理**：相邻 chunk 保留 500ms overlap，合并时用「最长公共子串对齐」拼句，避免半句话。

---

## 5. 关键难点设计

### 5.1 时间轴重建（TTS 对齐）

TTS 输出时长 ≠ 字幕区间，必须显式处理。三种策略：

| 策略 | 做法 | 适用 |
|---|---|---|
| **字幕驱动** | 对 TTS 音频做 `atempo`（0.7–1.3）或 `rubberband` 变速，必要时静音补足 | 希望画面节奏不变 |
| **音频驱动** | 以 TTS 实际时长回写 `SubtitleItem.Start/End` | 更自然，允许字幕移动 |
| **混合** | 先音频驱动，再对超短条目做微调，限制漂移 ≤ 15% | 默认 |

```csharp
public interface ITimeAligner
{
    Task<AlignResult> AlignAsync(
        IReadOnlyList<SubtitleItem> subs,
        IReadOnlyList<TtsSegment> segs,
        AlignPolicy policy,
        CancellationToken ct);
}
```

对齐结果在 UI 上以波形叠层展示，允许用户拖拽微调。

### 5.2 人声分离与混音

- 节点 `SeparateVocal`（可选）：调用 Demucs / UVR5（Python 子进程）输出 `vocal.wav` + `bgm.wav`；
- 混音规则：
  - **有配音**：`TTS (0 dB) + BGM (-6 ~ -20 dB)`，原人声丢弃；
  - **无配音**：`原声 + TTS（可选双语）`；
  - 混音在 `MixAudio` 节点用 ffmpeg `amix` + `volume` 完成，产物 `mixed.wav`。

### 5.3 渲染

```csharp
public sealed record RenderConfig(
    string Container,          // mp4 / mkv
    string VideoCodec,         // h264_nvenc / hevc_qsv / libx264
    SubtitleMode SubtitleMode, // BurnIn / SoftSub / External
    string AssStyle,           // ASS Style 行
    int CqValue = 23);

// 生成命令
// ffmpeg -i video.mp4 -i mixed.wav -i final.ass
//   -map 0:v -map 1:a -map 2:s -c:v h264_nvenc -cq 23
//   -c:a aac -b:a 192k -c:s mov_text -movflags +faststart out.mp4
```

**优化**：
- 默认选硬件编码器（探测 `nvenc/qsv/amf`）；
- 生成前提供「**30 秒片段快速预览**」；
- 4K 合成期间显示 `ffmpeg` 的 `-progress` 解析进度。

### 5.4 ASS 样式

提供 `AssStyleEditor` 控件（WYSIWYG，Avalonia `DrawingContext` 渲染预览）：

- 字段：FontName / FontSize / PrimaryColour / Outline / Shadow / MarginV / Alignment / PlayResX/Y；
- **字体嵌入**：拷入 `fonts/` 目录，ASS 头部 `[Fonts]` 段 + `Attachment`；
- PlayResX/Y 自动取视频分辨率。

### 5.5 断句规则

```csharp
public sealed record SegmentationRule(
    int MaxCharsPerLine = 22,      // 中文
    int MaxCharsPerLineEn = 42,
    TimeSpan MinDuration = TimeSpan.FromSeconds(1),
    TimeSpan MaxDuration = TimeSpan.FromSeconds(7),
    bool BreakOnPunctuation = true,
    bool AvoidOrphanLine = true);
```

单独节点 `NormalizeSubtitles`，UI 侧提供「断句参数」面板 + 结果实时预览。

---

## 6. 界面设计

### 6.1 整体布局

```
┌──────────────────────────────────────────────────────┐
│ TitleBar: Logo | 项目名 | 自动保存 | 全局设置          │
├────────┬─────────────────────────────────────────────┤
│        │  Timeline Editor（核心）                     │
│  导航  │  ┌──────────┬──────────────────────────────┐ │
│        │  │ 视频预览  │  波形 + 字幕块时间轴          │ │
│ 导入   │  └──────────┴──────────────────────────────┘ │
│ 识别   ├─────────────────────────────────────────────┤
│ 纠错   │  属性面板（右） | 字幕列表（左）              │
│ 配音   │                                             │
│ 合成   │                                             │
│        │                                             │
├────────┴─────────────────────────────────────────────┤
│ StatusBar: 当前任务 · 分块进度 · GPU 显存 · ETA       │
└──────────────────────────────────────────────────────┘
```

**关键改动**（相对原型）：

1. 顶部固定一个 **Timeline Editor**，所有步骤共享，而不是每个步骤一个独立面板；
2. 步骤导航变成「**面板切换**」而非「流程跳转」，任何时候都能看到时间轴；
3. 右侧属性面板随当前上下文（选中字幕 / 当前步骤配置）切换。

### 6.2 Timeline Editor 控件

| 区域 | 功能 |
|---|---|
| 视频预览 | `LibVLCSharp` 或 `FFmpeg.AutoGen` 解码，帧步进 |
| 波形 | 预生成 `peaks.json`（min/max 分段），Avalonia 自绘，支持缩放 |
| 字幕轨道 | 每条字幕一个块，可拖拽端点改时间、拖拽体改整体位移 |
| 播放头 | 点击定位，空格播放/暂停，`[` `]` 微调 |
| 快捷键 | `J/K/L` 变速，`Ctrl+Enter` 确认条目，`Delete` 合并/删除 |

### 6.3 字幕列表（可编辑）

- 双击进编辑态，`Esc` 取消，`Ctrl+Enter` 确认；
- 支持多选（Shift/Ctrl）、批量应用 LLM 纠错、批量 TTS；
- 每行右侧显示状态徽标：`Raw / Corrected / Confirmed / TtsStale`；
- 「对比视图」切换：原文 | 修正 | 译文 三栏。

### 6.4 步骤面板重排

| 步骤 | 内容 |
|---|---|
| **1 导入** | 拖放 / 媒体信息 / 音频提取参数 / **人声分离选项** |
| **2 识别** | 模型选择（本地/远程）/ 分块策略 / 断句规则 / 结果即时入字幕列表 |
| **3 纠错** | LLM 选择 / 模式（纠错/翻译）/ 对比视图 / **逐条确认** |
| **4 配音** | TTS 引擎 / 音色 / 对齐策略 / 逐条试听 / 批量生成 |
| **5 合成** | 渲染配置 / ASS 样式 / 快速预览 / 输出路径 / 任务摘要 |

### 6.5 模型管理页

侧栏「模型管理」分组下的独立页面（本地模型 / 远程 API / 系统提示词三个一级入口，不再用弹窗/独立窗口），标题栏主副标题由主窗口统一显示；添加平台与添加提示词走独立小窗口：

- 模型列表（名称 / 大小 / 状态 / 显存占用）；
- 下载（带进度、断点续传）；
- 加载 / 卸载 / 切换设备（GPU 0 / GPU 1 / CPU）；
- 远程 API：Key 管理（DPAPI / KeyChain 加密存储）、余额估算、连通性测试。

### 6.6 任务与日志

- 底部抽屉：任务队列（按 Project 分组，可展开到子任务）；
- 失败项显示错误摘要 + 「重试 / 跳过 / 查看日志」；
- 日志分级（Info / Warn / Error），导出为 zip。

---

## 7. 关键交互规则

### 7.1 步骤可达性

```
步骤可用条件：
1 导入：始终可用
2 识别：Media != null && ExtractedAudio 存在
3 纠错：Subtitles.Count > 0
4 配音：存在 Confirmed 字幕
5 合成：存在 Tts 轨道 或 无配音模式
```

不满足条件的步骤按钮置灰，hover 显示原因（如「请先完成音频提取」）。

### 7.2 人工确认优先级

- LLM 纠错批量执行时，**跳过 `IsConfirmed == true`** 的条目；
- 用户点「确认」后，后续任何批量纠错都不覆盖；
- 「解除确认」后才能被再次自动处理。

### 7.3 Stale 提示

- 字幕列表行级黄色圆点；
- 时间轴块描边变黄；
- 状态栏汇总「12 条待重新生成」；
- 「合成」按钮点击前弹确认：「有 12 条 TTS 已过期，是否继续？」（可勾选「自动重跑过期项」）。

---

## 8. 工程实现细节

### 8.1 项目结构

```
Subline.sln
├─ Subline.Core            // 数据模型、配置、哈希、共享契约
├─ Subline.Protocol        // protobuf 定义 + 生成的客户端
├─ Subline.Worker          // 后台宿主
│  ├─ Pipeline/                 // 节点实现
│  ├─ Services/                 // Ffmpeg/Asr/Llm/Tts/Render
│  ├─ ModelManager/
│  └─ ArtifactStore/
├─ Subline.Desktop         // Avalonia UI
│  ├─ Views/
│  ├─ ViewModels/
│  ├─ Controls/                 // TimelineEditor, WaveformView, AssStyleEditor
│  └─ Services/                 // WorkerClient, DialogService
└─ Subline.Tests           // 单测 + 集成测（假 ffmpeg）
```

### 8.2 技术选型

| 能力 | 选型 |
|---|---|
| MVVM | `CommunityToolkit.Mvvm`（Source Generator） |
| 通信 | `Grpc.Net.Client` + `protobuf-net` |
| 视频解码预览 | `FFmpeg.AutoGen` 或 `LibVLCSharp` |
| 波形 | 预生成峰值 + `DrawingContext` 自绘 |
| 日志 | `Serilog`（文件 + UI Sink） |
| 配置存储 | `System.Text.Json`（Project 文件）|
| 密钥 | Windows `DPAPI` / macOS `Keychain` |
| 单测 | `xunit` + `FluentAssertions` + `NSubstitute` |

### 8.3 线程与取消

- UI 线程绝不阻塞：所有 IO 走 `Task.Run` 或 Worker；
- 每个 Task 携带 `CancellationToken`，取消时连带杀掉子进程；
- ffmpeg 子进程用 `Process.Kill(entireProcessTree: true)`；
- 临时文件挂在 `TempDir`，项目关闭 / 取消时清理。

### 8.4 缓存

```
%LocalAppData%/Subline/artifacts/{sha256}/audio.wav
                                    /{sha256}/asr.srt
                                    /{sha256}/tts/{subId}.wav
```

命中条件：`InputHash` 相同且 `ProducerVersion` 相同。

---

## 9. 错误处理

| 场景 | 处理 |
|---|---|
| ffmpeg 不存在 / 版本过低 | 启动时检测，引导下载 |
| 模型 OOM | 捕获 → 提示「降低 batch size / 切换 CPU / 换小模型」 |
| API 限流 / 余额不足 | 指数退避重试 3 次 → 标记失败 + 提示 |
| 单条 TTS 失败 | 标记该条 `Failed`，不影响其他条目 |
| 合成失败 | 保留中间产物，允许只重跑合成 |
| 崩溃恢复 | 启动扫描 `tasks.jsonl`，`Running` 转 `Pending` |
| 磁盘空间不足 | 开始大任务前预检剩余空间，估算需求 |

---

## 10. 里程碑规划

| 阶段 | 内容 | 产出 |
|---|---|---|
| **M0 骨架** | Core 数据模型、Project 文件、Worker 通信、空壳 UI | 可保存/加载项目 |
| **M1 识别链路** | 音频提取 + Whisper 本地 + SRT 输出 + 字幕列表 | 端到端出 SRT |
| **M2 时间轴** | Timeline Editor、波形、视频预览、人工编辑 | 可手动校对 |
| **M3 纠错与 TTS** | LLM 纠错（本地/远程）、CosyVoice TTS、对比视图 | 可出配音 |
| **M4 合成与对齐** | 时间轴重建、混音、ffmpeg 渲染、ASS 样式 | 出成片 |
| **M5 健壮性** | 任务队列、重试、缓存、模型管理、崩溃恢复 | 可长期使用 |
| **M6 增强** | 人声分离、批量处理、预设、多语言 | v1.0 |

---

## 11. 待决问题

1. **Python 依赖策略**：内置嵌入式 Python 还是要求用户自装？建议内置（`pythonnet` 或独立 runtime 目录），降低门槛。
2. **模型分发**：HuggingFace 直连 vs 国内镜像？建议可配置镜像源。
3. **许可**：ffmpeg（LGPL/GPL）、Demucs（MIT）、Whisper（MIT）——需在关于页列出。
4. **移动端**：不在范围内，但 Core 层保持无 UI 依赖，便于未来复用。

---

**一句话总结**：把原型从「五步向导」重构为「**共享 Timeline + DAG 管线 + 带 hash 的产物图**」，UI 只做视图与编辑，所有计算与状态由 Worker 承载。这样 P0 的三大断点（人工编辑、TTS 对齐、任务恢复）都能在同一套架构里解决。