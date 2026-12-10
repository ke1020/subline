#!/usr/bin/env bash
# 构建 Linux 发布包（.deb / .rpm）：内置三个模型，不内置任何引擎。
#
# 用法（仓库根目录执行）：
#   bash scripts/release/release.sh
#   bash scripts/release/release.sh --version 0.2.0 --edition cn
#   bash scripts/release/release.sh --formats deb      # 只出 deb
#   bash scripts/release/release.sh --models-dir D:/models
#
# 依赖：dotnet 10 SDK、dpkg-deb（dpkg-dev）、rpmbuild（rpm / rpm-build）。
# 产物：artifacts/linux/subline[-cn]_<version>_<arch>.deb、subline[-cn]-<version>-1.<arch>.rpm
set -euo pipefail

VERSION=""
EDITION="intl"
RUNTIME="linux-x64"
MODELS_DIR=""
OUTPUT_ROOT=""
FORMATS="deb,rpm"
MAINTAINER="抠丁客 <6298387@qq.com>"
HOMEPAGE=""

usage() {
    sed -n '2,11p' "$0" | sed 's/^# \{0,1\}//'
    exit 0
}

die() {
    echo "错误：$*" >&2
    exit 1
}

while [[ $# -gt 0 ]]; do
    case "$1" in
        --version)        VERSION="${2:?}"; shift 2 ;;
        --edition)        EDITION="${2:?}"; shift 2 ;;
        --runtime)        RUNTIME="${2:?}"; shift 2 ;;
        --models-dir)     MODELS_DIR="${2:?}"; shift 2 ;;
        --output-root)    OUTPUT_ROOT="${2:?}"; shift 2 ;;
        --formats)        FORMATS="${2:?}"; shift 2 ;;
        --maintainer)     MAINTAINER="${2:?}"; shift 2 ;;
        -h|--help)        usage ;;
        *)                die "未知参数：$1（-h 查看用法）" ;;
    esac
done

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
REPO_ROOT="$(cd "${SCRIPT_DIR}/../.." && pwd)"
PROJECT="${REPO_ROOT}/src/Subline.App/Subline.App.csproj"

[[ -n "${VERSION}" ]] || VERSION="$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' "${PROJECT}" | head -n1)"
[[ -n "${VERSION}" ]] || die "无法从 ${PROJECT} 读取 <Version>"
[[ "${VERSION}" =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || die "版本号必须是 X.Y.Z：${VERSION}"

case "${EDITION}" in
    intl) HOMEPAGE="https://www.xkapp.dev/" ;;
    cn)   HOMEPAGE="https://www.xkapps.cn/" ;;
    *)    die "edition 只能是 intl / cn：${EDITION}" ;;
esac

case "${RUNTIME}" in
    linux-x64)   ARCH_DEB="amd64";  ARCH_RPM="x86_64" ;;
    linux-arm64) ARCH_DEB="arm64";  ARCH_RPM="aarch64" ;;
    *)           die "仅支持 linux-x64 / linux-arm64：${RUNTIME}" ;;
esac

# 两个发行版可共存于同一 Release：中国版用独立包名，避免 deb / rpm 互相覆盖。
PKG_NAME="subline"
if [[ "${EDITION}" == "cn" ]]; then PKG_NAME="subline-cn"; fi

[[ -n "${OUTPUT_ROOT}" ]] || OUTPUT_ROOT="${REPO_ROOT}/artifacts"
# rpmbuild 的 %install 会在 BUILD 子目录里执行，相对路径会失效，统一转成绝对路径。
mkdir -p "${OUTPUT_ROOT}"
OUTPUT_ROOT="$(cd "${OUTPUT_ROOT}" && pwd)"

STAGE="${OUTPUT_ROOT}/stage/${RUNTIME}-${EDITION}"
INSTALL="${OUTPUT_ROOT}/install/${RUNTIME}-${EDITION}"
LINUX_OUT="${OUTPUT_ROOT}/linux"

echo "== 发布 Subline ${VERSION}（${EDITION} / ${RUNTIME}）"
rm -rf "${STAGE}" "${INSTALL}"
mkdir -p "${STAGE}" "${INSTALL}"

if ! dotnet publish "${PROJECT}" \
    -c Release \
    -r "${RUNTIME}" \
    --self-contained true \
    -o "${STAGE}" \
    -p:SublineEdition="${EDITION}" \
    -p:Version="${VERSION}" \
    -p:DebugType=None \
    -p:DebugSymbols=false \
    -v minimal; then
    die "dotnet publish 失败：${RUNTIME}"
fi

# 发布包必须带许可与第三方声明，缺一不可。
for name in LICENSE NOTICE THIRD-PARTY-NOTICES.txt; do
    [[ -f "${STAGE}/${name}" ]] || die "发布产物缺少 ${name}（许可合规检查失败）"
done
[[ -d "${STAGE}/licenses" ]] || die "发布产物缺少 licenses/（许可合规检查失败）"
[[ -f "${STAGE}/Subline" ]] || die "发布产物缺少 Subline 可执行文件"

