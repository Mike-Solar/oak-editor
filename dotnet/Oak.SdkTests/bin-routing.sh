#!/usr/bin/env bash
set -euo pipefail
ffmpeg -v error -nostdin -f lavfi -i 'sine=frequency=440:sample_rate=48000:duration=1' -y artifacts/mono.wav
ffmpeg -v error -nostdin -f lavfi -i 'aevalsrc=0.1*sin(440*2*PI*t)|0.2*sin(880*2*PI*t):s=48000:d=1' -y artifacts/stereo.wav
ffmpeg -nostdin -v error -f lavfi -i color=blue:s=128x72:r=30:d=1 -i artifacts/stereo.wav -c:v ffv1 -c:a copy -y artifacts/av-bin.mkv
ffmpeg -nostdin -v error -f lavfi -i "aevalsrc=0|0|0|0|0|0.2*sin(440*2*PI*t):c=5.1:s=48000:d=1" -y artifacts/surround.wav
rm -f artifacts/routed.wav
timeout 40 "$1" --bin-routing "$PWD/artifacts/mono.wav" "$PWD/artifacts/stereo.wav" "$PWD/artifacts/routed.wav"
ffmpeg -nostdin -v error -i artifacts/routed.wav -f f32le - | python3 -c '
import array,sys
s=array.array("f",sys.stdin.buffer.read())
assert len(s)==96000 and max(s)>.02 and max(abs(l*.5+r) for l,r in zip(s[::2],s[1::2]))<.0002
print("ROUTED_WAVE_OK")'
