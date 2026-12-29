#!/usr/bin/env bash
# 打包源代码（排除编译产物/缓存/IDE 文件）
# 用法: ./pack-source.sh [输出文件，默认 ../OpenUtau-src-日期.tar.gz]
set -euo pipefail
cd "$(dirname "$0")"

NAME="$(basename "$PWD")"
OUT="${1:-../${NAME}-src-$(date +%Y%m%d).tar.gz}"
case "$OUT" in /*) ;; *) OUT="$PWD/$OUT" ;; esac

# 先用 find 生成文件列表: 剪掉构建目录; 二进制文件仅在 runtimes/ 之外排除
find . \( -name .git -o -name bin -o -name obj -o -name publish -o -name artifacts \
  -o -name out -o -name build -o -name 'cmake-build-*' -o -name .vs -o -name .idea \
  -o -name .vscode -o -name node_modules -o -name TestResults -o -name packages \
  -o -name __pycache__ \) -prune -o -type f \
  ! -path './runtimes/*' \( -name '*.dll' -o -name '*.exe' -o -name '*.pdb' -o -name '*.so' \
  -o -name '*.dylib' -o -name '*.o' -o -name '*.a' \) -prune -o \
  -type f ! -name '*.user' ! -name '*.suo' ! -name '*.nupkg' ! -name '*.tar.gz' ! -name '*.zip' \
  -print0 | tar -czf "$OUT" --null -T - --transform "s,^\.,${NAME},"

echo "已生成: $OUT ($(du -h "$OUT" | cut -f1))"
