#!/usr/bin/env python3
"""下载发布包内置的 GTCRN 语音增强模型并校验 sha256。

内置模型：GTCRN 语音增强；其它模型与所有引擎都不打包。
目标布局与运行时 models 目录一致：

  enhance/gtcrn-simple/gtcrn_simple.onnx

示例：
  python scripts/release/fetch_models.py --dest tools/models
"""

from __future__ import annotations

import argparse
import hashlib
import os
import shutil
import sys
import tempfile
import urllib.request

# Windows 控制台默认是 cp1252，直接输出中文会 UnicodeEncodeError。
for stream in (sys.stdout, sys.stderr):
    if hasattr(stream, "reconfigure"):
        stream.reconfigure(encoding="utf-8", errors="replace")

REPO_ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))

GTCRN_RELATIVE = os.path.join("enhance", "gtcrn-simple", "gtcrn_simple.onnx")

# 单个文件模型：目标路径、大小、sha256、候选地址（依次尝试）。
GTCRN_SPEC = {
    "size": 535638,
    "sha256": "e77603ac0c23dac3227dd2d7135b3a585cbee2679048aecfa886657d3ae1b534",
    "urls": [
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/speech-enhancement-models/gtcrn_simple.onnx",
    ],
    "local": os.path.join(".res", "gtcrn_simple.onnx"),
}


def fail(message: str) -> "NoReturn":
    print(f"错误：{message}", file=sys.stderr)
    raise SystemExit(1)


def sha256_of(path: str) -> str:
    digest = hashlib.sha256()
    with open(path, "rb") as handle:
        for chunk in iter(lambda: handle.read(1024 * 1024), b""):
            digest.update(chunk)
    return digest.hexdigest()


def matches(path: str, expected_size: int, expected_sha256: str) -> bool:
    return (
        os.path.isfile(path)
        and os.path.getsize(path) == expected_size
        and sha256_of(path) == expected_sha256
    )


def download(url: str, destination: str, timeout: int) -> None:
    print(f"   下载：{url}")
    request = urllib.request.Request(url, headers={"User-Agent": "subline-release"})
    with urllib.request.urlopen(request, timeout=timeout) as response, open(destination, "wb") as handle:
        shutil.copyfileobj(response, handle)


def download_first(urls: list[str], destination: str, timeout: int) -> None:
    errors: list[str] = []
    for url in urls:
        try:
            download(url, destination, timeout)
            return
        except Exception as error:  # noqa: BLE001 - 记录后继续尝试镜像
            errors.append(f"{url} → {error}")
            print(f"   失败：{error}", file=sys.stderr)
    fail("所有下载地址均失败：\n" + "\n".join(errors))


def install_file(relative: str, spec: dict, dest_root: str, timeout: int) -> None:
    target = os.path.join(dest_root, relative)
    if matches(target, spec["size"], spec["sha256"]):
        print(f"已存在：{relative}")
        return

    os.makedirs(os.path.dirname(target), exist_ok=True)

    local = spec.get("local")
    if local:
        local_path = os.path.join(REPO_ROOT, local)
        if matches(local_path, spec["size"], spec["sha256"]):
            shutil.copy2(local_path, target)
            print(f"已从仓库补齐：{relative}")
            return

    with tempfile.TemporaryDirectory() as staging:
        download_file = os.path.join(staging, os.path.basename(relative))
        download_first(spec["urls"], download_file, timeout)
        actual = sha256_of(download_file)
        if actual != spec["sha256"]:
            fail(f"sha256 校验失败：{relative} 期望 {spec['sha256']}，实际 {actual}")
        shutil.move(download_file, target)

    print(f"已安装：{relative}")


def main() -> int:
    parser = argparse.ArgumentParser(description="下载并校验发布包内置模型（GTCRN）")
    parser.add_argument("--dest", default=os.path.join(REPO_ROOT, "tools", "models"),
                        help="模型根目录，默认 tools/models")
    parser.add_argument("--timeout", type=int, default=300, help="单个文件下载超时秒数")
    args = parser.parse_args()

    dest_root = os.path.abspath(args.dest)
    print(f"内置模型目标：{dest_root}")

    install_file(GTCRN_RELATIVE, GTCRN_SPEC, dest_root, args.timeout)

    print("完成：GTCRN")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
