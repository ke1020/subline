#!/usr/bin/env bash
# 按 RID 发布应用，并把对应平台的 crispasr 变体一起放进 tools/crispasr/<rid>/
# 与 publish.ps1 逻辑一一对应，供 macOS / Linux 直接使用。
#
# 用法（仓库根目录执行）：
#   bash docs/crispasr-implementation-order/scripts/publish.sh
#   bash docs/crispasr-implementation-order/scripts/publish.sh --runtimes win-x64,osx-arm64 --engine-variant cpu
#   bash docs/crispasr-implementation-order/scripts/publish.sh -c Debug --output-root /tmp/out
set -euo pipefail

CONFIGURATION="Release"
RUNTIMES="win-x64,linux-x64,osx-arm64,osx-x64"
ENGINE_VARIANT="cpu"
OUTPUT_ROOT=""

while [[ $# -gt 0 ]]; do
    case "$1" in
        -c|--configuration) CONFIGURATION="$2"; shift 2 ;;
        -r|--runtimes)      RUNTIMES="$2"; shift 2 ;;
        -e|--engine-variant|--engine) ENGINE_VARIANT="$2"; shift 2 ;;
        -o|--output-root)   OUTPUT_ROOT="$2"; shift 2 ;;
        -h|--help)
            sed -n '2,10p' "$0" | sed 's/^# \{0,1\}//'
            exit 0 ;;
        *)
            echo "未知参数：$1（用 -h 查看用法）" >&2
            exit 2 ;;
    esac
done

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../../.." && pwd)"
[[ -n "${OUTPUT_ROOT}" ]] || OUTPUT_ROOT="${REPO_ROOT}/artifacts"

PROJECT="${REPO_ROOT}/src/Subline.App/Subline.App.csproj"

IFS=',' read -r -a RID_LIST <<< "${RUNTIMES}"

for RID in "${RID_LIST[@]}"; do
    [[ -n "${RID}" ]] || continue
    OUT="${OUTPUT_ROOT}/${RID}"
    echo "== publish ${RID} -> ${OUT}"

    dotnet publish "${PROJECT}" -c "${CONFIGURATION}" -r "${RID}" \
        --self-contained true -o "${OUT}" /nologo
    if [[ $? -ne 0 ]]; then
        echo "publish 失败：${RID}" >&2
        exit 1
    fi

    # 引擎：优先取已安装到仓库 tools/crispasr/<rid>/ 的构建（离线打包时不下载）
    ENGINE_SOURCE="${REPO_ROOT}/tools/crispasr/${RID}"
    if [[ -d "${ENGINE_SOURCE}" ]]; then
        ENGINE_TARGET="${OUT}/tools/crispasr/${RID}"
        mkdir -p "${ENGINE_TARGET}"

        if [[ "${ENGINE_VARIANT}" == "all" ]]; then
            VARIANT_ROOT="${ENGINE_SOURCE}"
        else
            VARIANT_ROOT="${ENGINE_SOURCE}/${ENGINE_VARIANT}"
        fi

        if [[ -d "${VARIANT_ROOT}" ]]; then
            cp -R "${VARIANT_ROOT}/." "${ENGINE_TARGET}/"
            # 交叉打包时也要给 unix RID 的可执行位，否则产物到目标机器上跑不起来。
            case "${RID}" in
                win-*) ;;
                *) find "${ENGINE_TARGET}" -maxdepth 1 -type f -name 'crispasr*' -exec chmod +x {} + ;;
            esac
            echo "   引擎已内置：$(basename "${VARIANT_ROOT}")"
        else
            echo "   警告：未找到变体目录 ${VARIANT_ROOT}，跳过内置引擎" >&2
        fi
    else
        echo "   警告：未找到 ${ENGINE_SOURCE}，产物需首次运行时下载引擎" >&2
    fi
done

echo "完成，产物位于 ${OUTPUT_ROOT}"
