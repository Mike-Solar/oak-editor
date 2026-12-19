#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
export Src=${Src:-$(../WaylandBackend/prepare.sh)}
test -f "$Src/Avalonia.Wayland/WaylandSubsurfaceControl.cs"
dotnet publish -c Release -r linux-x64 -p:PublishAotUsingRuntimePack=true \
    -p:NETCoreSdkRuntimeIdentifier=linux-x64 -p:Src="$Src" -p:RestoreLockedMode=true -o artifacts/aot
./build-plane.sh
../Oak.DisplayProbe/verify.sh "$@"
cd ../Oak.DisplayProbe/artifacts
./aot/Oak.DisplayProbe frame p3 > p3.xr30
probe=../../Oak.WaylandProbe/artifacts
WAYLAND_DEBUG=client timeout 12 "$probe/aot/Oak.WaylandProbe" 2>"$probe/protocol.log" | tee "$probe/results.log"
grep -qx SUBSURFACES_OK "$probe/results.log"
for width in 536 656; do
    test "$(grep -E "wp_viewport.*set_destination\($width, 32\)" "$probe/protocol.log" | cut -d'#' -f2 | cut -d. -f1 | sort -u | wc -l)" -ge 2
done
grep -Eq 'wp_viewport.*set_source\(0\.0+, 8\.0+, 1024\.0+, 16\.0+\)' "$probe/protocol.log"
echo 'PASS: both planes, idle redraw, crop, resize and teardown'
