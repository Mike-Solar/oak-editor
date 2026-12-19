#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
dir=$(mktemp -d)
trap 'rm -rf -- "$dir"' EXIT
timeout 60 "${1:-artifacts/aot/Oak.SdkTests}" --export artifacts/tone.mkv "$dir/导出" artifacts/blue.mkv
python3 check-export.py "$dir/导出"
timeout 60 "${1:-artifacts/aot/Oak.SdkTests}" --exchange artifacts/tone.mkv "$dir/剪辑 交换"
python3 check-export.py "$dir/剪辑 交换" --exchange
