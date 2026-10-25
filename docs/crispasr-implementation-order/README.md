# crispasr 多平台集成：实施顺序

> 目标：把 crispasr 从「单个固定路径的 exe」升级为「按平台/RID 自动定位、按硬件选变体、可自动安装」的本地推理引擎。
> 适用范围：`src/Subline.Ai`（引擎定位与安装）、`src/Subline.App`（首选项与状态展示）、打包与 CI。
> 约束：`CrispAsrTtsHost` 的启动参数与 HTTP 契约（`/health`、`/v1/audio/speech`）保持不变，平台差异全部收敛在定位层。

---

## 0. 平台 → 产物映射（事实依据）

| RID | 首选变体 | 次选 | 兜底 | 运行时依赖 | 备注 |
|---|---|---|---|---|---|
| `win-x64` | `cuda13`（新驱动）/ `cuda126` / `cuda` | `vulkan` | `cpu`；老 CPU 用 `cpu-legacy` | cuda 变体需匹配驱动；`cuda*-runtime` 包自带运行库 | 归档 `.zip`，无执行位概念 |
| `linux-x64` | `hip`（ROCm）/ 系统 CUDA | `vulkan` | `cpu` | 需 `glibc`；ROCm 需 `rocm-smi` 可见设备；vulkan 需 `libvulkan` | 归档 `.tar.gz`（保留执行位） |
| `osx-arm64` | `arm64`（Metal） | — | — | 原生 arm64，无需 Rosetta | 需 `chmod +x` + 去 quarantine |
| `osx-x64` | `x86_64` | — | `x86_64-cpu-legacy` | Intel Mac；legacy 用于无 AVX2 的老 CPU | 同上 |

不接入桌面端：`python-linux-*`、`wasm`、`v0.8.44-xcframework`（沙盒/嵌入式形态才用）。

---

## P0 检测与定位（先跑通多平台启动）

| ID | 任务 | 验收标准 | 状态 |
|---|---|---|---|
| E0-1 | `CrispAsrPlatform`：RID 与可执行文件名解析 | Windows/Linux/macOS × x64/arm64 组合正确返回 `win-x64` / `linux-x64` / `osx-arm64` / `osx-x64` 与 `crispasr(.exe)` | 已完成（`src/Subline.Ai/Engine/CrispAsrPlatform.cs`） |
| E0-2 | `CrispAsrLocator`：查找顺序 = 首选项显式路径 → `tools/crispasr/<rid>/<variant>/crispasr` → `tools/crispasr/<rid>/crispasr` → `tools/crispasr/crispasr` → PATH | 五种位置都能解析；同一处多变体按优先级挑选；返回目录与变体名 | 已完成（`CrispAsrLocator.cs`，探针 6 项全 PASS） |
| E0-3 | POSIX 执行位：解析到文件但无 `x` 位时自动 `chmod +x` | Linux/macOS 上首次运行不再报 Permission denied | 已完成（`EnsureExecutable`，Windows 侧跳过） |
| E0-4 | 版本握手：`crispasr --version` 解析版本号（带超时、按路径+大小+时间缓存） | 首选项能显示 `0.8.44`；探测失败降级为「未知」而不阻塞 | 已完成（实测识别 `0.8.43`） |
| E0-5 | 替换 `MainViewModel.ResolveTtsExecutable` 的硬编码 `crispasr.exe` | 首选项、启动服务、配音任务三处都走 locator | 已完成 |
| E0-6 | 首选项展示引擎信息：版本 · 变体 · 所在目录；占位文案去掉 `crispasr.exe` | 三语文案同步；未安装时给出可读提示 | 已完成（`Pref.Tts.EngineInfo/Missing/UnknownVersion`） |

## P1 自动安装与变体选择（开箱可用）

| ID | 任务 | 验收标准 | 状态 |
|---|---|---|---|
| E1-1 | `engines.crispasr.json` 清单（版本、RID、变体、文件名、sha256、归档格式）随应用发布 | 清单可被解析，缺失 RID 时给出明确错误 | 已完成（嵌入资源 + 应用目录同名文件可覆盖；`baseUrl` 默认留空表示「未配置下载源」） |
| E1-2 | 安装器：下载 → sha256 校验 → staging 解压 → 原子移动 → 设置执行位（复用 `ModelInstaller` 的下载/解压模式） | 安装到 `tools/crispasr/<rid>/<variant>/`；失败不留半成品 | 已完成（zip / tar.gz 均支持；探针用本地 zip 验证安装与替换） |
| E1-3 | 硬件探测：`nvidia-smi` / `rocm-smi` / `vulkaninfo` / macOS arm64 | 返回有序候选变体列表；探测不影响启动耗时（缓存） | 已完成（`CrispAsrHardwareProbe`，结果进程内缓存，单次探测 4 秒超时） |
| E1-4 | 启动校验与降级：启动后查 `GET /backends`，backend 不符或进程秒退则降级下一个变体 | 降级原因写入调试日志与任务日志 | 已完成（`StartTtsServiceAsync` 遍历候选 + `GetBackendsAsync` 校验，失败聚合为 toast） |
| E1-5 | 首选项「下载引擎」入口 + 进度 + 取消 | 下载中可取消，取消后无残留文件 | 已完成（按钮按可否下载自动显隐；进度写入引擎信息行；取消走 `CancellationToken` 并清理 `.part`/staging）。清单已填入 v0.8.44 的真实地址与 sha256；下载走 `NetworkOptions` 代理配置 |

