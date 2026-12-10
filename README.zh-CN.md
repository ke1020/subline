# Subline · 字幕线

[![License: Apache-2.0](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](LICENSE)
[![Release](https://img.shields.io/github/v/release/ke1020/subline)](https://github.com/ke1020/subline/releases)

> [English](README.md) | 简体中文

本地离线的批量字幕工具：把视频 / 音频 / 字幕拖进来，一次配置好参数，依次完成**语音转写、LLM 字幕翻译、AI 配音、字幕烧录、转码与音视频合并**，全程串行排队，结果按任务落到独立目录。

- **版本**：0.1.0（唯一来源 `src/Subline.App/Subline.App.csproj` 的 `<Version>`）
- **技术栈**：.NET 10 · Avalonia 12 · CommunityToolkit.Mvvm · ffmpeg · crispasr / audio.cpp
- **形态**：Windows 桌面应用（托盘常驻）+ 命令行工具 `subline`；macOS / Linux 可构建运行，部分能力降级（见 [平台支持](#11-平台支持)）
- **发行版本**：**中国版** / **国际版**（构建时通过 `-p:SublineEdition` 选择，见 [2.4](#24-中国版与国际版)）

> 本 README 描述的是当前代码行为，与实现冲突时以代码为准；未完成的功能点集中记录在 [`docs/features/未完成功能清单.md`](docs/features/未完成功能清单.md)。

---

## 目录

- [1. 功能一览](#1-功能一览)
- [2. 快速开始](#2-快速开始)
- [3. 界面与工作流](#3-界面与工作流)
- [4. 支持的格式](#4-支持的格式)
- [5. 转写（ASR）](#5-转写asr)
- [6. 字幕翻译（LLM）](#6-字幕翻译llm)
- [7. 配音（TTS）](#7-配音tts)
- [8. 媒体处理与合并](#8-媒体处理与合并)
- [9. 数据与配置位置](#9-数据与配置位置)
- [10. 命令行 `subline`](#10-命令行-subline)
- [11. 平台支持](#11-平台支持)
- [12. 开发：构建、测试、发布](#12-开发构建测试发布)
- [13. 已知限制](#13-已知限制)
- [14. 文档索引](#14-文档索引)

---

## 1. 功能一览

| 能力 | 说明 |
|---|---|
| **批量转写** | 本地 crispasr 引擎识别音频，输出 SRT / ASS / VTT 与同名 `.txt`；可选断行、标点恢复、语音增强（降噪） |
| **字幕编辑** | 独立编辑器窗口：时间轴、分句列表、逐句对齐试听（**仅音频播放**，暂无视频画面预览） |
| **LLM 字幕翻译** | 本机 llama.cpp 按批提交；只发 user 消息，整批行数不齐时自动二分重试 |
| **AI 配音** | 逐句合成 → 按语速/时长对齐回写时间轴，产出 `{名}.dub.wav`（及需要时 `{名}.dub.srt`） |
| **转码** | 21 种视频编码（NVENC / QSV / AMF / VideoToolbox / VAAPI 的 H.264+HEVC、软件 H.264/HEVC、VP9、AV1、MPEG-4、ProRes、DNxHR、FFV1），容器与编码自动收敛 |
| **字幕轨处理** | 复制 / 内嵌（软字幕）/ 烧录（硬字幕）/ 移除；样式与首选项「字幕」页共用 |
| **音视频合并** | 多文件拼接，音轨保留/替换/混合、字幕内嵌或烧录、Logo 与文字水印（九宫格定位） |
| **任务队列** | 串行执行、暂停/继续、单条取消、失败重试、拖拽排序、逐条任务日志 |
| **能力探测** | ffmpeg / crispasr 引擎 / 模型 / GPU / 硬件编码器实测状态，状态栏常驻显示 |

---

## 2. 快速开始

### 2.1 环境要求

| 依赖 | 要求 | 说明 |
|---|---|---|
| .NET SDK | **10.0.100**（`global.json` 固定，`rollForward: latestFeature`） | 构建与运行必需 |
| ffmpeg / ffprobe | 任意较新版本 | **必须外部提供**，不随应用打包；查找顺序见 [8.1](#81-ffmpeg-定位) |
| crispasr 引擎 | 由应用下载或手动放置 | 转写通用引擎，也覆盖多数配音模型 |
| audio.cpp 引擎 | 由应用下载或手动放置 | 仅配音，目前用于 Ming 3.0 TTS；按模型的 `engine` 字段按需安装 |
| ASR / TTS 模型 | 应用内下载 | 见 [模型页](#31-主窗口) 与 [9. 数据与配置位置](#9-数据与配置位置) |
| 字体 | 系统可用的中文字体 | 文字水印找不到字体时会以 `WatermarkFontUnavailable` 失败 |
| 音频后端 | Windows（WASAPI） | macOS / Linux 无音频播放能力，只做批处理 |

### 2.2 构建与运行

```bash
dotnet build Subline.sln                 # 构建全部项目
dotnet run --project src/Subline.App     # 启动桌面端
dotnet test  Subline.sln                 # 运行单元测试
```

启动后首次需要完成三件事：**放好 ffmpeg** → **装好 crispasr 引擎** → **下载至少一个 ASR 模型**。三者状态都会在首选项「引擎」页与主窗口状态栏给出提示，缺什么点什么即可。若要用 Ming 3.0 配音，再按提示补装 audio.cpp 引擎（同样在引擎页一键下载）。

### 2.3 引擎与模型的两种获取方式

| 方式 | 操作 |
|---|---|
| 应用内下载（推荐） | 模型页 → 本地模型 → 顶部「引擎未安装」卡片（缺哪个装哪个，装完卡片自动消失）→ 选择模型下载（HuggingFace / hf-mirror 双源，先探延迟自动选快的，再按体积分片并行、断点续传）。引擎安装入口只在这里，首选项 → 引擎 只显示引擎状态 |
| 手动放置 | 引擎放到 `tools/<引擎>/<rid>/<variant>/`（crispasr 放 `crispasr[.exe]`，audio.cpp 放 `audiocpp_server[.exe]` 及其同目录运行库；或放到 `<用户数据>/tools/...`），模型放到模型根目录下的 `<id>/`，然后在「模型管理 → 本地模型」顶部的引擎卡片里点「重新检测」 |

发布包里引擎通常已内置到 `tools/crispasr/<rid>/`（见 [发布脚本](#123-发布)）。

### 2.4 中国版与国际版

应用提供**中国版**与**国际版**两个发行版本，共用同一套代码与界面，仅在默认界面语言、外部链接与捐助入口上不同。版本在构建时通过 MSBuild 属性 `SublineEdition` 选择：

```bash
dotnet build Subline.sln -p:SublineEdition=cn     # 中国版
dotnet build Subline.sln                          # 国际版（默认）
```

| 版本 | 参数 | 默认界面语言 | 外部链接与更新源 | 捐助入口 |
|---|---|---|---|---|
| **中国版** | `SublineEdition=cn` | 简体中文 | xkapps.cn；安装包与模型 / 运行时离线包经夸克、百度网盘分发；应用内下载默认走 `gh-proxy.org` 加速 | 支付宝 / 微信二维码 |
| **国际版** | `SublineEdition=intl`（默认） | 英文 | xkapp.dev；安装包与模型 / 运行时经 GitHub Releases 分发 | Ko-fi |

两个版本由随包配置 `subline.cn.json` / `subline.intl.json` 区分：构建只会把对应版本的一份配置复制到输出目录，**请勿把两份配置混放或改名**。在线安装 / 下载总开关与镜像前缀由配置里的 `features` / `downloads` 控制。用户仍可在首选项切换界面语言，版本只决定默认值。

中国版安装包与模型 / 运行时离线包通过官网下载页（`xkapps.cn/apps/subline/download`）提供的夸克网盘、百度网盘链接分发；国际版通过 GitHub Releases 分发。CI 的 GitHub Release 仍同时保留两版安装包，便于留档与海外用户直接下载。

> 文档、界面与发布产物统一使用「**中国版**」「**国际版**」两个称呼，不使用其它叫法。完整差异与选择建议见 [docs/editions.md](docs/editions.md)。

---

## 3. 界面与工作流

### 3.1 主窗口

左侧栏是唯一导航入口：

| 区域 | 内容 |
|---|---|
| **文件分类** | 全部 / 视频 / 音频 / 字幕（`Ctrl+D1`~`Ctrl+D4`） |
| **工具** | 音视频合并（`Ctrl+D5`） |
| **模型** | 本地模型与引擎（`Ctrl+D6`） |
| **底部** | 首选项（`Ctrl+,`） |

主区随选择切换：文件列表 → 参数面板 → 队列；合并页与模型页是同级页面。状态栏常驻显示任务进度、**配音服务状态**（状态灯 + 文案 + 一键启停图标）、ffmpeg 状态与显卡型号，窄窗口时后三者折到第二行。

首选项分 6 页：**通用**（语言、默认输出目录）、**水印**（Logo / 文字、位置与边距）、**字幕**（字体、字号、描边、对齐）、**引擎**（ASR / TTS 引擎与模型、常驻服务）、**高级**（ffmpeg 路径、代理、调试模式）、**关于**（版本、更新检查、诊断）。

关闭窗口默认收进托盘，只有托盘菜单的「退出」会真正结束进程（Windows）。应用是**单实例**的：重复启动不会开第二个进程，而是把已有窗口从托盘 / 最小化状态叫回前台。

### 3.2 参数节与执行顺序

文件按类型挂载不同的参数节，勾选即参与批处理，执行顺序固定：

| 文件类型 | 执行链路 |
|---|---|
| 视频 | `extractAudio` 抽取音频 → `asr` 转写 → `transcode` 转码 → `extractSegments` 分段 |
| 音频 | `asr` 转写 → `transcode` 转码 → `extractSegments` 分段 |
| 字幕 | `translate` 字幕翻译 → `tts` 配音 |

文件按类型（视频 / 音频 / 字幕）分组，每组共享同类型参数；未勾选任何操作的任务会被拦下并提示，不会出现"假进度"。跨会话记住的是通用设置（输出目录、字幕样式、水印、TTS 模型与音色、设备等），单次批处理参数不落盘。

### 3.3 输出命名

| 任务 | 产物 |
|---|---|
| 抽取音频 | `{名}.{wav\|flac\|mp3\|m4a\|aiff}` |
| 转码 | `{名}_transcode.{ext}` |
| 分段 | `{名}_part{N}.{ext}` |
| 合并 | `{名}_merge.{ext}` |
| 转写 | `{名}.srt` / `.ass` / `.vtt` + `{名}.txt` |
| 配音 | `{名}.dub.wav`，回写时间轴时另有 `{名}.dub.srt` |
| 单个任务目录 | `{输出根}/{源文件主名}/`（非法字符替换为 `_`，去首尾空格与 `.`，最长 96 字符，空则用 `task`） |

### 3.4 队列

- **串行**：同一时刻只跑一条任务，上一条结束后才取下一条 `Pending`
- **暂停 / 继续**：取消正在跑的任务并停止取新任务；「取消当前任务」只停当前这条，队列自动继续
- **失败重试**：`Failed` / `Cancelled` 条目可一键重排到队首并重置步骤
- **失败分类**：`HardwareEncoderUnavailable`（指定硬件编码但本机不支持）、`WatermarkFontUnavailable`（找不到水印字体）；其余失败保留 ffmpeg 输出尾部作为日志

### 3.5 快捷键

| 快捷键 | 动作 |
|---|---|
| `Ctrl+O` | 添加文件 |
| `Ctrl+Enter` | 主操作（入队 / 开始） |
| `Ctrl+,` | 首选项 |
| `Ctrl+Q` | 退出 |
| `Delete` | 移除所选 |
| `Ctrl+A` | 全选 |
| `Ctrl+D1`~`Ctrl+D4` | 文件分类筛选 |
| `Ctrl+D5` / `Ctrl+D6` | 合并页 / 模型页 |
| `Esc` | 关闭浮层 |
| `F1` | 快捷键说明 |

---

## 4. 支持的格式

| 类别 | 扩展名 |
|---|---|
| 视频 | `.mp4` `.mkv` `.mov` `.avi` `.webm` `.m4v` `.ts` `.flv` `.wmv` |
| 音频 | `.wav` `.mp3` `.m4a` `.flac` `.aac` `.ogg` `.opus` `.wma` |
| 字幕读取 | `.srt` `.ass` `.ssa`（`.vtt` 可作为烧录/内嵌输入，编辑器内不可解析） |
| 字幕写出 | `.srt` `.ass` `.vtt` |
| 水印 Logo | `.png` `.jpg` `.jpeg` `.webp` `.bmp` |

字幕文件名自动探测顺序：`.ass` → `.srt` → `.ssa` → `.vtt`（转码/合并的「内嵌 / 烧录」在留空时使用同目录同名字幕，找不到则降级为复制，不会让整批失败）。

---

## 5. 转写（ASR）

### 5.1 流程

1. 用 ffmpeg 把任意音轨规整为 **16 kHz 单声道 WAV**（可选先过语音增强 `gtcrn-simple` 降噪）
2. 调用一次 crispasr 进程完成整段识别（`--flush-after 1`、`-pp`、可选 `--vad`；CPU 时 `--no-gpu`，指定显卡时用设备序号）
3. 标点与断行后写盘：进度 0–30% 音频规整、30–90% 识别、90–100% 后处理

标点来源优先级：模型自带标点（`Native`）→ 离线标点模型（`External`，65 MB，中英）→ 都没有则保持原样。

### 5.2 内置模型

| 模型 ID | 类型 | 体积 | 语言 |
|---|---|---|---|
| `qwen3-asr-0.6b-q4_k` | ASR（默认） | 631 MB | zh / en / ja / ko / de / fr / ru / pt / es / it |
| `qwen3-asr-1.7b-q4_k` | ASR（更准） | 1.49 GB | 同上 |
| `parakeet-tdt-0.6b-v2-q4_k` | ASR | 397 MB | 仅 en |
| `parakeet-tdt-0.6b-v3-q4_k` | ASR | 418 MB | 多语 |
| `sensevoice-small-q4_k` | ASR（快） | 136 MB | zh / en / ja / ko / yue |
| `cohere-transcribe-q4_k` | ASR | 1.29 GB | 多语 |
| `qwen3-forced-aligner-0.6b-q4_k` | 强制对齐（辅助） | 529 MB | 不单独识别，用于对齐 |
| `sherpa-onnx-punct-…-int8` | 标点 | 65 MB | zh / en |
| `gtcrn-simple` | 语音增强 | 0.5 MB | 通用降噪 |

模型清单内嵌在 `src/Subline.Ai/Models/models.json`，默认从 HuggingFace 与 hf-mirror 双源下载（`.part` 断点续传）；可用 `<用户数据>/models.json` 覆盖清单（自建镜像 / 自定义模型）。

### 5.3 设备选择

推理设备取值 `auto` / `cpu` / `gpuN`：GPU 列表由 `crispasr --diagnostics` 实测枚举；引擎变体（`cuda13` / `cuda126` / `cuda` / `vulkan` / `hip` / `avx512` / `cpu` / `cpu-legacy`）按硬件打分排序，也可在引擎页手动指定。

---

## 6. 字幕翻译（LLM）

- **用途**：把字幕逐行翻译为目标语言（`translate`）
- **模型**：只用本机 llama.cpp 模型（在「模型管理 → 本地模型」下载或导入），由 `LlmClientRouter` 以 `local:<模型 id>` 前缀分派到常驻的 `llama-server`；不发任何远程请求
- **参数**（`LlmOptions`）：`Temperature=0.2`，上下文 16k
- **提示词**：参数面板里可手动填写「翻译提示词」（主题 / 人物关系 / 专有名词的固定译法 / 语气），随每条字幕一起发送；留空则只发目标语言，不做自动总结
- **请求**：**逐条**提交，每条只发 user 消息（提示词 + 目标语言 + 原文），不传 system 提示词，交给模型自带的对话模板

---

## 7. 配音（TTS）

配音以**常驻 HTTP 服务**提供，而不是每次起进程。用哪个引擎由配音模型的 `engine` 字段决定：

```
# crispasr（IndexTTS / VoxCPM2 / Qwen3-TTS，一个二进制支持上百种架构）
crispasr --backend <indextts|voxcpm2-tts|qwen3-tts> -m <model.gguf> --voice <音色>
         --server --host 127.0.0.1 --port <随机空闲端口> --threads max(4, CPU/2)
         --i-have-rights --no-spoken-disclaimer --accept-marking-responsibility --no-punctuation

# audio.cpp（Ming 3.0 TTS，模型 + 语言写在 server 配置里，逐句 POST /v1/audio/speech）
audiocpp_server --config %LocalAppData%\Subline\tts\audiocpp-server.json --log --log-file <日志>
```

- **端口**：监听环路，端口由 `TcpListener(:0)` 现取，基址 `http://127.0.0.1:{port}`；就绪超时 300 s
- **会话复用**：可执行文件 / 模型 / 音色 / 参考文本 / 设备任一变化都会触发宿主内部热重启，任务不需要手动"重启服务"
- **启动入口**：状态栏配音服务状态旁的图标按钮（启动 / 重新启动 / 停止，悬停显示动作）；首选项「引擎」页只保留配置与只读状态，引擎安装统一在「模型管理 → 本地模型」顶部
- **引擎切换**：换到另一个引擎的模型时，旧引擎的服务会先停掉再起新的，两个引擎不会同时常驻
- **残留清理**：PID 记录在 `%LocalAppData%\Subline\tts\service.pid`（crispasr）/ `audiocpp.pid`（audio.cpp），内容 `pid|exePath`
- **对齐策略**：`Hybrid`（推荐）/ `Subtitle`（按字幕时间轴压缩或拉伸）/ `Audio`（按音频实际时长回写时间轴）；语速 50%–150%；缺少 ffmpeg 时 `Subtitle` 会降级为 `Audio` 并在日志与提示中说明

### 7.1 模型与音色

| 模型 ID | 引擎 / 后端 | 体积 |
|---|---|---|
| `qwen3-tts-0.6b-base-q8` | crispasr · `qwen3-tts` | 986 MB（+ 12Hz tokenizer 358 MB） |
| `qwen3-tts-0.6b-customvoice-q8` | crispasr · `qwen3-tts` | 968 MB（+ tokenizer） |
| `qwen3-tts-1.7b-base-q8` | crispasr · `qwen3-tts` | 2.07 GB（+ tokenizer） |
| `qwen3-tts-1.7b-customvoice-q8` | crispasr · `qwen3-tts` | 2.04 GB（+ tokenizer） |
| `indextts-1.5-gpt-q8_0` | crispasr · `indextts` | 642 MB（+ bigvgan 268 MB） |
| `voxcpm2-q8_0` | crispasr · `voxcpm2-tts` | 2.83 GB |
| `ming-3.0-tts-0.5b-q8_0` | audio.cpp · `ming3_tts` | 1.62 GB（单文件，无 codec） |

- **CustomVoice 内置 9 个音色**：`aiden` `dylan` `eric` `ono_anna` `ryan` `serena` `sohee` `uncle_fu` `vivian`（默认 `ryan`），无需参考音频
- **非 CustomVoice 的 crispasr 后端**：必须提供**参考音频 + 其逐字转写文本**（`--ref-text`），且参考音频必须 **24 kHz**，否则服务拒绝启动
- **Ming 3.0（audio.cpp）**：中英日韩德法西七语、44.1 kHz mono、单 GGUF 自包含；默认音色可直接合成（参考音频可留空，填了就走零样本克隆），首选项可固定「配音语言」，短句/数字建议固定，避免自动判定出错
- 模型目录固定为 `<模型根>/tts/<id>`，只列清单里 `kind=tts` 且已安装的模型

---

## 8. 媒体处理与合并

### 8.1 ffmpeg 定位

按顺序查找，命中即用：

1. 首选项「高级」里的显式路径
2. 环境变量 `SUBLINE_FFMPEG_PATH`
3. `<应用目录>/tools/ffmpeg/ffmpeg[.exe]`
4. `<应用目录>/ffmpeg[.exe]`
5. 系统 `PATH`
6. Windows：`C:\ffmpeg\bin`、`C:\Program Files\ffmpeg\bin`；Unix：`/usr/bin`、`/usr/local/bin`、`/opt/homebrew/bin`

ffprobe 取显式配置值，或与 ffmpeg 同目录。用 `subline probe` 可打印实际命中路径与版本。

### 8.2 编码与容器

- **视频编码**：NVENC / QSV / AMF / VideoToolbox / VAAPI 各自 H.264 + HEVC，加上 H.264/HEVC 软件编码、VP9、AV1、MPEG-4、ProRes 422/422HQ/4444、DNxHR SQ/HQ、FFV1
- **音频编码**：AAC / AC-3 / PCM16 / PCM24 / Opus / MP3 / 复制
- **音频输出**：WAV / FLAC / MP3 / M4A(AAC) / M4A(ALAC) / AIFF
- **容器收敛**：WebM → VP9/AV1、AVI → MPEG-4、MXF → DNxHR、ProRes → MOV、FFV1 → MKV，不支持的组合会被自动纠正而不是报错

### 8.3 字幕轨与样式

- 模式：`copy` 复制 / `embed` 内嵌 / `burn` 烧录 / `remove` 移除；文本字幕轨编码按容器选择（MKV `copy`、WebM `webvtt`、其它 `mov_text`）
- 样式数值以 **1080p 画布**书写（`SubtitleStyle.ReferenceHeight = 1080`）：ASS 直接下发 `PlayResY=1080`；SRT/VTT 烧录会折算到 libass 默认的 288，否则同一样式会放大约 3.75 倍
- `force_style` 字段：字体、字号、主色、描边色、背景色、粗体、`BorderStyle=1`、描边宽、阴影、`MarginV`、对齐方式
- 默认字体按平台：Windows `Microsoft YaHei`、macOS `PingFang SC`、Linux `Noto Sans CJK SC`；默认字号 54、描边 2.5、阴影 1、`MarginV` 48、底部居中

### 8.4 合并

- 音轨：保留 / 替换 / 混合（各自音量、循环补齐）
- 字幕：无 / 内嵌 / 烧录（AVI、MXF 等不支持字幕轨的容器会自动改为烧录或丢弃）
- 水印：Logo 与文字各一组，九宫格定位，边距按画面宽/高百分比换算

---

## 9. 数据与配置位置

配置根目录（`AppPaths.UserDataRoot`，只放设置等小文件）：

| 平台 | 路径 |
|---|---|
| Windows | `%AppData%\Subline` |
| macOS | `~/Library/Application Support/Subline` |
| Linux | `~/.config/Subline` |

数据根目录（`AppPaths.DataRoot`，放模型、输出与用户级组件）：

| 平台 | 路径 |
|---|---|
| Windows | `%LocalAppData%\Subline` |
| macOS | `~/Library/Application Support/Subline` |
| Linux | `~/.local/share/Subline`（遵循 `$XDG_DATA_HOME`） |

模型与输出目录固定，不再提供自定义入口，首选项里只保留「打开目录」。旧版本放在配置目录或安装目录下的 `models` / `output`，启动时会自动迁移到数据根。

| 内容 | 位置 |
|---|---|
| 应用设置 | `<配置根>/settings.json`（JSON Web 命名 + 缩进） |
| 模型 | `<数据根>/models`；下载暂存 `<模型根>/.downloads` |
| 模型清单覆盖 | `<配置根>/models.json` |
| 引擎 | 优先 `<应用目录>/tools/<引擎>`；该目录不可写时（如 Linux 装到 `/opt`）用 `<数据根>/tools/<引擎>`，查找时两个位置都会扫描 |
| 输出 | `<数据根>/output`；每个任务按源文件名建独立子目录 |
| 调试日志 | 开启「调试模式」后每任务写 `{任务输出目录}/{名}.debug.log`；字幕翻译另存 `.llm.txt` |
| 配音服务 PID | `%LocalAppData%\Subline\tts\service.pid`（crispasr）/ `audiocpp.pid`（audio.cpp） |
| audio.cpp server 配置 | `%LocalAppData%\Subline\tts\audiocpp-server.json`（每次启动按当前模型重写，同目录留 `.log`） |

---

## 10. 命令行 `subline`

```bash
# 探测 ffmpeg / ffprobe
subline probe

# 只打印将执行的 ffmpeg 参数（dry-run）
subline plan --kind extract-audio --input in.mp4 --output out.wav

# 真正执行
subline run --kind burn-in --input in.mp4 --output out.mp4 --subtitle sub.ass
```

| 子命令 | 参数 |
|---|---|
| `probe` | 无 |
| `plan` / `run` | `--input`、`--output`（必填）；`--kind remux\|extract-audio\|burn-in`（默认 `extract-audio`）；`--subtitle`（`burn-in` 用）；`--format wav\|flac\|mp3\|aac`（默认 `wav`）；`--sample-rate`（默认 16000）；`--channels`（默认 1） |

CLI 只复用 `Core` / `Media` / `Ai` 三个程序集，不依赖 Avalonia，适合放进脚本或 CI。

---

## 11. 平台支持

| 能力 | Windows | macOS | Linux |
|---|---|---|---|
| 桌面界面 / 批处理 | ✅ | ✅ | ✅ |
| 托盘常驻 | ✅ | ❌（关闭即退出） | ❌（关闭即退出） |
| 编辑器音频播放 | ✅ WASAPI | ❌ | ❌ |
| 硬件编码 | NVENC / QSV / AMF | VideoToolbox | NVENC / VAAPI / QSV |
| GPU 探测 | `nvidia-smi` / `rocm-smi` / WMI | `system_profiler` | `nvidia-smi` / `rocm-smi` |
| 默认字幕字体 | Microsoft YaHei | PingFang SC | Noto Sans CJK SC |
| crispasr 变体 | cuda13 / cuda126 / cuda / vulkan / cpu / cpu-legacy | arm64 / x86_64 | hip / cuda13 / cuda / vulkan / avx512 / cpu / cpu-legacy |
| audio.cpp 变体 | vulkan / cpu | metal | vulkan / cpu |

路径比较按平台语义：Linux 大小写敏感，Windows / macOS 不敏感（`PathComparison`）。常见发行包命名同时兼顾 `win` / `mos` / `linux` 与 `x64` / `arm64`（`ReleaseAssetPicker`）。

---

## 12. 开发：构建、测试、发布

### 12.1 解决方案结构

```
Subline.sln
src/
├── Subline.App/     # Avalonia 桌面外壳（唯一 UI 程序集，输出 Subline.exe）
├── Subline.Core/    # 领域模型、参数模型、选项对象（零 UI、零 IO）
├── Subline.Media/   # ffmpeg 定位、参数构建、进程执行、进度与失败解析
├── Subline.Ai/      # crispasr 引擎/模型/转写/配音、LLM 客户端、字幕翻译与断行
└── Subline.Cli/     # 命令行入口（输出 subline）
tests/
└── Subline.Tests/   # xUnit：平台兼容、分辨率换算、配音中断、水印几何等
docs/                # 设计、功能清单、引擎集成与发布脚本
.ai/                 # 编码规范、提交约定与排障笔记
.tmp/                # 调试/测试临时产物（不入版本库）
```

依赖方向单向：`App → Media / Ai → Core`，`Cli → Media / Ai → Core`；`Media` 与 `Ai` 互不引用。

### 12.2 测试

```bash
dotnet test Subline.sln
```

覆盖：分辨率/画幅换算、`SubtitleStyle` 与 `force_style`、水印几何与边距迁移、视频编码器可用性、配音中断与降级、平台路径比较与发行资产匹配。

### 12.3 发布

#### 本地打包

```powershell
# Windows：便携 zip（默认国际版 / win-x64；内置 SenseVoice / 标点 / GTCRN，不内置引擎）
pwsh scripts/release/release.ps1

# 指定版本与发行版
pwsh scripts/release/release.ps1 -Version 0.2.0 -Edition cn
```

```bash
# Linux：.deb + .rpm（需要 dpkg-deb 与 rpmbuild）
bash scripts/release/release.sh

# 只出 deb；或指定模型目录
bash scripts/release/release.sh --formats deb
bash scripts/release/release.sh --models-dir D:/models
```

| 参数（ps1 / sh） | 默认值 | 说明 |
|---|---|---|
| `-Version` / `--version` | csproj 的 `<Version>` | 发布版本，必须是 `X.Y.Z` |
| `-Edition` / `--edition` | `intl` | `intl` 国际版 / `cn` 中国版 |
| `-Runtime` / `--runtime` | `win-x64` / `linux-x64` | 目标 RID |
| `-ModelsDir` / `--models-dir` | `tools/models` | 内置模型根目录，布局与运行时 `models` 一致 |
| `-OutputRoot` / `--output-root` | `<repo>/artifacts` | 产物目录 |
| `--formats` | `deb,rpm` | Linux 打包格式 |

产物：`artifacts/win/Subline-<version>-<edition>-<rid>.zip`、`artifacts/linux/subline[-cn]_<version>_<arch>.deb`、`artifacts/linux/subline[-cn]-<version>-1.<arch>.rpm`，每个包旁有 `.sha256`。发布包会随附 `LICENSE`、`NOTICE`、`THIRD-PARTY-NOTICES.txt` 与 `licenses/`。

#### 内置模型

发布包只内置三个模型，其它模型与所有引擎都不打包（首次在应用内下载）：

| 模型 | 目标路径（相对 `tools/models`） | 大小 | SHA-256 |
|---|---|---|---|
| SenseVoice Small Q4_K | `asr/sensevoice-small-q4_k/sensevoice-small-q4_k.gguf` | 135,553,632 | `8a41cfd32e6fd8f5ca330e2425e87bfbed128b42779b40dcc5d100040ec63cc9` |
| ct-transformer 标点（int8） | `sherpa-onnx-punct-ct-transformer-zh-en-vocab272727-2024-04-12-int8/model.int8.onnx` | 75,519,198 | `65a3fb9f5ad7bfb96bf69e0dc4481df97f6ee60513c1d94ce981ba6effd524b1` |
| ct-transformer 标点（词表） | 同目录 `tokens.json` | 4,207,480 | `c960ab87bccea4aa15cf49a59f71973c2c330b46668048cd8da253749ec71ee3` |
| GTCRN 语音增强 | `enhance/gtcrn-simple/gtcrn_simple.onnx` | 535,638 | `e77603ac0c23dac3227dd2d7135b3a585cbee2679048aecfa886657d3ae1b534` |

下载地址（标点包解压后只取 `model.int8.onnx` 与 `tokens.json`）：

- SenseVoice：<https://huggingface.co/cstr/sensevoice-small-GGUF/resolve/main/sensevoice-small-q4_k.gguf?download=true>
- 标点：<https://github.com/k2-fsa/sherpa-onnx/releases/download/punctuation-models/sherpa-onnx-punct-ct-transformer-zh-en-vocab272727-2024-04-12-int8.tar.bz2>
- GTCRN：<https://github.com/k2-fsa/sherpa-onnx/releases/download/speech-enhancement-models/gtcrn_simple.onnx>（仓库 `.res/gtcrn_simple.onnx` 已有同文件时打包脚本会自动补齐）

CI 发布会自动下载并校验这些模型；本地打包可手动执行同一脚本：

```bash
python scripts/release/fetch_models.py --dest tools/models
```

脚本会校验大小与 SHA-256，已存在且校验通过的文件直接跳过；GTCRN 也可从仓库 `.res/gtcrn_simple.onnx` 补齐。`tools/models` 体积大且不提交（已在 `.gitignore` 忽略），缺文件时发布脚本会警告并跳过。

内置模型在首次启动时复制到数据目录（Windows `%LocalAppData%\Subline\models`、Linux `~/.local/share/Subline/models`），只补缺失文件、不覆盖用户已有版本，用户删除后不会自动恢复。

Linux 包安装到 `/opt/subline`，不再内置引擎；在应用内安装的引擎与 ffmpeg 会落到用户数据目录 `~/.local/share/Subline/tools`，无需管理员权限。

> 旧的 `docs/crispasr-implementation-order/scripts/publish.{ps1,sh}` 只输出自包含目录、不打安装包；日常发布请用 `scripts/release/`。

#### GitHub 自动发布

推送 `vX.Y.Z` tag（必须与 csproj 的 `<Version>` 一致）触发 `.github/workflows/release.yml`；也可在 Actions 里手动运行并指定版本 / 是否创建 Release。流水线先用 `scripts/release/fetch_models.py` 下载并校验三个内置模型，再同时构建国际版与中国版：Windows 2 个 zip、Linux 2 个 deb + 2 个 rpm，汇总 `SHA256SUMS.txt` 后创建或更新 GitHub Release。

Release 说明由 `scripts/release/release_notes.py` 生成：默认展示英文的版本推荐与 [英文版本区别文档](docs/editions.en.md) 链接，更新日志（`CHANGELOG.en.md` / `CHANGELOG.md` 对应版本段落）与中文说明默认折叠。

```bash
git tag v0.1.0
git push origin v0.1.0
```

---

## 13. 已知限制

| 限制 | 说明 |
|---|---|
| 编辑器无视频画面 | 只播放音轨，视频区为占位；字幕对画面靠听感（`docs/features/未完成功能清单.md` T1） |
| 编辑器无变速 | 速度下拉对音频恒为禁用（T2） |
| 音频播放仅 Windows | NAudio 走 WASAPI，其它平台批处理可用、试听不可用 |
| 托盘仅 Windows | macOS / Linux 关闭窗口即退出 |
| 参考音频必须 24 kHz | crispasr 的非 CustomVoice 配音后端硬性要求，否则服务拒绝启动（Ming 3.0 不受此限） |
| Ming 3.0 仅英文等七语 | 中英日韩德法西，无中文方言/情感模板入口；单内置音色，音色差异靠参考音频或语言选项 |
| audio.cpp 无 CUDA 构建 | 应用只收录 vulkan / metal / cpu 便携包：CUDA 版还需额外的 cudart 包（数百 MB），暂不随应用安装 |
| 「保留 BGM」未实现 | 需人声分离，已明确不做简单 `amix`；参数已从界面移除 |
| 仅英文识别 | `parakeet-tdt-0.6b-v2` 固定 en；多语请选 qwen3-asr / sensevoice / cohere |

---

## 14. 文档索引

| 文档 | 内容 |
|---|---|
| [`docs/features/未完成功能清单.md`](docs/features/未完成功能清单.md) | 功能链路缺口与优先级（P0–P2 / S–L） |
| [`docs/features/界面体验改进清单.md`](docs/features/界面体验改进清单.md) | 交互、反馈、密度、可达性问题（U 系列） |
| [`docs/features/多分辨率多平台修复清单.md`](docs/features/多分辨率多平台修复清单.md) | 画幅/DPI/平台能力修复任务（TASK 系列） |
| [`docs/features/TTS 配音接入任务.md`](docs/features/TTS%20配音接入任务.md) | 配音链路的设计与实现记录 |
| [`docs/designs/Design.md`](docs/designs/Design.md) | 整体设计说明 |
| [`docs/crispasr-implementation-order/README.md`](docs/crispasr-implementation-order/README.md) | crispasr 多平台集成顺序、RID→变体映射、发布与签名 |
| [`docs/最佳实践.md`](docs/最佳实践.md) | Avalonia + .NET 的架构实践 |
| [`.ai/Avalonia12 + .NET10 + MVVM编码规范.md`](.ai/Avalonia12%20+%20.NET10%20+%20MVVM编码规范.md) | 通用编码规范（不可卸载的硬约束） |
| [`AGENTS.md`](AGENTS.md) | 本仓库的 AI 编码约束（含项目特定取值） |
| [`.ai/git-commit-convention.md`](.ai/git-commit-convention.md) | 提交信息约定 |

---

## 15. 许可

本项目以 **Apache License 2.0** 发布，版权归 Subline contributors；完整许可文本见 [`LICENSE`](LICENSE)，归属声明见 [`NOTICE`](NOTICE)。

发布产物随附 `LICENSE`、`NOTICE`、`THIRD-PARTY-NOTICES.txt` 与 `licenses/` 目录（各第三方组件的完整许可文本）。新增或升级依赖、变更随包二进制时，请同步更新 `THIRD-PARTY-NOTICES.txt` 与 `licenses/`。
