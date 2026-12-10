# 中国版与国际版的区别 / China Edition vs International Edition

> 两个版本功能完全相同，只在下表列出的几处不同。切换版本不会改变数据目录，已安装的模型、引擎与任务记录可以继续使用。
>
> Both editions share the same feature set. They differ only in distribution channels, the update channel and the default UI language. Your models, engines and task data are reused when switching editions.

## 如何选择 / Which one should I use?

- **中国大陆用户**：建议使用**中国版**（文件名带 `cn`）。安装包与模型、运行时离线包从官网下载页提供的**夸克网盘 / 百度网盘**获取，默认界面为简体中文。
- **其他地区用户**：建议使用**国际版**（文件名带 `intl`）。安装包与模型、运行时从 **GitHub Releases** 获取，默认界面为英文。
- **Mainland China**: choose the **China edition** (`cn` in the filename). Installers and offline model/runtime packages are distributed through **Quark** and **Baidu Netdisk** (links on the official download page); the UI defaults to Simplified Chinese.
- **Elsewhere**: choose the **International edition** (`intl`). Installers and model/runtime packages are distributed through **GitHub Releases**; the UI defaults to English.

## 对比 / Comparison

| 项目 | 国际版 / International | 中国版 / China |
|---|---|---|
| 安装包文件名 | `Subline-<version>-intl-win-x64.zip`、`subline_<version>_amd64.deb`、`subline-<version>-1.x86_64.rpm` | `Subline-<version>-cn-win-x64.zip`、`subline-cn_<version>_amd64.deb`、`subline-cn-<version>-1.x86_64.rpm` |
| 默认界面语言 | 英文 | 简体中文 |
| 官网 | `https://www.xkapp.dev/` | `https://www.xkapps.cn/` |
| 应用下载 | GitHub Releases | 夸克网盘 / 百度网盘（入口：`xkapps.cn/apps/subline/download`） |
| 模型 / 运行时下载 | GitHub Releases、Hugging Face（应用内下载） | 夸克网盘 / 百度网盘离线包（入口同上）；应用内下载仍可用 |
| 使用文档 | `https://www.xkapp.dev/apps/subline/docs/usage` | `https://www.xkapps.cn/apps/subline/docs/usage` |
| 检查更新 | GitHub Releases API | 官方更新清单 |
| GitHub 下载加速 | 关闭，直连 GitHub | 开启，GitHub 地址自动拼接 `https://gh-proxy.org/` |
| 内置模型 | SenseVoice Small Q4、ct-transformer 标点、GTCRN | 同左 |
| 内置引擎 | 无，首次使用时下载 | 同左 |
| 在线安装 / 离线包导入导出 | 支持 | 支持 |
| 赞赏入口 | Ko-fi | 支付宝 / 微信赞赏二维码 |

## 说明 / Notes

### GitHub 加速 / GitHub mirror

中国版只对 `github.com` 与 `*.githubusercontent.com` 的下载地址生效，Hugging Face 等其它地址不受影响；已带镜像前缀的地址不会重复拼接。国际版始终直连。镜像地址可以在发行配置的 `downloads.githubProxy` 中调整。

The China edition rewrites only `github.com` and `*.githubusercontent.com` download URLs; Hugging Face and other hosts are untouched, and already-prefixed URLs are left as-is. The International edition always connects directly.

### 检查更新 / Update check

国际版读取 GitHub 最新 Release（含预发布过滤逻辑）；中国版读取官方维护的更新清单。两边的版本号规则一致，离线安装包也可以跨版本使用。

### 数据目录 / Data location

两个版本使用相同的用户数据目录，切换版本不会迁移或清空数据：

- 配置：Windows `%AppData%\Subline`，Linux `~/.config/Subline`
- 模型 / 输出：Windows `%LocalAppData%\Subline`，Linux `~/.local/share/Subline`

### 界面语言 / UI language

发行版只决定首次启动的默认语言。安装后可在「首选项 → 语言」中切换中文、英文或日文；从另一个版本切换过来时，若保存的语言属于旧版本，会先回到当前版本的默认语言。

## 相关文件 / Related files

- 发行配置：[`subline.intl.json`](../src/Subline.App/Configuration/subline.intl.json)、[`subline.cn.json`](../src/Subline.App/Configuration/subline.cn.json)
- 发行配置加载逻辑：[`EditionService.cs`](../src/Subline.App/Services/EditionService.cs)
- 发布脚本：[`release.ps1`](../scripts/release/release.ps1)、[`release.sh`](../scripts/release/release.sh)
