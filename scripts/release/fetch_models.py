#!/usr/bin/env python3
"""下载发布包内置的三个模型并校验 sha256。

内置模型：SenseVoice Small Q4_K、ct-transformer 标点、GTCRN 语音增强。
目标布局与运行时 models 目录一致：

  asr/sensevoice-small-q4_k/sensevoice-small-q4_k.gguf
  sherpa-onnx-punct-ct-transformer-zh-en-vocab272727-2024-04-12-int8/model.int8.onnx
  sherpa-onnx-punct-ct-transformer-zh-en-vocab272727-2024-04-12-int8/tokens.json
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
import tarfile
import tempfile
import urllib.request

# Windows 控制台默认是 cp1252，直接输出中文会 UnicodeEncodeError。
for stream in (sys.stdout, sys.stderr):
    if hasattr(stream, "reconfigure"):
        stream.reconfigure(encoding="utf-8", errors="replace")

REPO_ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))

PUNCT_DIR = "sherpa-onnx-punct-ct-transformer-zh-en-vocab272727-2024-04-12-int8"

# 单个文件模型：目标路径、大小、sha256、候选地址（依次尝试）。
FILES = {
    os.path.join("asr", "sensevoice-small-q4_k", "sensevoice-small-q4_k.gguf"): {
        "size": 135553632,
        "sha256": "8a41cfd32e6fd8f5ca330e2425e87bfbed128b42779b40dcc5d100040ec63cc9",
        "urls": [
            "https://huggingface.co/cstr/sensevoice-small-GGUF/resolve/main/sensevoice-small-q4_k.gguf?download=true",
            "https://hf-mirror.com/cstr/sensevoice-small-GGUF/resolve/main/sensevoice-small-q4_k.gguf?download=true",
        ],
        "local": None,
    },
    os.path.join("enhance", "gtcrn-simple", "gtcrn_simple.onnx"): {
        "size": 535638,
        "sha256": "e77603ac0c23dac3227dd2d7135b3a585cbee2679048aecfa886657d3ae1b534",
        "urls": [
            "https://github.com/k2-fsa/sherpa-onnx/releases/download/speech-enhancement-models/gtcrn_simple.onnx",
        ],
        "local": os.path.join(".res", "gtcrn_simple.onnx"),
    },
}

# 归档模型：下载 tar.bz2 后只取需要的两个文件。
PUNCT_ARCHIVE = {
    "urls": [
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/punctuation-models/"
        f"{PUNCT_DIR}.tar.bz2",
    ],
    "files": {
        "model.int8.onnx": {
            "size": 75519198,
            "sha256": "65a3fb9f5ad7bfb96bf69e0dc4481df97f6ee60513c1d94ce981ba6effd524b1",
        },
        "tokens.json": {
            "size": 4207480,
            "sha256": "c960ab87bccea4aa15cf49a59f71973c2c330b46668048cd8da253749ec71ee3",
        },
    },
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


def install_punct(dest_root: str, timeout: int) -> None:
    target_dir = os.path.join(dest_root, PUNCT_DIR)
    pending = {
        name: spec
        for name, spec in PUNCT_ARCHIVE["files"].items()
        if not matches(os.path.join(target_dir, name), spec["size"], spec["sha256"])
    }
    if not pending:
        print(f"已存在：{PUNCT_DIR}")
        return

    with tempfile.TemporaryDirectory() as staging:
        archive = os.path.join(staging, f"{PUNCT_DIR}.tar.bz2")
        download_first(PUNCT_ARCHIVE["urls"], archive, timeout)

        extracted = os.path.join(staging, "extracted")
        os.makedirs(extracted)
        with tarfile.open(archive) as bundle:
            try:
                bundle.extractall(extracted, filter="data")
            except TypeError:
                bundle.extractall(extracted)

        os.makedirs(target_dir, exist_ok=True)
        for name, spec in pending.items():
            source = find_file(extracted, name)
            if not source:
                fail(f"归档中找不到 {name}")
            actual = sha256_of(source)
            if actual != spec["sha256"]:
                fail(f"sha256 校验失败：{name} 期望 {spec['sha256']}，实际 {actual}")
            shutil.copy2(source, os.path.join(target_dir, name))
            print(f"已安装：{os.path.join(PUNCT_DIR, name)}")


def find_file(root: str, name: str) -> str | None:
    for directory, _, files in os.walk(root):
        if name in files:
            return os.path.join(directory, name)
    return None


def main() -> int:
    parser = argparse.ArgumentParser(description="下载并校验发布包内置模型")
    parser.add_argument("--dest", default=os.path.join(REPO_ROOT, "tools", "models"),
                        help="模型根目录，默认 tools/models")
    parser.add_argument("--timeout", type=int, default=300, help="单个文件下载超时秒数")
    args = parser.parse_args()

    dest_root = os.path.abspath(args.dest)
    print(f"内置模型目标：{dest_root}")

    for relative, spec in FILES.items():
        install_file(relative, spec, dest_root, args.timeout)

    install_punct(dest_root, args.timeout)

    print("完成：SenseVoice Small Q4 / ct-transformer / GTCRN")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
