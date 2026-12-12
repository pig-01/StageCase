#!/usr/bin/env bash
# 下載 Noto Sans TC 字型（SIL OFL 1.1）供 PDF 報告嵌入。
# 字型二進位檔不進 git repo，建置前執行此腳本取得。
set -euo pipefail
cd "$(dirname "$0")/.."
FONT_DIR="src/StageCase.Gui/Fonts"
mkdir -p "$FONT_DIR"
if [ -s "$FONT_DIR/NotoSansTC-Regular.ttf" ] && [ -s "$FONT_DIR/NotoSansTC-Bold.ttf" ]; then
  echo "Fonts already present, skipping download."
  exit 0
fi
URL="https://github.com/google/fonts/raw/main/ofl/notosanstc/NotoSansTC%5Bwght%5D.ttf"
TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
echo "Downloading Noto Sans TC variable font from google/fonts..."
curl -fSL "$URL" -o "$TMP/NotoSansTC-var.ttf"
SIZE=$(stat -c%s "$TMP/NotoSansTC-var.ttf" 2>/dev/null || stat -f%z "$TMP/NotoSansTC-var.ttf")
if [ "$SIZE" -lt 1000000 ]; then echo "Downloaded font too small: $SIZE bytes" >&2; exit 1; fi
python3 -m pip install --quiet --disable-pip-version-check fonttools 2>/dev/null || true
if python3 -c "import fontTools" 2>/dev/null; then
  # Update the internal names too: PdfSharpCore caches fonts by name, not filename.
  python3 -m fontTools.varLib.instancer "$TMP/NotoSansTC-var.ttf" wght=400 --update-name-table -o "$FONT_DIR/NotoSansTC-Regular.ttf"
  python3 -m fontTools.varLib.instancer "$TMP/NotoSansTC-var.ttf" wght=700 --update-name-table -o "$FONT_DIR/NotoSansTC-Bold.ttf"
else
  echo "fonttools unavailable; using variable font for both weights."
  cp "$TMP/NotoSansTC-var.ttf" "$FONT_DIR/NotoSansTC-Regular.ttf"
  cp "$TMP/NotoSansTC-var.ttf" "$FONT_DIR/NotoSansTC-Bold.ttf"
fi
ls -lh "$FONT_DIR"/*.ttf
