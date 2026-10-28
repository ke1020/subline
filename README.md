# Subline / 字幕线 · 声刻

本地批量媒体处理桌面工具：拖入视频/音频/字幕，按分组或单文件设置参数，串行执行 remux、抽取音频、烧录字幕等操作。

## 技术栈

- .NET 10 / Avalonia 12（桌面壳层）
- CommunityToolkit.Mvvm（源生成 `[ObservableProperty]` / `[RelayCommand]`）
- Microsoft.Extensions.DependencyInjection
- ffmpeg / ffprobe（运行时探测，外部依赖）

## 目录结构

```
Subline.sln
src/
├── Subline.App/     # Avalonia 桌面外壳（唯一 UI 程序集，输出 Subline.exe）
├── Subline.Core/    # 领域模型、参数模型、选项对象（零 UI、零 IO）
├── Subline.Media/   # ffmpeg 定位、参数构建、进程执行、进度解析
├── Subline.Ai/      # 大模型客户端与密钥抽象
└── Subline.Cli/     # 命令行入口（输出 subline.exe）
docs/                # 原型与设计文档
.tmp/                # 调试/测试临时产物（不入版本库）
```

依赖方向单向：`App → Media / Ai → Core`，`Cli → Media / Ai → Core`；`Media` 与 `Ai` 互不引用。

## 构建

```bash
dotnet build Subline.sln
```

## 运行桌面端

```bash
dotnet run --project src/Subline.App
```

## 命令行

```bash
dotnet run --project src/Subline.Cli -- probe
dotnet run --project src/Subline.Cli -- plan --kind extract-audio --input in.mp4 --output out.wav
dotnet run --project src/Subline.Cli -- run  --kind burn-in --input in.mp4 --output out.mp4 --subtitle sub.ass
dotnet run --project src/Subline.Cli -- llm  --prompt "把这段字幕翻译成英文"
```

## ffmpeg 查找顺序

显式配置 → `FFMPEG_PATH` / `FFPROBE_PATH` 环境变量 → 应用目录自带 → `PATH` → 常见安装目录。可用 `subline probe` 验证。

## 大模型密钥

密钥不进入配置模型。默认从环境变量读取（见 `src/Subline.Ai/ISecretStore.cs`），端点与模型名通过 `LlmOptions` 配置。

## 编码规范

- [.ai/Avalonia12%20+%20.NET10%20+%20MVVM编码规范.md](.ai/Avalonia12%20+%20.NET10%20+%20MVVM编码规范.md)：通用版（Avalonia 12 + .NET 10 + MVVM），换成占位符即可套用到其他项目
- [AGENTS.md](AGENTS.md)：本仓库的 AI 编码约束（含项目特定取值）
