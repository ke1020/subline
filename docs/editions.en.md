# China Edition vs International Edition

> [Chinese](editions.md)

Both editions have exactly the same features. They differ only in distribution channels, the update channel and the default UI language. Switching editions does not change the data directory, so installed models, engines and task history remain available.

## Which one should I use?

- **Users in mainland China**: choose the **China edition** (`cn` in the filename). Installers and offline model/runtime packages are distributed through **Quark** and **Baidu Netdisk** (links on the official download page). The UI defaults to Simplified Chinese.
- **Users elsewhere**: choose the **International edition** (`intl` in the filename). Installers and model/runtime packages are distributed through **GitHub Releases**. The UI defaults to English.

## Comparison

| Item | International | China |
|---|---|---|
| Installer filenames | `Subline-<version>-intl-win-x64.zip`, `subline_<version>_amd64.deb`, `subline-<version>-1.x86_64.rpm` | `Subline-<version>-cn-win-x64.zip`, `subline-cn_<version>_amd64.deb`, `subline-cn-<version>-1.x86_64.rpm` |
| Default UI language | English | Simplified Chinese |
| Website | `https://www.xkapp.dev/` | `https://www.xkapps.cn/` |
| App download | GitHub Releases | Quark / Baidu Netdisk (entry: `xkapps.cn/apps/subline/download`) |
| Model / runtime download | GitHub Releases, Hugging Face (in-app) | Offline packages on Quark / Baidu Netdisk (same entry); in-app download also available |
| Usage docs | `https://www.xkapp.dev/apps/subline/docs/usage` | `https://www.xkapps.cn/apps/subline/docs/usage` |
| Update check | GitHub Releases API | Official update manifest |
| GitHub download acceleration | Off, direct connection | On, GitHub URLs are prefixed with `https://gh-proxy.org/` |
| Bundled models | SenseVoice Small Q4, ct-transformer punctuation, GTCRN | Same |
| Bundled engines | None, downloaded on first use | Same |
| Online install / offline package import & export | Supported | Supported |
| Donation entry | Ko-fi | Alipay / WeChat donation QR code |

## Notes

### GitHub acceleration

The China edition rewrites only `github.com` and `*.githubusercontent.com` download URLs. Hugging Face and other hosts are untouched, and URLs that already carry the mirror prefix are left as-is. The International edition always connects directly. The mirror can be changed through `downloads.githubProxy` in the edition configuration.

### Update check

The International edition reads the latest GitHub Release (with pre-release filtering). The China edition reads the official update manifest. Both use the same version rules, and offline installers can be used across versions.

### Data location

Both editions use the same user data directories. Switching editions neither migrates nor clears data:

- Configuration: Windows `%AppData%\Subline`, Linux `~/.config/Subline`
- Models / output: Windows `%LocalAppData%\Subline`, Linux `~/.local/share/Subline`

### UI language

The edition only sets the default language on first launch. After installation you can switch between Chinese, English and Japanese in Preferences → Language. When switching from the other edition, a stored language that belongs to the previous edition falls back to the current edition's default.

## Related files

- Edition configurations: [`subline.intl.json`](../src/Subline.App/Configuration/subline.intl.json), [`subline.cn.json`](../src/Subline.App/Configuration/subline.cn.json)
- Edition configuration loader: [`EditionService.cs`](../src/Subline.App/Services/EditionService.cs)
- Release scripts: [`release.ps1`](../scripts/release/release.ps1), [`release.sh`](../scripts/release/release.sh)
