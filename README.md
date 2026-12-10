# Subline · Subtitle Line

[![License: Apache-2.0](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](LICENSE)
[![Release](https://img.shields.io/github/v/release/ke1020/subline)](https://github.com/ke1020/subline/releases)

> English | [简体中文](README.zh-CN.md)

An offline, local batch subtitle tool: drop in video / audio / subtitle files, configure the parameters once, and it runs **speech transcription, LLM subtitle translation, AI dubbing, subtitle burn-in, transcoding and audio/video merging** in sequence, all tasks queued serially, with results written to a separate folder per task.

- **Version**: 0.1.0 (single source of truth: `<Version>` in `src/Subline.App/Subline.App.csproj`)
- **Tech stack**: .NET 10 · Avalonia 12 · CommunityToolkit.Mvvm · ffmpeg · crispasr / audio.cpp
- **Form**: Windows desktop app (resident in the tray) + `subline` command-line tool; macOS / Linux can build and run with some capabilities degraded (see [Platform support](#11-platform-support))
- **Editions**: **China Edition** / **International Edition** (selected at build time with `-p:SublineEdition`, see [2.4](#24-china-and-international-editions))

> This README describes the current behavior of the code; where it conflicts with the implementation, the code wins. Unfinished features are tracked in [`docs/features/未完成功能清单.md`](docs/features/未完成功能清单.md).

---

## Table of Contents

- [1. Feature Overview](#1-feature-overview)
- [2. Quick Start](#2-quick-start)
- [3. UI and Workflow](#3-ui-and-workflow)
- [4. Supported Formats](#4-supported-formats)
- [5. Transcription (ASR)](#5-transcription-asr)
- [6. Subtitle Translation (LLM)](#6-subtitle-translation-llm)
- [7. Dubbing (TTS)](#7-dubbing-tts)
- [8. Media Processing and Merging](#8-media-processing-and-merging)
- [9. Data and Configuration Locations](#9-data-and-configuration-locations)
- [10. Command Line `subline`](#10-command-line-subline)
- [11. Platform Support](#11-platform-support)
- [12. Development: Build, Test, Release](#12-development-build-test-release)
- [13. Known Limitations](#13-known-limitations)
- [14. Documentation Index](#14-documentation-index)

---

## 1. Feature Overview

| Capability | Description |
|---|---|
| **Batch transcription** | The local crispasr engine recognizes audio and writes SRT / ASS / VTT plus a matching `.txt`; optional line breaking, punctuation restoration and speech enhancement (denoise) |
| **Subtitle editing** | Standalone editor window: timeline, cue list, per-cue aligned playback (**audio playback only**, no video preview yet) |
| **LLM subtitle translation** | The local llama.cpp is fed batch by batch; only user messages are sent, and any batch whose line count does not come back intact is split in half and retried automatically |
| **AI dubbing** | Sentence-by-sentence synthesis → aligned back into the timeline by speaking rate / duration, producing `{name}.dub.wav` (and `{name}.dub.srt` when needed) |
| **Transcoding** | 21 video codecs (NVENC / QSV / AMF / VideoToolbox / VAAPI H.264+HEVC, software H.264/HEVC, VP9, AV1, MPEG-4, ProRes, DNxHR, FFV1); container and codec converge automatically |
| **Subtitle track handling** | Copy / Embed (soft subtitles) / Burn (hard subtitles) / Remove; the style is shared with the Preferences "Subtitles" page |
| **Audio/video merging** | Multi-file concatenation, audio keep / replace / mix, subtitle embed or burn, logo and text watermark (3×3 grid positioning) |
| **Task queue** | Serial execution, pause/resume, per-item cancel, failed-task retry, drag to reorder, per-task logs |
| **Capability detection** | Measured status of ffmpeg / crispasr engine / models / GPU / hardware encoders, always shown in the status bar |

---

## 2. Quick Start

### 2.1 Requirements

| Dependency | Requirement | Notes |
|---|---|---|
| .NET SDK | **10.0.100** (pinned by `global.json`, `rollForward: latestFeature`) | Required to build and run |
| ffmpeg / ffprobe | Any reasonably recent version | **Must be provided externally**; not bundled with the app. Search order in [8.1](#81-locating-ffmpeg) |
| crispasr engine | Downloaded by the app or placed manually | General-purpose transcription engine; also covers most dubbing models |
| audio.cpp engine | Downloaded by the app or placed manually | Dubbing only; currently used for Ming 3.0 TTS. Installed on demand according to each model's `engine` field |
| ASR / TTS models | Downloaded in the app | See the [Models page](#31-main-window) and [9. Data and Configuration Locations](#9-data-and-configuration-locations) |
| Font | A Chinese font available on the system | A text watermark fails with `WatermarkFontUnavailable` when no font is found |
| Audio backend | Windows (WASAPI) | macOS / Linux have no audio playback; batch processing only |

### 2.2 Build and Run

```bash
dotnet build Subline.sln                 # Build all projects
dotnet run --project src/Subline.App     # Launch the desktop app
dotnet test  Subline.sln                 # Run unit tests
```

On first launch three things must be done: **put ffmpeg in place** → **install the crispasr engine** → **download at least one ASR model**. The status of all three is reported on the Preferences → Engines page and in the main window status bar; click whatever is missing. To dub with Ming 3.0, additionally install the audio.cpp engine when prompted (also a one-click download on the Engines page).

### 2.3 Two Ways to Get Engines and Models

| Method | Steps |
|---|---|
| In-app download (recommended) | Models page → Local models → the "Engine not installed" card at the top (install whichever one is missing; the card disappears once installed) → select a model and download (HuggingFace / hf-mirror dual sources: latency is probed first to pick the faster one, then the file is downloaded in parallel chunks by size, resumable). This is the only entry point for installing engines; Preferences → Engines only shows engine status |
| Manual placement | Put the engine under `tools/<engine>/<rid>/<variant>/` (crispasr goes in as `crispasr[.exe]`, audio.cpp as `audiocpp_server[.exe]` together with its runtime libraries in the same folder; or place it under `<user data>/tools/...`), put the model under `<id>/` inside the model root, then click "Scan again" in the engine card at the top of Model management → Local models |

Release packages usually already bundle the engine under `tools/crispasr/<rid>/` (see [release scripts](#123-release)).

### 2.4 China Edition and International Edition

The app ships in two editions, a **China Edition** and an **International Edition**, which share the same code and UI and differ only in the default interface language, external links and donation entry point. The edition is selected at build time through the MSBuild property `SublineEdition`:

```bash
dotnet build Subline.sln -p:SublineEdition=cn     # China Edition
dotnet build Subline.sln                          # International Edition (default)
```

| Edition | Parameter | Default UI language | External links and update source | Donation entry |
|---|---|---|---|---|
| **China Edition** | `SublineEdition=cn` | Simplified Chinese | xkapps.cn; installers and offline model / runtime packages are distributed via Quark and Baidu Netdisk; in-app downloads go through `gh-proxy.org` acceleration by default | Alipay / WeChat QR codes |
| **International Edition** | `SublineEdition=intl` (default) | English | xkapp.dev; installers and models / runtimes are distributed via GitHub Releases | Ko-fi |

The two editions are distinguished by the bundled configuration files `subline.cn.json` / `subline.intl.json`: a build copies only the configuration for the matching edition into the output directory, so **do not mix the two files or rename them**. The online install / download master switch and mirror prefix are controlled by `features` / `downloads` in the configuration. Users can still switch the interface language in Preferences; the edition only determines the default.

China Edition installers and offline model / runtime packages are distributed through the Quark Netdisk and Baidu Netdisk links provided on the official download page (`xkapps.cn/apps/subline/download`); the International Edition is distributed through GitHub Releases. The CI GitHub Release still keeps the installers of both editions, for archival purposes and for overseas users to download directly.

> Documentation, UI and release artifacts consistently use the two names "**China Edition**" and "**International Edition**"; no other naming is used. See [docs/editions.en.md](docs/editions.en.md) for the full differences and selection guidance.

---

## 3. UI and Workflow

### 3.1 Main Window

The sidebar is the only navigation entry point:

| Area | Content |
|---|---|
| **File categories** | All / Video / Audio / Subtitles (`Ctrl+D1`~`Ctrl+D4`) |
| **Tools** | Audio/Video merge (`Ctrl+D5`) |
| **Models** | Local models and engines (`Ctrl+D6`) |
| **Bottom** | Preferences (`Ctrl+,`) |

The main area switches with the selection: file list → parameter panel → queue; the merge page and the models page are sibling pages. The status bar always shows task progress, the **voice service status** (status light + text + one-click start/stop icon), the ffmpeg status and the graphics card model; in a narrow window the last three wrap to a second line.

Preferences has 6 pages: **General** (language, default output folder), **Watermark** (logo / text, position and margins), **Subtitles** (font, size, outline, alignment), **Engines** (ASR / TTS engines and models, resident service), **Advanced** (ffmpeg path, proxy, debug mode), **About** (version, update check, diagnostics).

Closing the window hides it to the tray by default; only "Quit" in the tray menu actually ends the process (Windows). The app is **single-instance**: launching it again does not start a second process, it brings the existing window back to the foreground from the tray / minimized state.

### 3.2 Parameter Sections and Execution Order

Files mount different parameter sections by type; tick an operation to include it in the batch. The execution order is fixed:

| File type | Execution chain |
|---|---|
| Video | `extractAudio` extract audio → `asr` transcribe → `transcode` transcode → `extractSegments` segment |
| Audio | `asr` transcribe → `transcode` transcode → `extractSegments` segment |
| Subtitles | `translate` subtitle translation → `tts` dubbing |

Files are grouped by type (video / audio / subtitles) and each group shares the parameters of that type; a task with no operation ticked is blocked with a prompt, so there is no "fake progress". What is remembered across sessions is the general settings (output folder, subtitle style, watermark, TTS model and voice, devices, and so on); per-batch parameters are not persisted.

### 3.3 Output Naming

| Task | Artifact |
|---|---|
| Extract audio | `{name}.{wav\|flac\|mp3\|m4a\|aiff}` |
| Transcode | `{name}_transcode.{ext}` |
| Segments | `{name}_part{N}.{ext}` |
| Merge | `{name}_merge.{ext}` |
| Transcribe | `{name}.srt` / `.ass` / `.vtt` + `{name}.txt` |
| Dubbing | `{name}.dub.wav`, plus `{name}.dub.srt` when the timeline is rewritten |
| Per-task folder | `{output root}/{source file stem}/` (illegal characters replaced with `_`, leading/trailing spaces and `.` trimmed, at most 96 characters, `task` if empty) |

### 3.4 Queue

- **Serial**: only one task runs at a time; the next `Pending` task is taken only after the previous one finishes
- **Pause / resume**: cancels the running task and stops taking new ones; "Cancel current" stops only the current task and the queue continues automatically
- **Retry failed**: `Failed` / `Cancelled` entries can be requeued to the front with one click, with their steps reset
- **Failure categories**: `HardwareEncoderUnavailable` (a hardware encoder was requested but this machine does not support it), `WatermarkFontUnavailable` (no watermark font found); other failures keep the tail of the ffmpeg output as the log

### 3.5 Keyboard Shortcuts

| Shortcut | Action |
|---|---|
| `Ctrl+O` | Add files |
| `Ctrl+Enter` | Primary action (add to queue / Start) |
| `Ctrl+,` | Preferences |
| `Ctrl+Q` | Quit |
| `Delete` | Remove selected |
| `Ctrl+A` | Select all |
| `Ctrl+D1`~`Ctrl+D4` | Filter by file category |
| `Ctrl+D5` / `Ctrl+D6` | Merge page / Models page |
| `Esc` | Close overlay |
| `F1` | Shortcut help |

---

## 4. Supported Formats

| Category | Extensions |
|---|---|
| Video | `.mp4` `.mkv` `.mov` `.avi` `.webm` `.m4v` `.ts` `.flv` `.wmv` |
| Audio | `.wav` `.mp3` `.m4a` `.flac` `.aac` `.ogg` `.opus` `.wma` |
| Subtitle input | `.srt` `.ass` `.ssa` (`.vtt` works as burn-in / embed input, but cannot be parsed in the editor) |
| Subtitle output | `.srt` `.ass` `.vtt` |
| Watermark logo | `.png` `.jpg` `.jpeg` `.webp` `.bmp` |

Subtitle file auto-detection order: `.ass` → `.srt` → `.ssa` → `.vtt` (in transcode / merge, "Embed / Burn" with an empty field uses the sidecar subtitle with the same name; if none is found it degrades to a copy instead of failing the whole batch).

---

## 5. Transcription (ASR)

### 5.1 Workflow

1. Use ffmpeg to normalize any audio track to **16 kHz mono WAV** (optionally after speech enhancement with `gtcrn-simple` denoising)
2. Call the crispasr process once to recognize the whole segment (`--flush-after 1`, `-pp`, optional `--vad`; `--no-gpu` on CPU, a device index when a GPU is specified)
3. Write to disk after punctuation and line breaking: 0–30% progress is audio normalization, 30–90% is recognition, 90–100% is post-processing

Punctuation source priority: punctuation native to the model (`Native`) → offline punctuation model (`External`, 65 MB, Chinese and English) → otherwise left as-is.

### 5.2 Built-in Models

| Model ID | Type | Size | Languages |
|---|---|---|---|
| `qwen3-asr-0.6b-q4_k` | ASR (default) | 631 MB | zh / en / ja / ko / de / fr / ru / pt / es / it |
| `qwen3-asr-1.7b-q4_k` | ASR (more accurate) | 1.49 GB | same as above |
| `parakeet-tdt-0.6b-v2-q4_k` | ASR | 397 MB | en only |
| `parakeet-tdt-0.6b-v3-q4_k` | ASR | 418 MB | multilingual |
| `sensevoice-small-q4_k` | ASR (fast) | 136 MB | zh / en / ja / ko / yue |
| `cohere-transcribe-q4_k` | ASR | 1.29 GB | multilingual |
| `qwen3-forced-aligner-0.6b-q4_k` | Forced alignment (auxiliary) | 529 MB | does not recognize by itself; used for alignment |
| `sherpa-onnx-punct-…-int8` | Punctuation | 65 MB | zh / en |
| `gtcrn-simple` | Speech enhancement | 0.5 MB | general denoising |

The model catalog is embedded in `src/Subline.Ai/Models/models.json` and downloads from HuggingFace and hf-mirror by default (with `.part` resumable downloads); the catalog can be overridden by `<user data>/models.json` (self-hosted mirrors / custom models).

### 5.3 Device Selection

The inference device takes `auto` / `cpu` / `gpuN`: the GPU list is enumerated live by `crispasr --diagnostics`; engine variants (`cuda13` / `cuda126` / `cuda` / `vulkan` / `hip` / `avx512` / `cpu` / `cpu-legacy`) are ranked by hardware score, and can also be chosen manually on the Engines page.

---

## 6. Subtitle Translation (LLM)

- **Purpose**: translate subtitles line by line into the target language (`translate`)
- **Model**: local llama.cpp models only (download or import them in Models → Local models); `LlmClientRouter` dispatches on the `local:<model id>` prefix to the resident `llama-server`; no remote requests are made
- **Parameters** (`LlmOptions`): `Temperature=0.2`, 16k context
- **Prompt**: the parameter panel lets you type a "translation prompt" (topic / character relationships / fixed renderings of proper nouns / tone) which is sent with every subtitle cue; when left empty only the target language is sent, with no automatic summary
- **Requests**: submitted **one cue at a time**, each request carrying only a user message (prompt + target language + source text), with no system prompt, leaving it to the model's built-in chat template

---

## 7. Dubbing (TTS)

Dubbing is provided by a **long-running HTTP service** rather than starting a process every time. Which engine is used is decided by the `engine` field of the dubbing model:

```
# crispasr (IndexTTS / VoxCPM2 / Qwen3-TTS, one binary supports hundreds of architectures)
crispasr --backend <indextts|voxcpm2-tts|qwen3-tts> -m <model.gguf> --voice <voice>
         --server --host 127.0.0.1 --port <random free port> --threads max(4, CPU/2)
         --i-have-rights --no-spoken-disclaimer --accept-marking-responsibility --no-punctuation

# audio.cpp (Ming 3.0 TTS; model + language live in the server config, one POST /v1/audio/speech per sentence)
audiocpp_server --config %LocalAppData%\Subline\tts\audiocpp-server.json --log --log-file <log file>
```

- **Port**: listens on loopback; the port is taken on the fly from `TcpListener(:0)`, base URL `http://127.0.0.1:{port}`; readiness timeout 300 s
- **Session reuse**: any change to the executable / model / voice / reference text / device triggers an internal hot restart of the host, so tasks never need to "restart the service" manually
- **Start entry point**: the icon button next to the voice service status in the status bar (start / restart / stop, with the action shown on hover); the Preferences → Engines page keeps only configuration and read-only status, engine installation is unified at the top of Models → Local models
- **Engine switching**: when switching to a model of another engine, the old engine's service is stopped before the new one starts; the two engines are never resident at the same time
- **Leftover cleanup**: the PID is recorded in `%LocalAppData%\Subline\tts\service.pid` (crispasr) / `audiocpp.pid` (audio.cpp), with the content `pid|exePath`
- **Alignment strategy**: `Hybrid` (recommended) / `Subtitle` (compress or stretch to the subtitle timeline) / `Audio` (rewrite the timeline to the actual audio duration); speaking rate 50%–150%; without ffmpeg, `Subtitle` degrades to `Audio` with an explanation in the log and in a prompt

### 7.1 Models and Voices

| Model ID | Engine / backend | Size |
|---|---|---|
| `qwen3-tts-0.6b-base-q8` | crispasr · `qwen3-tts` | 986 MB (+ 12Hz tokenizer 358 MB) |
| `qwen3-tts-0.6b-customvoice-q8` | crispasr · `qwen3-tts` | 968 MB (+ tokenizer) |
| `qwen3-tts-1.7b-base-q8` | crispasr · `qwen3-tts` | 2.07 GB (+ tokenizer) |
| `qwen3-tts-1.7b-customvoice-q8` | crispasr · `qwen3-tts` | 2.04 GB (+ tokenizer) |
| `indextts-1.5-gpt-q8_0` | crispasr · `indextts` | 642 MB (+ bigvgan 268 MB) |
| `voxcpm2-q8_0` | crispasr · `voxcpm2-tts` | 2.83 GB |
| `ming-3.0-tts-0.5b-q8_0` | audio.cpp · `ming3_tts` | 1.62 GB (single file, no codec) |

- **CustomVoice ships with 9 built-in voices**: `aiden` `dylan` `eric` `ono_anna` `ryan` `serena` `sohee` `uncle_fu` `vivian` (default `ryan`), no reference audio needed
- **crispasr backends other than CustomVoice**: require **reference audio + its verbatim transcript** (`--ref-text`), and the reference audio must be **24 kHz**, otherwise the service refuses to start
- **Ming 3.0 (audio.cpp)**: seven languages — Chinese, English, Japanese, Korean, German, French, Spanish; 44.1 kHz mono; a single self-contained GGUF; the default voice can synthesize directly (the reference audio may be left empty; if provided, zero-shot cloning is used). The **dubbing language** can be pinned in Preferences — do so for short lines and numbers to avoid misdetection
- The model folder is fixed at `<model root>/tts/<id>` and lists only models with `kind=tts` in the catalog that are actually installed

---

## 8. Media Processing and Merging

### 8.1 Locating ffmpeg

Searched in order, first hit wins:

1. The explicit path in Preferences → Advanced
2. The environment variable `SUBLINE_FFMPEG_PATH`
3. `<app directory>/tools/ffmpeg/ffmpeg[.exe]`
4. `<app directory>/ffmpeg[.exe]`
5. The system `PATH`
6. Windows: `C:\ffmpeg\bin`, `C:\Program Files\ffmpeg\bin`; Unix: `/usr/bin`, `/usr/local/bin`, `/opt/homebrew/bin`

ffprobe uses the explicitly configured value, or the same directory as ffmpeg. `subline probe` prints the path actually used and the version.

### 8.2 Encoders and Containers

- **Video encoders**: NVENC / QSV / AMF / VideoToolbox / VAAPI each with H.264 + HEVC, plus software H.264/HEVC, VP9, AV1, MPEG-4, ProRes 422/422HQ/4444, DNxHR SQ/HQ, FFV1
- **Audio encoders**: AAC / AC-3 / PCM16 / PCM24 / Opus / MP3 / copy
- **Audio output**: WAV / FLAC / MP3 / M4A(AAC) / M4A(ALAC) / AIFF
- **Container convergence**: WebM → VP9/AV1, AVI → MPEG-4, MXF → DNxHR, ProRes → MOV, FFV1 → MKV; unsupported combinations are corrected automatically instead of raising an error

### 8.3 Subtitle Tracks and Styles

- Modes: `copy` / `embed` / `burn` / `remove`; the codec for text subtitle tracks is chosen by container (MKV `copy`, WebM `webvtt`, others `mov_text`)
- Style values are written for a **1080p canvas** (`SubtitleStyle.ReferenceHeight = 1080`): ASS is emitted with `PlayResY=1080` directly; SRT/VTT burn-in converts to libass' default 288, otherwise the same style would be about 3.75× too large
- `force_style` fields: font, font size, primary color, outline color, background color, bold, `BorderStyle=1`, outline width, shadow, `MarginV`, alignment
- Default font by platform: Windows `Microsoft YaHei`, macOS `PingFang SC`, Linux `Noto Sans CJK SC`; default size 54, outline 2.5, shadow 1, `MarginV` 48, bottom center

### 8.4 Merging

- Audio: keep / replace / mix (individual volume, loop-fill)
- Subtitles: none / embed / burn (containers without subtitle track support, such as AVI and MXF, automatically switch to burn-in or drop them)
- Watermark: one logo group and one text group, 3×3 grid positioning, margins converted as percentages of the frame width / height

---

## 9. Data and Configuration Locations

Configuration root (`AppPaths.UserDataRoot`, small files such as settings only):

| Platform | Path |
|---|---|
| Windows | `%AppData%\Subline` |
| macOS | `~/Library/Application Support/Subline` |
| Linux | `~/.config/Subline` |

Data root (`AppPaths.DataRoot`, holds models, output and user-level components):

| Platform | Path |
|---|---|
| Windows | `%LocalAppData%\Subline` |
| macOS | `~/Library/Application Support/Subline` |
| Linux | `~/.local/share/Subline` (honors `$XDG_DATA_HOME`) |

The model and output folders are fixed and no longer offer a custom entry point; only "Open folder" is kept in Preferences. `models` / `output` left in the configuration directory or the install directory by older versions are migrated to the data root at startup.

| Content | Location |
|---|---|
| App settings | `<config root>/settings.json` (JSON web naming + indentation) |
| Models | `<data root>/models`; download staging in `<model root>/.downloads` |
| Model catalog override | `<config root>/models.json` |
| Engines | Prefers `<app directory>/tools/<engine>`; when that directory is not writable (e.g. installed under `/opt` on Linux) uses `<data root>/tools/<engine>` — both locations are scanned when searching |
| Output | `<data root>/output`; each task gets its own subfolder named after the source file |
| Debug log | With "Debug mode" on, each task writes `{task output folder}/{name}.debug.log`; subtitle translation also writes `.llm.txt` |
| Voice service PID | `%LocalAppData%\Subline\tts\service.pid` (crispasr) / `audiocpp.pid` (audio.cpp) |
| audio.cpp server config | `%LocalAppData%\Subline\tts\audiocpp-server.json` (rewritten on every start from the current model, `.log` kept in the same folder) |

---

## 10. Command Line `subline`

```bash
# Probe ffmpeg / ffprobe
subline probe

# Only print the ffmpeg arguments that would be used (dry-run)
subline plan --kind extract-audio --input in.mp4 --output out.wav

# Actually run
subline run --kind burn-in --input in.mp4 --output out.mp4 --subtitle sub.ass
```

| Subcommand | Parameters |
|---|---|
| `probe` | none |
| `plan` / `run` | `--input`, `--output` (required); `--kind remux\|extract-audio\|burn-in` (default `extract-audio`); `--subtitle` (for `burn-in`); `--format wav\|flac\|mp3\|aac` (default `wav`); `--sample-rate` (default 16000); `--channels` (default 1) |

The CLI only reuses the `Core` / `Media` / `Ai` assemblies and does not depend on Avalonia, which makes it suitable for scripts or CI.

---

## 11. Platform Support

| Capability | Windows | macOS | Linux |
|---|---|---|---|
| Desktop UI / batch processing | ✅ | ✅ | ✅ |
| Tray residency | ✅ | ❌ (quits on close) | ❌ (quits on close) |
| Editor audio playback | ✅ WASAPI | ❌ | ❌ |
| Hardware encoding | NVENC / QSV / AMF | VideoToolbox | NVENC / VAAPI / QSV |
| GPU detection | `nvidia-smi` / `rocm-smi` / WMI | `system_profiler` | `nvidia-smi` / `rocm-smi` |
| Default subtitle font | Microsoft YaHei | PingFang SC | Noto Sans CJK SC |
| crispasr variants | cuda13 / cuda126 / cuda / vulkan / cpu / cpu-legacy | arm64 / x86_64 | hip / cuda13 / cuda / vulkan / avx512 / cpu / cpu-legacy |
| audio.cpp variants | vulkan / cpu | metal | vulkan / cpu |

Path comparison follows platform semantics: case-sensitive on Linux, case-insensitive on Windows / macOS (`PathComparison`). Common release asset naming covers both `win` / `mos` / `linux` and `x64` / `arm64` (`ReleaseAssetPicker`).

---

## 12. Development: Build, Test, Release

### 12.1 Solution Layout

```
Subline.sln
src/
├── Subline.App/     # Avalonia desktop shell (the only UI assembly, outputs Subline.exe)
├── Subline.Core/    # Domain models, parameter models, options objects (no UI, no IO)
├── Subline.Media/   # ffmpeg location, argument building, process execution, progress and failure parsing
├── Subline.Ai/      # crispasr engine/models/transcription/dubbing, LLM client, subtitle translation and line breaking
└── Subline.Cli/     # Command-line entry point (outputs subline)
tests/
└── Subline.Tests/   # xUnit: platform compatibility, resolution conversion, dubbing interruption, watermark geometry, etc.
docs/                # Design, feature lists, engine integration and release scripts
.ai/                 # Coding standards, commit conventions and troubleshooting notes
.tmp/                # Debug/test scratch output (not versioned)
```

Dependencies flow one way only: `App → Media / Ai → Core`, `Cli → Media / Ai → Core`; `Media` and `Ai` never reference each other.

### 12.2 Tests

```bash
dotnet test Subline.sln
```

Coverage: resolution / aspect ratio conversion, `SubtitleStyle` and `force_style`, watermark geometry and margin migration, video encoder availability, dubbing interruption and degradation, platform path comparison and release asset matching.

### 12.3 Release

#### Local Packaging

```powershell
# Windows: portable zip (International Edition / win-x64 by default; bundles SenseVoice / punctuation / GTCRN, no engine)
pwsh scripts/release/release.ps1

# Specify version and edition
pwsh scripts/release/release.ps1 -Version 0.2.0 -Edition cn
```

```bash
# Linux: .deb + .rpm (requires dpkg-deb and rpmbuild)
bash scripts/release/release.sh

# Build deb only; or specify the model folder
bash scripts/release/release.sh --formats deb
bash scripts/release/release.sh --models-dir D:/models
```

| Parameter (ps1 / sh) | Default | Description |
|---|---|---|
| `-Version` / `--version` | `<Version>` from the csproj | Release version, must be `X.Y.Z` |
| `-Edition` / `--edition` | `intl` | `intl` International Edition / `cn` China Edition |
| `-Runtime` / `--runtime` | `win-x64` / `linux-x64` | Target RID |
| `-ModelsDir` / `--models-dir` | `tools/models` | Root of the models to bundle, laid out like the runtime `models` folder |
| `-OutputRoot` / `--output-root` | `<repo>/artifacts` | Artifact directory |
| `--formats` | `deb,rpm` | Linux packaging formats |

Artifacts: `artifacts/win/Subline-<version>-<edition>-<rid>.zip`, `artifacts/linux/subline[-cn]_<version>_<arch>.deb`, `artifacts/linux/subline[-cn]-<version>-1.<arch>.rpm`, each with a `.sha256` next to it. Release packages also ship `LICENSE`, `NOTICE`, `THIRD-PARTY-NOTICES.txt` and the `licenses/` folder.

#### Bundled Models

Release packages bundle only three models; other models and all engines are not packaged (they are downloaded in the app on first use):

| Model | Target path (relative to `tools/models`) | Size | SHA-256 |
|---|---|---|---|
| SenseVoice Small Q4_K | `asr/sensevoice-small-q4_k/sensevoice-small-q4_k.gguf` | 135,553,632 | `8a41cfd32e6fd8f5ca330e2425e87bfbed128b42779b40dcc5d100040ec63cc9` |
| ct-transformer punctuation (int8) | `sherpa-onnx-punct-ct-transformer-zh-en-vocab272727-2024-04-12-int8/model.int8.onnx` | 75,519,198 | `65a3fb9f5ad7bfb96bf69e0dc4481df97f6ee60513c1d94ce981ba6effd524b1` |
| ct-transformer punctuation (vocabulary) | `tokens.json` in the same folder | 4,207,480 | `c960ab87bccea4aa15cf49a59f71973c2c330b46668048cd8da253749ec71ee3` |
| GTCRN speech enhancement | `enhance/gtcrn-simple/gtcrn_simple.onnx` | 535,638 | `e77603ac0c23dac3227dd2d7135b3a585cbee2679048aecfa886657d3ae1b534` |

Download URLs (from the punctuation archive, only `model.int8.onnx` and `tokens.json` are needed):

- SenseVoice: <https://huggingface.co/cstr/sensevoice-small-GGUF/resolve/main/sensevoice-small-q4_k.gguf?download=true>
- Punctuation: <https://github.com/k2-fsa/sherpa-onnx/releases/download/punctuation-models/sherpa-onnx-punct-ct-transformer-zh-en-vocab272727-2024-04-12-int8.tar.bz2>
- GTCRN: <https://github.com/k2-fsa/sherpa-onnx/releases/download/speech-enhancement-models/gtcrn_simple.onnx> (when the repo already has the same file at `.res/gtcrn_simple.onnx`, the packaging script fills it in automatically)

The CI release downloads and verifies these models automatically; for local packaging you can run the same script manually:

```bash
python scripts/release/fetch_models.py --dest tools/models
```

The script verifies size and SHA-256 and skips files that already exist and pass verification; GTCRN can also be supplied from the repo's `.res/gtcrn_simple.onnx`. `tools/models` is large and is not committed (already ignored in `.gitignore`); when files are missing the release script warns and skips them.

Bundled models are copied to the data directory on first launch (Windows `%LocalAppData%\Subline\models`, Linux `~/.local/share/Subline/models`), filling in missing files only and never overwriting a version the user already has; once the user deletes them they are not restored automatically.

Linux packages install to `/opt/subline` and no longer bundle an engine; engines and ffmpeg installed from the app land in the user data directory `~/.local/share/Subline/tools`, so no administrator rights are needed.

> The old `docs/crispasr-implementation-order/scripts/publish.{ps1,sh}` only emits a self-contained directory without building installers; use `scripts/release/` for day-to-day releases.

#### GitHub Automated Release

Pushing a `vX.Y.Z` tag (which must match the csproj `<Version>`) triggers `.github/workflows/release.yml`; you can also run it manually from Actions and specify the version / whether to create a Release. The pipeline first downloads and verifies the three bundled models with `scripts/release/fetch_models.py`, then builds the International Edition and the China Edition at the same time: 2 zips for Windows, 2 debs + 2 rpms for Linux, then aggregates `SHA256SUMS.txt` and creates or updates the GitHub Release.

The Release notes are generated by `scripts/release/release_notes.py`: by default it shows the English edition recommendation and a link to the [editions comparison document](docs/editions.en.md), while the changelog (the matching version section of `CHANGELOG.en.md`) and the Chinese notes are collapsed by default.

```bash
git tag v0.1.0
git push origin v0.1.0
```

---

## 13. Known Limitations

| Limitation | Description |
|---|---|
| No video picture in the editor | Only the audio track is played; the video area is a placeholder, so subtitles are aligned by ear (`docs/features/未完成功能清单.md` T1) |
| No speed change in the editor | The speed dropdown is always disabled for audio (T2) |
| Audio playback on Windows only | NAudio uses WASAPI; on other platforms batch processing works but auditioning does not |
| Tray on Windows only | On macOS / Linux closing the window quits the app |
| Reference audio must be 24 kHz | A hard requirement of crispasr's non-CustomVoice dubbing backends, otherwise the service refuses to start (Ming 3.0 is not bound by this) |
| Ming 3.0 covers seven languages only | Chinese, English, Japanese, Korean, German, French, Spanish, with no entry point for Chinese dialects / emotion templates; a single built-in voice, so voice variety comes from reference audio or the language option |
| No CUDA build of audio.cpp | The app only ships the vulkan / metal / cpu portable packages: the CUDA build needs an extra cudart package (hundreds of MB), so it is not installed with the app for now |
| "Keep BGM" not implemented | It needs vocal separation, and a naive `amix` was explicitly ruled out; the parameter has been removed from the UI |
| English recognition only | `parakeet-tdt-0.6b-v2` is fixed to en; choose qwen3-asr / sensevoice / cohere for multiple languages |

---

## 14. Documentation Index

| Document | Content |
|---|---|
| [`docs/features/未完成功能清单.md`](docs/features/未完成功能清单.md) | Gaps in feature chains and their priority (P0–P2 / S–L) |
| [`docs/features/界面体验改进清单.md`](docs/features/界面体验改进清单.md) | Interaction, feedback, density and accessibility issues (U series) |
| [`docs/features/多分辨率多平台修复清单.md`](docs/features/多分辨率多平台修复清单.md) | Frame size / DPI / platform capability fixes (TASK series) |
| [`docs/features/TTS 配音接入任务.md`](docs/features/TTS%20配音接入任务.md) | Design and implementation record of the dubbing pipeline |
| [`docs/designs/Design.md`](docs/designs/Design.md) | Overall design notes |
| [`docs/crispasr-implementation-order/README.md`](docs/crispasr-implementation-order/README.md) | crispasr multi-platform integration order, RID→variant mapping, release and signing |
| [`docs/最佳实践.md`](docs/最佳实践.md) | Avalonia + .NET architecture practices |
| [`.ai/Avalonia12 + .NET10 + MVVM编码规范.md`](.ai/Avalonia12%20+%20.NET10%20+%20MVVM编码规范.md) | General coding standards (non-negotiable hard constraints) |
| [`AGENTS.md`](AGENTS.md) | AI coding constraints for this repository (including project-specific values) |
| [`.ai/git-commit-convention.md`](.ai/git-commit-convention.md) | Commit message conventions |

---

## 15. License

This project is released under the **Apache License 2.0**, copyright Subline contributors; see [`LICENSE`](LICENSE) for the full license text and [`NOTICE`](NOTICE) for the attribution notices.

Release artifacts ship `LICENSE`, `NOTICE`, `THIRD-PARTY-NOTICES.txt` and the `licenses/` directory (full license texts of each third-party component). When adding or upgrading dependencies or changing bundled binaries, update `THIRD-PARTY-NOTICES.txt` and `licenses/` accordingly.
