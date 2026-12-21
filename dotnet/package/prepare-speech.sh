#!/usr/bin/env bash
# Stage the optional Linux speech backend from matching distro headers/libraries.
# Keep it separate from the SDK so ordinary video editing has no GGML dependency.
set -euo pipefail
source_dir=${1:?Quercus source checkout}
build=${2:?Disposable build directory}
prefix=${3:-/usr}
cmake -S "$source_dir/crates/quercus-speech" -B "$build" \
    -DCMAKE_BUILD_TYPE=Release -DCMAKE_PREFIX_PATH="$prefix" \
    -DQUERCUS_GGML_BACKENDS="${GGML_BACKENDS:-/usr/lib/ggml}"
cmake --build "$build"
ctest --test-dir "$build" --output-on-failure
cmake --install "$build" --prefix "$build/stage"
install -m755 "$prefix/lib/libwhisper.so.1" "$build/stage/lib/"
install -m644 "$prefix/share/licenses/whisper-cpp/LICENSE" "$build/stage/lib/whisper.LICENSE"
echo "QUERCUS_SPEECH_LIB=$build/stage/lib"
