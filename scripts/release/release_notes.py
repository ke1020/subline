#!/usr/bin/env python3
"""生成 GitHub Release 说明。

默认只展示英文的版本推荐与详情链接；更新日志与中文说明放进 <details> 折叠。
用法：
  python scripts/release/release_notes.py \
    --version 0.1.0 \
    --docs-url https://github.com/ke1020/subline/blob/v0.1.0/docs/editions.md \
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


def build_notes(version: str, docs_url: str, changelog_section: str) -> str:
    return f"""## Which edition should I use?

- **International edition** (`intl`) — recommended for users outside mainland China. Updates are checked against GitHub Releases.
- **China edition** (`cn`) — recommended for users in mainland China. GitHub downloads go through a mirror and updates are checked against Gitee.

Both editions have identical features. They differ only in download mirrors, the update channel and the default UI language. See the [full edition comparison]({docs_url}) for details.

Pick the asset that matches your platform and the `intl` / `cn` suffix in its filename.

<details>
<summary>Changelog / 更新日志</summary>

{changelog_section}

</details>

<details>
<summary>中文说明</summary>

**版本推荐**

- 中国大陆用户：建议下载文件名带 `cn` 的中国版。GitHub 下载自动走镜像，更新检查走 Gitee，默认界面为简体中文。
- 其他地区用户：建议下载文件名带 `intl` 的国际版。更新检查走 GitHub Releases，默认界面为英文。

两个版本功能完全一致，仅下载镜像、更新通道与默认界面语言不同，详情见 [版本区别文档]({docs_url})。

当前版本：`{version}`。更新日志见上方折叠区。

</details>
"""


def main() -> int:
    parser = argparse.ArgumentParser(description="生成 GitHub Release 说明")
    parser.add_argument("--version", required=True, help="版本号，如 0.1.0")
    parser.add_argument("--docs-url", required=True, help="版本区别文档的公开链接")
    parser.add_argument("--changelog", default=os.path.join(REPO_ROOT, "CHANGELOG.md"))
    parser.add_argument("--output", required=True)
    args = parser.parse_args()

    with open(args.changelog, encoding="utf-8") as handle:
        changelog = handle.read()

    section = extract_version_section(changelog, args.version)
    notes = build_notes(args.version, args.docs_url, section)

    with open(args.output, "w", encoding="utf-8", newline="\n") as handle:
        handle.write(notes)

    print(f"已生成 Release 说明：{args.output}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