# 内置模型：SenseVoice Small Q4、ct-transformer 标点、GTCRN；其它模型与引擎都不打包。
[[ -n "${MODELS_DIR}" ]] || MODELS_DIR="${REPO_ROOT}/tools/models"
MODELS_TARGET="${STAGE}/models"
mkdir -p "${MODELS_TARGET}"
if [[ -d "${MODELS_DIR}" ]]; then
    cp -a "${MODELS_DIR}/." "${MODELS_TARGET}/"
else
    echo "   警告：未找到 ${MODELS_DIR}，发布包将不含内置模型" >&2
fi

# GTCRN 只有单个文件，仓库里已有一份时直接补齐，避免重复存放。
GTCRN_TARGET="${MODELS_TARGET}/enhance/gtcrn-simple/gtcrn_simple.onnx"
if [[ ! -f "${GTCRN_TARGET}" && -f "${REPO_ROOT}/.res/gtcrn_simple.onnx" ]]; then
    mkdir -p "$(dirname "${GTCRN_TARGET}")"
    cp -a "${REPO_ROOT}/.res/gtcrn_simple.onnx" "${GTCRN_TARGET}"
fi

MISSING_MODELS=()
for name in \
    "asr/sensevoice-small-q4_k/sensevoice-small-q4_k.gguf" \
    "sherpa-onnx-punct-ct-transformer-zh-en-vocab272727-2024-04-12-int8/model.int8.onnx" \
    "sherpa-onnx-punct-ct-transformer-zh-en-vocab272727-2024-04-12-int8/tokens.json" \
    "enhance/gtcrn-simple/gtcrn_simple.onnx"; do
    [[ -f "${MODELS_TARGET}/${name}" ]] || MISSING_MODELS+=("${name}")
