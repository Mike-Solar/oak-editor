#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
sdk=$(realpath "${1:-artifacts/aot/Oak.SdkTests}")
cli=$(realpath "${2:?Specify the reference Rust oak-cli}")
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
cp artifacts/tone.mkv "$work/red.mkv"
cp artifacts/blue.mkv "$work/blue.mkv"
export HOME="$work" XDG_DATA_HOME="$work/data" XDG_CONFIG_HOME="$work/config" XDG_CACHE_HOME="$work/cache"
timeout 45 "$sdk" --rust-parity "$work"
env -u LD_LIBRARY_PATH timeout 45 "$cli" render "$work/剪辑.ove" 0 1 "$work/old"
python3 - "$work" <<'PY'
from pathlib import Path
import sys
import struct
import wave

base = Path(sys.argv[1])
frames = (base / "frames.rgb").read_bytes()
frame_size = 64 * 32 * 3
if len(frames) != 30 * frame_size:
    raise SystemExit("Unexpected frame count")
if sorted(p.name for p in (base / "old").glob("frame_*.ppm")) != [f"frame_{i:05}.ppm" for i in range(30)]:
    raise SystemExit("Unexpected Rust frame set")
for i in range(30):
    ppm = (base / "old" / f"frame_{i:05}.ppm").read_bytes()
    rgb = frames[i*frame_size:(i+1)*frame_size]
    if ppm != b"P6\n64 32\n255\n" + rgb:
        raise SystemExit(f"Frame mismatch at {i}: {ppm[:22]!r} vs {rgb[:6]!r}")
    expected = 0 if i < 15 else 2
    if (i < 3 and any(rgb)) or (i >= 3 and rgb[expected] < rgb[2 - expected] + 50):
        raise SystemExit(f"Unexpected frame at {i}")
with wave.open(str(base / "old/audio.wav")) as wav:
    pcm = (base / "mix.s16").read_bytes()
    if (wav.getnframes(), wav.getframerate(), wav.getnchannels(), wav.getsampwidth()) != (48000, 48000, 2, 2):
        raise SystemExit("Unexpected WAV format")
    if pcm != wav.readframes(48000) or any(pcm[:19200]) or not any(pcm[19200:]):
        raise SystemExit("Audio mismatch or invalid fixture")
    samples = [left for left, right in struct.iter_unpack("<hh", pcm)]
    for start, hz in ((4800, 440), (24000, 880)):
        segment = samples[start:start + 9600]
        rises = sum(a <= 0 < b for a, b in zip(segment, segment[1:]))
        if abs(rises - hz // 5) > 1:
            raise SystemExit(f"Unexpected tone at {start}: {rises} cycles")
print("RUST_PARITY_OK frames=30 samples=48000 channels=2")
PY
