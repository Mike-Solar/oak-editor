#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
: "${QUERCUS_LIB:?Set QUERCUS_LIB to the migration SDK library directory}"
lib="$QUERCUS_LIB/libquercus_engine.so"
test -r "$lib"
nm -D --defined-only "$lib" | grep -w quercus_editor_save_to_bytes >/dev/null
nm -D --defined-only "$lib" | grep -w quercus_storage_library_list_json >/dev/null
nm -D --defined-only "$lib" | grep -w quercus_storage_close_sqlite_copy >/dev/null
nm -D --defined-only "$lib" | grep -w quercus_footage_video_stream_length >/dev/null
src=${Src:-$(../WaylandBackend/prepare.sh)}
dotnet publish -c Release -r linux-x64 -o artifacts/aot \
    -p:PublishAotUsingRuntimePack=true -p:NETCoreSdkRuntimeIdentifier=linux-x64 \
    -p:RestoreLockedMode=true -p:Src="$src"
install -m 755 "$lib" artifacts/aot/libquercus_engine.so
install -m 755 "$QUERCUS_LIB/quercus-worker" artifacts/aot/quercus-worker
../Oak.WaylandProbe/build-gpu.sh
install -m 755 ../Oak.WaylandProbe/artifacts/aot/liboakgpu.so artifacts/aot/liboakgpu.so
if [[ -n ${OAK_OPP_READER:-} ]]; then
    install -m 755 "$OAK_OPP_READER" artifacts/aot/oak-opp-reader
else
    rm -f artifacts/aot/oak-opp-reader
fi
