#!/usr/bin/env bash
set -euo pipefail
work=$(mktemp -d "$PWD/artifacts/stills.XXXXXXXX")
trap 'rm -rf -- "$work"' EXIT
for format in png jpg bmp tiff; do
    file="$work/red.$format"
    ffmpeg -nostdin -v error -f lavfi -i color=red:s=128x72:r=25 -frames:v 1 "$file"
    "$1" --still "$file"
    # A valid frame near the end of the trimmed clip verifies the export,
    # not only the preview. Read the whole output so pipefail catches errors.
    ffmpeg -nostdin -v error -ss 1.48 -i "$file.mp4" -frames:v 1 -f rawvideo -pix_fmt rgb24 - |
        python3 -c 'import sys; p=sys.stdin.buffer.read(); assert len(p)==128*72*3 and p[0]>200 and max(p[1:3])<40'
done
ffmpeg -nostdin -v error -f lavfi -i 'color=red@0.5:s=128x72:r=25,format=rgba' -frames:v 1 "$work/alpha.png"
"$1" --still "$work/alpha.png"
