#!/usr/bin/env bash
# macOS 分发前的签名 / 去隔离属性 / 公证辅助脚本（在 macOS 上执行）
#
# 用法：
#   ./sign-macos.sh <app 目录或 .app 包> <Developer ID 证书名>
set -euo pipefail

TARGET="${1:?需要传入 app 目录或 .app 包}"
IDENTITY="${2:?需要传入 Developer ID Application 证书名}"

# 1. 去掉下载引擎时带上的隔离属性，否则 Gatekeeper 会拦截子进程
find "$TARGET" -name 'crispasr*' -type f -print0 | while IFS= read -r -d '' f; do
  chmod +x "$f"
  xattr -d com.apple.quarantine "$f" 2>/dev/null || true
done

# 2. 对整个包签名（深签名，包含内嵌的引擎二进制）
codesign --force --deep --options runtime --timestamp \
  --sign "$IDENTITY" "$TARGET"

codesign --verify --deep --strict --verbose=2 "$TARGET"

# 3. 公证（需已配置 notarytool 凭据 profile）
# xcrun notarytool submit "$TARGET" --keychain-profile subline-notary --wait
# xcrun stapler staple "$TARGET"

echo "签名完成：$TARGET"
echo "提示：公证与装订步骤已注释，按需取消注释。"
