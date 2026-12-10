#!/usr/bin/env python3
"""生成 GitHub Release 说明。

默认只展示英文的版本推荐与详情链接；更新日志与中文说明放进 <details> 折叠。
用法：
  python scripts/release/release_notes.py \
    --version 0.1.0 \
    --docs-url https://github.com/ke1020/subline/blob/v0.1.0/docs/editions.md \
    --docs-url-en https://github.com/ke1020/subline/blob/v0.1.0/docs/editions.en.md \
    --output release-notes.md
"""

from __future__ import annotations

import argparse
import os
import re
import sys

REPO_ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))

# Windows 控制台默认是 cp1252，直接输出中文会 UnicodeEncodeError。
for stream in (sys.stdout, sys.stderr):
    if hasattr(stream, "reconfigure"):
        stream.reconfigure(encoding="utf-8", errors="replace")


def extract_version_section(changelog: str, version: str) -> str:
    """取出 CHANGELOG 中指定版本的段落；找不到时返回去掉一级标题的全文。"""
    heading = re.compile(rf"^##\s*\[?{re.escape(version)}\]?.*$", re.MULTILINE)
    match = heading.search(changelog)
    if not match:
        print(f"警告：CHANGELOG 中找不到 {version} 段落，使用全文", file=sys.stderr)
        return re.sub(r"^#\s+.*\n+", "", changelog, count=1).strip()

    next_heading = re.compile(r"^##\s", re.MULTILINE).search(changelog, match.end())
    end = next_heading.start() if next_heading else len(changelog)
    return changelog[match.start():end].strip()


def build_notes(
    version: str,
    docs_url: str,
    docs_url_en: str,
    changelog_section: str,
    changelog_section_en: str,
) -> str:
    return f"""## Which edition should I use?

- **International edition** (`intl`) — recommended for users outside mainland China. Distributed through GitHub Releases.
- **China edition** (`cn`) — recommended for users in mainland China. Distributed through Quark and Baidu Netdisk (links on the official download page).

Both editions have identical features. They differ only in distribution channels, the update channel and the default UI language. See the [full edition comparison]({docs_url_en}) for details.

Both editions are attached to this release. China edition users can also download from Quark or Baidu Netdisk.

<details>
<summary>Changelog</summary>

{changelog_section_en}

</details>

<details>
<summary>中文说明</summary>

**版本推荐**

- 中国大陆用户：建议下载文件名带 `cn` 的中国版。安装包与模型、运行时离线包从官网下载页的夸克网盘 / 百度网盘获取，默认界面为简体中文。
- 其他地区用户：建议下载文件名带 `intl` 的国际版。安装包与模型、运行时从 GitHub Releases 获取，默认界面为英文。

两个版本功能完全一致，仅分发渠道、更新通道与默认界面语言不同，详情见 [版本区别文档]({docs_url})。两个版本均可在本页下载，中国用户也可使用网盘渠道。

**更新日志**

{changelog_section}

当前版本：`{version}`。

</details>
"""


def main() -> int:
    parser = argparse.ArgumentParser(description="生成 GitHub Release 说明")
    parser.add_argument("--version", required=True, help="版本号，如 0.1.0")
    parser.add_argument("--docs-url", required=True, help="中文版本区别文档的公开链接")
    parser.add_argument("--docs-url-en", required=True, help="英文版本区别文档的公开链接")
    parser.add_argument("--changelog", default=os.path.join(REPO_ROOT, "CHANGELOG.md"))
    parser.add_argument("--changelog-en", default=os.path.join(REPO_ROOT, "CHANGELOG.en.md"))
    parser.add_argument("--output", required=True)
    args = parser.parse_args()

    with open(args.changelog, encoding="utf-8") as handle:
        changelog = handle.read()
    with open(args.changelog_en, encoding="utf-8") as handle:
        changelog_en = handle.read()

    section = extract_version_section(changelog, args.version)
    section_en = extract_version_section(changelog_en, args.version)
    notes = build_notes(args.version, args.docs_url, args.docs_url_en, section, section_en)

    with open(args.output, "w", encoding="utf-8", newline="\n") as handle:
        handle.write(notes)

    print(f"已生成 Release 说明：{args.output}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
