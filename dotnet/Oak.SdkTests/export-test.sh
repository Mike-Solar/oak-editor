#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
dir=$(mktemp -d)
trap 'rm -rf -- "$dir"' EXIT
timeout 60 "${1:-artifacts/aot/Oak.SdkTests}" --export artifacts/tone.mkv "$dir/导出"
python3 check-export.py "$dir/导出"