## P2 打包与 CI

| ID | 任务 | 验收标准 | 状态 |
|---|---|---|---|
| E2-1 | `dotnet publish -r win-x64/linux-x64/osx-arm64/osx-x64`，内置 CPU 变体到 `tools/crispasr/<rid>/` | 四个 RID 产物可直接启动 | 已完成（`scripts/publish.ps1`，变体可用 `-EngineVariant` 指定） |
| E2-2 | macOS 签名/公证与去 quarantine 流程脚本 | 下载的引擎可执行；应用本身通过 notarize | 已完成（`scripts/sign-macos.sh`，公证步骤按需取消注释） |
| E2-3 | 引擎 PID 文件与孤儿进程清理 | 崩溃重启后不残留旧进程占用端口/显存 | 已完成（`%LOCALAPPDATA%/Subline/tts/service.pid`，启动前清理、退出/崩溃时删除） |
| E2-4 | CI 冒烟矩阵：`--version` → 起 server → `/health` → 4 秒中文合成 | 三平台 CI 全绿 | 已落地（`.github/workflows/crispasr-smoke.yml`）：按清单选变体下载 + sha256 校验 + 按 `tools/crispasr/<rid>/<variant>/` 布局落盘 + 版本/关键参数断言；合成段由仓库变量 `CRISPASR_SMOKE_SYNTH` 开关，模型/参考音频缺失时自动跳过（`scripts/ci-smoke.yml` 为早期草案，已由正式工作流取代） |
| E2-5 | 文档补「平台 → 变体 → 依赖」表 | 与本节一致 | 已完成（见第 0 节表格） |

---

## 清单维护（`src/Subline.Ai/Engine/engines.crispasr.json`）

- 来源：GitHub Releases `CrispStrobe/CrispASR`，`v0.8.44`；`baseUrl` 模板见文件首行。
- 已登记：Windows（cuda13 / cuda126 / cuda / vulkan / cpu / cpu-legacy）、Linux（hip / cuda13 / cuda / vulkan / avx512 / cpu / cpu-legacy）、macOS arm64、macOS x86_64（含 cpu-legacy）。
- 未登记：Python wheels、Android、wasm、xcframework、`*-non-cuda.zip`（无 CUDA 运行时的变体）与 `*-runtime-sha256.txt`——桌面端不需要。
- `size` 暂为 0（发布页未提供字节数），UI 会退化为显示变体名；补齐后可显示「推荐 345 MB」。
- 升级引擎：改 `version` + 同步各 `file` 与 `sha256`；有本地定制时可在 exe 目录放同名文件覆盖，无需重新编译。
- 内网/代理环境：下载复用 `NetworkOptions` 的代理配置；无法直连时把二进制手动放进 `tools/crispasr/<rid>/<variant>/`。

## 设计要点（实施时遵守）

1. **平台差异只出现在定位层**：`CrispAsrTtsHost` 只接收可执行文件绝对路径，不做 `OperatingSystem` 分支。
2. **ASCII 路径**：引擎、模型、参考音频统一落在纯 ASCII 目录；含非 ASCII 时沿用「暂存到 ASCII 缓存」策略（现有 `StageVoiceForAsciiPath`），并在启动前自检提示。
3. **版本固定**：应用发布绑定一个 crispasr 版本，启动前校验；避免旧版 `--voice` 语义漂移。
4. **失败可回退**：任何变体启动失败都记录原因并尝试下一个，最终回退到 `cpu`。
5. **可观测**：定位结果（路径、变体、版本、耗时）写入任务调试日志。
6. **不引入 WASM/Python/xcframework 分支**：桌面端统一走子进程 + 本地 HTTP。

## 验证方式

- 单测式探针：`CrispAsrLocator` 对伪造目录结构（`<rid>/<variant>/crispasr`、仅 `<rid>/crispasr`、PATH）返回预期结果
- 端到端：`.tmp/voice-probe` 探针复用（起 server → `/health` → 合成 → 校验时长）
- 首选项人工验收：路径留空 / 指向真实引擎 / 指向不存在路径 三种情况的状态文案
