#!/usr/bin/env bash
# Publish Callspire.Service (self-contained) for embedding in Callspire.app.
# Run on macOS with the .NET 10 SDK. Default arch: arm64.
set -euo pipefail
HERE="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$HERE/../.." && pwd)"
ARCH="${1:-arm64}"
CONFIG="${2:-Release}"
case "$ARCH" in
  arm64|aarch64) RID="osx-arm64" ;;
  x86_64|amd64|x64) RID="osx-x64" ;;
  *) RID="osx-${ARCH}" ;;
esac
OUT="$ROOT/publish/macos/Service"
STAGING="$(mktemp -d)"
trap 'rm -rf "$STAGING"' EXIT
echo "Publishing Callspire.Service ($RID $CONFIG) → $OUT"
dotnet publish "$ROOT/Callspire.Service/Callspire.Service.csproj" \
  -c "$CONFIG" -r "$RID" --self-contained true \
  -p:PublishSingleFile=false -p:PublishTrimmed=false \
  -o "$STAGING"
mkdir -p "$OUT"
rsync -a --delete "$STAGING/" "$OUT/"
echo "OK: $OUT/Callspire.Service"
