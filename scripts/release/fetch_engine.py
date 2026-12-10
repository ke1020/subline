#!/usr/bin/env python3
"""按引擎清单下载对应 RID / 变体的构建，校验 sha256 后解压到目标目录。

清单来源：src/Subline.Ai/Engine/engines.<engine>.json
目标布局：<dest>/ 下直接是可执行文件（与 EngineLocator 的 tools/<engine>/<rid>/<variant>/ 对齐）。

示例：
  python scripts/release/fetch_engine.py --engine crispasr --rid linux-x64 --variant cpu \
      --dest tools/crispasr/linux-x64/cpu
"""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import sys
import tarfile
import tempfile
import urllib.request
import zipfile

REPO_ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))

# 各引擎发布包里主可执行文件名（与 EngineSpecs 保持一致）。
EXECUTABLES = {
    "crispasr": "crispasr",
    "audiocpp": "audiocpp_server",
    "llamacpp": "llama-server",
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


def pick_asset(manifest: dict, rid: str, variant: str) -> dict:
    assets = (manifest.get("assets") or {}).get(rid) or []
    if not assets:
        fail(f"清单缺少 RID {rid} 的构建")

    for asset in assets:
        if asset.get("variant") == variant:
            return asset

    fallback = assets[0]
    print(
        f"警告：{rid} 没有变体 {variant}，回退到 {fallback.get('variant')}",
        file=sys.stderr,
    )
    return fallback


def download(url: str, destination: str, timeout: int) -> None:
    request = urllib.request.Request(url, headers={"User-Agent": "subline-release"})
    with urllib.request.urlopen(request, timeout=timeout) as response, open(destination, "wb") as handle:
        shutil.copyfileobj(response, handle)


def extract(archive: str, destination: str) -> None:
    with tempfile.TemporaryDirectory() as staging:
        if zipfile.is_zipfile(archive):
            with zipfile.ZipFile(archive) as bundle:
                bundle.extractall(staging)
        elif tarfile.is_tarfile(archive):
            with tarfile.open(archive) as bundle:
                try:
                    bundle.extractall(staging, filter="data")
                except TypeError:
                    bundle.extractall(staging)
        else:
            fail(f"不认识的归档格式：{archive}")

        # 发布包通常套一层顶层目录，解开后把内容平铺到目标目录。
        entries = [entry for entry in os.listdir(staging)]
        root = staging
        if len(entries) == 1 and os.path.isdir(os.path.join(staging, entries[0])):
            root = os.path.join(staging, entries[0])

        os.makedirs(destination, exist_ok=True)
        for entry in os.listdir(root):
            source = os.path.join(root, entry)
            target = os.path.join(destination, entry)
            if os.path.isdir(source):
                shutil.copytree(source, target, dirs_exist_ok=True)
            else:
                shutil.copy2(source, target)


def main() -> int:
    parser = argparse.ArgumentParser(description="下载并校验引擎构建")
    parser.add_argument("--engine", default="crispasr", choices=sorted(EXECUTABLES))
    parser.add_argument("--rid", required=True, help="目标 RID，如 win-x64 / linux-x64")
    parser.add_argument("--variant", default="cpu", help="优先变体；缺失时回退到该 RID 的第一个构建")
    parser.add_argument("--manifest", help="清单路径；默认按引擎取 src/Subline.Ai/Engine/engines.<engine>.json")
    parser.add_argument("--dest", required=True, help="解压目标目录（变体目录）")
    parser.add_argument("--timeout", type=int, default=120, help="下载超时秒数")
    args = parser.parse_args()

    manifest_path = args.manifest or os.path.join(
        REPO_ROOT, "src", "Subline.Ai", "Engine", f"engines.{args.engine}.json"
    )
    if not os.path.isfile(manifest_path):
        fail(f"找不到清单：{manifest_path}")

    with open(manifest_path, encoding="utf-8") as handle:
        manifest = json.load(handle)

    asset = pick_asset(manifest, args.rid, args.variant)
    expected = (asset.get("sha256") or "").lower()
    if not expected:
        fail(f"{asset.get('file')} 未提供 sha256，拒绝无校验安装")

    version = manifest.get("version") or ""
    url = (manifest.get("baseUrl") or "").format(version=version, file=asset.get("file"))
    if not url.startswith(("http://", "https://")):
        fail(f"清单 baseUrl 不是 http(s) 地址：{url}")

    print(f"引擎: {args.engine} / {args.rid} / {asset.get('variant')}")
    print(f"地址: {url}")

    with tempfile.TemporaryDirectory() as staging:
        archive = os.path.join(staging, os.path.basename(asset.get("file") or "engine.pkg"))
        download(url, archive, args.timeout)

        actual = sha256_of(archive)
        if actual != expected:
            fail(f"sha256 校验失败：期望 {expected}，实际 {actual}")
        print("sha256: ok")

        extract(archive, os.path.abspath(args.dest))

    # zip 不保留执行位；POSIX 下补齐主可执行文件。
    executable = EXECUTABLES[args.engine]
    executable_path = os.path.join(os.path.abspath(args.dest), executable)
    if os.path.isfile(executable_path):
        os.chmod(executable_path, 0o755)

    print(f"已安装: {os.path.abspath(args.dest)}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
