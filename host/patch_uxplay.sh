#!/usr/bin/env bash
# HopCast - Copyright (C) 2026 Bogdan Tanas
# SPDX-License-Identifier: GPL-3.0-or-later (see the LICENSE file)
# Updates your UxPlay to the exact version the patch was made for, adds the -vout option,
# and rebuilds. Run in the MSYS2 UCRT64 terminal:   bash patch_uxplay.sh
set -e
HERE="$(cd "$(dirname "$0")" && pwd)"
[ -d ~/UxPlay/.git ] || git clone https://github.com/FDH2/UxPlay ~/UxPlay   # first run: fetch UxPlay
cd ~/UxPlay
git fetch origin
git checkout -f 48f5ce4
rm -f vout.h vout_proto.h
git apply --check "$HERE/uxplay_vout.patch"
git apply "$HERE/uxplay_vout.patch"
mkdir -p build
cd build
cmake .. -G Ninja
ninja
echo
echo "Built: $(pwd)/uxplay.exe  (or ./uxplay on Linux)"
