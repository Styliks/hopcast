#!/usr/bin/env bash
# HopCast - Copyright (C) 2026 Bogdan Tanas
# SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
# One step: rebuilds the AirPlay receiver (UxPlay + our patch), builds the HopCast engine, and gathers
# everything the app needs into HopCast/native. Run in the MSYS2 UCRT64 terminal:   bash build_all.sh
set -e
HERE="$(cd "$(dirname "$0")" && pwd)"
OUT="$HERE/HopCast/native"
UXPLAY="$HOME/UxPlay/build/uxplay.exe"
PREFIX="${MSYSTEM_PREFIX:-/ucrt64}"

echo "=== Preparing: build tools and libraries (skipped if you already have them) ==="
pacman -S --needed --noconfirm git mingw-w64-ucrt-x86_64-gcc mingw-w64-ucrt-x86_64-cmake mingw-w64-ucrt-x86_64-ninja \
  mingw-w64-ucrt-x86_64-pkgconf mingw-w64-ucrt-x86_64-openssl mingw-w64-ucrt-x86_64-libplist mingw-w64-ucrt-x86_64-gstreamer \
  mingw-w64-ucrt-x86_64-gst-plugins-base mingw-w64-ucrt-x86_64-ffmpeg || echo "(could not install some packages; trying to continue)"

echo "=== Step 1 of 2: the AirPlay receiver (UxPlay with our patch) ==="
bash "$HERE/host/patch_uxplay.sh"
[ -f "$UXPLAY" ] || { echo "ERROR: $UXPLAY was not built"; exit 1; }

echo
echo "=== Step 2 of 2: the HopCast engine ==="
pacman -S --needed --noconfirm mingw-w64-ucrt-x86_64-gcc mingw-w64-ucrt-x86_64-pkgconf mingw-w64-ucrt-x86_64-ffmpeg
LDD="${LDD_CMD:-$(command -v ldd)}"      # resolved now, before any PATH changes below
[ -n "$LDD" ] || { echo "ERROR: ldd not found - run this in the MSYS2 UCRT64 terminal"; exit 1; }
cd "$HERE/engine"
g++ -O2 -std=c++17 -shared hc_engine.cpp -o hc_engine.dll \
  $(pkg-config --cflags --libs libavcodec libavformat libavutil libswresample libswscale) \
  -ld3d9 -ld3d11 -ldxgi -ldxguid -luuid -lole32 -luser32 -lws2_32 -lwinmm -pthread \
  -static-libgcc -static-libstdc++

for f in hc_engine.dll "$UXPLAY"; do
  if ! "$LDD" "$f" >/dev/null 2>&1; then
    echo "ERROR: cannot read $f - the file looks damaged. Rebuild it and run this script again."
    exit 1
  fi
done

rm -rf "$OUT"
mkdir -p "$OUT"
cp hc_engine.dll "$OUT/hc_engine.dll"
cp hc_engine.dll "$OUT/hc_engine2.dll"   # a second copy for Split View: it keeps completely separate state
cp "$UXPLAY" "$OUT/uxplay.exe"

copy_deps() {   # copy every library under $PREFIX that file $1 needs
  "$LDD" "$1" 2>/dev/null | awk -v p="$PREFIX/" 'index($3, p) == 1 { print $3 }' | while read -r lib; do
    [ -f "$OUT/$(basename "$lib")" ] || cp "$lib" "$OUT/"
  done
}
for pass in 1 2 3 4 5 6 7 8; do          # libraries need other libraries: repeat until nothing new appears
  before=$(ls "$OUT" | wc -l)
  for f in "$OUT"/*.exe "$OUT"/*.dll; do [ -e "$f" ] && copy_deps "$f"; done
  after=$(ls "$OUT" | wc -l)
  [ "$before" = "$after" ] && break
done

missing=0
for f in "$OUT"/hc_engine.dll "$OUT"/uxplay.exe; do
  if ! res=$(PATH="$OUT:/c/Windows/System32:/c/Windows" "$LDD" "$f" 2>&1); then
    echo "WARNING: could not inspect $(basename "$f")"; missing=1; continue
  fi
  gone=$(echo "$res" | grep -i "not found" || true)
  if [ -n "$gone" ]; then echo "MISSING for $(basename "$f"):"; echo "$gone"; missing=1; fi
done
if [ "$missing" = 0 ]; then echo "Self-check passed: no missing DLLs."
else echo "WARNING: see the lines above - please copy them into an issue at https://github.com/Styliks/hopcast/issues"; fi
echo
echo "Done. Files: $(ls "$OUT" | wc -l)   Size: $(du -sh "$OUT" | cut -f1)"
echo "Next, in PowerShell:  cd HopCast   then   dotnet run -c Release"
