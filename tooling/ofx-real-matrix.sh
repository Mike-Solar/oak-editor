#!/usr/bin/env bash
# Opt-in Linux verification of locally installed native code.
set -euo pipefail
cd "$(dirname "$0")/.."
(
cd /usr/OFX/Plugins
sha256sum -c <<'HASH'
33b6a9c0cc9cc6b85ef323111927468ae129aaf897a0114914c3743bf4e98d9e  Misc.ofx.bundle/Contents/Linux-x86-64/Misc.ofx
e1f3a2b545cca24daa25cef546c522e5faca42211825f181fa91666035772686  CImg.ofx.bundle/Contents/Linux-x86-64/CImg.ofx
HASH
)
OAK_MATRIX_DIR=$(mktemp -d)
OAK_MATRIX_DIR=$(cd "$OAK_MATRIX_DIR" && pwd -P)
export OAK_MATRIX_DIR
echo "Matrix outputs in $OAK_MATRIX_DIR"
export OAK_DISPLAY_POLICY=os OAK_GPU_TESTS=1
unset QUERCUS_OFX_CUDA QUERCUS_OFX_GL QUERCUS_OFX_OPENCL
cargo build --locked -p oak-app --bin quercus-worker
export QUERCUS_WORKER_BIN="${CARGO_TARGET_DIR:-$PWD/target}/debug/quercus-worker"
for mode in inline worker; do
    log="$OAK_MATRIX_DIR/$mode.log"
    OAK_MATRIX_MODE="$mode" cargo test --locked -p oak-app --lib ofx_real_matrix -- --test-threads=1 --nocapture >"$log" 2>&1 || { tail -30 "$log"; exit 1; }
    host=$(sed -n 's/.*matrix host \([0-9]*\).*/\1/p' "$log")
    test -n "$host"
    for id in net.sf.openfx.Invert net.sf.cimg.CImgBlur; do
        awk -v host="$host" -v mode="$mode" -v id="$id" '
            index($0, "] " id " dispatch CPU") && /\[ofx pid=[0-9]+\]/ {
                parent = index($0, "[ofx pid=" host "]") > 0
                if ((mode == "inline") == parent) ok=1
            }
            END { exit !ok }
        ' "$log"
        grep -Fq "matrix $id passed" "$log"
    done
    grep -F 'matrix Crop passed' "$log"
    echo "$mode passed"
done