done
if [[ ${#MISSING_MODELS[@]} -gt 0 ]]; then
    echo "   警告：内置模型不完整，缺少：${MISSING_MODELS[*]}" >&2
else
    echo "   模型已内置：SenseVoice Small Q4 / ct-transformer / GTCRN"
fi

# ---------- 安装树（deb / rpm 共用） ----------
mkdir -p \
    "${INSTALL}/opt/subline" \
    "${INSTALL}/usr/bin" \
    "${INSTALL}/usr/share/applications" \
    "${INSTALL}/usr/share/doc/${PKG_NAME}"

cp -a "${STAGE}/." "${INSTALL}/opt/subline/"
ln -sfn /opt/subline/Subline "${INSTALL}/usr/bin/subline"
install -D -m 0644 "${SCRIPT_DIR}/linux/subline.desktop" "${INSTALL}/usr/share/applications/subline.desktop"

# hicolor 图标：沿用仓库里已有的品牌图，512 用 app.png。
install -D -m 0644 "${REPO_ROOT}/src/Subline.App/Assets/brand-32.png"  "${INSTALL}/usr/share/icons/hicolor/32x32/apps/subline.png"
install -D -m 0644 "${REPO_ROOT}/src/Subline.App/Assets/brand-48.png"  "${INSTALL}/usr/share/icons/hicolor/48x48/apps/subline.png"
install -D -m 0644 "${REPO_ROOT}/src/Subline.App/Assets/brand-64.png"  "${INSTALL}/usr/share/icons/hicolor/64x64/apps/subline.png"
install -D -m 0644 "${REPO_ROOT}/src/Subline.App/Assets/brand-128.png" "${INSTALL}/usr/share/icons/hicolor/128x128/apps/subline.png"
install -D -m 0644 "${REPO_ROOT}/src/Subline.App/Assets/app.png"       "${INSTALL}/usr/share/icons/hicolor/512x512/apps/subline.png"

# Debian 要求 /usr/share/doc/<pkg>/copyright；同时保留完整第三方声明。
{
    echo "Format: https://www.debian.org/doc/packaging-manuals/copyright-format/1.0/"
    echo "Upstream-Name: Subline"
    echo "Source: https://github.com/ke1020/Subline"
    echo
    echo "Files: *"
    echo "Copyright: 2026 Subline contributors"
    echo "License: Apache-2.0"
    echo
    sed -e 's/^$/./' -e 's/^/ /' "${REPO_ROOT}/LICENSE"
} > "${INSTALL}/usr/share/doc/${PKG_NAME}/copyright"
install -m 0644 "${REPO_ROOT}/NOTICE" "${INSTALL}/usr/share/doc/${PKG_NAME}/NOTICE"
install -m 0644 "${REPO_ROOT}/THIRD-PARTY-NOTICES.txt" "${INSTALL}/usr/share/doc/${PKG_NAME}/THIRD-PARTY-NOTICES.txt"
cp -a "${REPO_ROOT}/licenses" "${INSTALL}/usr/share/doc/${PKG_NAME}/licenses"

mkdir -p "${LINUX_OUT}"

build_deb() {
    command -v dpkg-deb >/dev/null 2>&1 || die "缺少 dpkg-deb（Debian/Ubuntu 安装 dpkg-dev）"

    local root="${OUTPUT_ROOT}/deb/${RUNTIME}-${EDITION}"
    local size_kb
    rm -rf "${root}"
    mkdir -p "${root}/DEBIAN"
    cp -a "${INSTALL}/." "${root}/"
    size_kb="$(du -sk "${INSTALL}" | cut -f1)"

    cat > "${root}/DEBIAN/control" <<EOF
Package: ${PKG_NAME}
Version: ${VERSION}
Section: video
Priority: optional
Architecture: ${ARCH_DEB}
Maintainer: ${MAINTAINER}
Installed-Size: ${size_kb}
Depends: libc6, libgcc-s1 | libgcc1, libgssapi-krb5-2, libstdc++6, libx11-6, libxrandr2, libxi6, libxcursor1, libxinerama1, libgl1, libfontconfig1, libfreetype6, libdbus-1-3 | libdbus-1-3t64, libicu70 | libicu72 | libicu74 | libicu75 | libicu76, libssl3 | libssl3t64 | libssl1.1, zlib1g
Recommends: ffmpeg
Homepage: ${HOMEPAGE}
Description: Subtitle extraction, translation and dubbing desktop app
 Subline is a desktop subtitle workbench built with Avalonia and .NET.
 It extracts, translates, edits and dubs subtitles with local engines.
EOF

    cat > "${root}/DEBIAN/postinst" <<'EOF'
#!/bin/sh
set -e
if command -v update-desktop-database >/dev/null 2>&1; then update-desktop-database -q /usr/share/applications || true; fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || true; fi
exit 0
EOF
    cat > "${root}/DEBIAN/postrm" <<'EOF'
#!/bin/sh
set -e
if command -v update-desktop-database >/dev/null 2>&1; then update-desktop-database -q /usr/share/applications || true; fi
exit 0
EOF
    chmod 0755 "${root}/DEBIAN/postinst" "${root}/DEBIAN/postrm"

    dpkg-deb --build --root-owner-group "${root}" "${LINUX_OUT}/${PKG_NAME}_${VERSION}_${ARCH_DEB}.deb"
}

build_rpm() {
    command -v rpmbuild >/dev/null 2>&1 || die "缺少 rpmbuild（Debian/Ubuntu 安装 rpm，Fedora 安装 rpm-build）"

    local top="${OUTPUT_ROOT}/rpmbuild/${RUNTIME}-${EDITION}"
    rm -rf "${top}"
    mkdir -p "${top}"/{BUILD,RPMS,SOURCES,SPECS,BUILDROOT}

    cat > "${top}/SPECS/subline.spec" <<EOF
Name:           ${PKG_NAME}
Version:        ${VERSION}
Release:        1%{?dist}
Summary:        Subtitle extraction, translation and dubbing desktop app
License:        Apache-2.0
URL:            ${HOMEPAGE}
Vendor:         Subline contributors
BuildArch:      ${ARCH_RPM}
AutoReqProv:    no
Requires:       glibc, libgcc, libstdc++, krb5-libs, libX11, libXrandr, libXi, libXcursor, libXinerama, mesa-libGL, fontconfig, freetype, libicu, openssl-libs, zlib, dbus-libs
Recommends:     ffmpeg

%description
Subline is a desktop subtitle workbench built with Avalonia and .NET.
It extracts, translates, edits and dubs subtitles with local engines.

%install
rm -rf %{buildroot}
mkdir -p %{buildroot}
cp -a "%{installroot}/." "%{buildroot}/"

%files
%defattr(-,root,root,-)
/opt/subline
/usr/bin/subline
/usr/share/applications/subline.desktop
/usr/share/icons/hicolor/32x32/apps/subline.png
/usr/share/icons/hicolor/48x48/apps/subline.png
/usr/share/icons/hicolor/64x64/apps/subline.png
/usr/share/icons/hicolor/128x128/apps/subline.png
/usr/share/icons/hicolor/512x512/apps/subline.png
/usr/share/doc/${PKG_NAME}

%post
if command -v update-desktop-database >/dev/null 2>&1; then update-desktop-database -q /usr/share/applications || :; fi
if command -v gtk-update-icon-cache >/dev/null 2>&1; then gtk-update-icon-cache -q -t -f /usr/share/icons/hicolor || :; fi

%postun
if command -v update-desktop-database >/dev/null 2>&1; then update-desktop-database -q /usr/share/applications || :; fi
EOF

    rpmbuild -bb --define "_topdir ${top}" --define "installroot ${INSTALL}" "${top}/SPECS/subline.spec"
    cp "${top}"/RPMS/*/*.rpm "${LINUX_OUT}/"
}

if [[ ",${FORMATS}," == *",deb,"* ]]; then
    build_deb
fi
if [[ ",${FORMATS}," == *",rpm,"* ]]; then
    build_rpm
fi

# 每个产物旁放一份 sha256，CI 汇总成 SHA256SUMS.txt。
for artifact in "${LINUX_OUT}"/*.deb "${LINUX_OUT}"/*.rpm; do
    [[ -f "${artifact}" ]] || continue
    (cd "$(dirname "${artifact}")" && sha256sum "$(basename "${artifact}")" > "$(basename "${artifact}").sha256")
done

echo "完成，产物位于 ${LINUX_OUT}"
