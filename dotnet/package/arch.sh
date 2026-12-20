#!/usr/bin/env bash
# Assemble a local Arch preview from a previously tested NativeAOT publish.
set -euo pipefail
export LC_ALL=C.UTF-8
base=$(realpath "$(dirname "$0")")
editor=$(realpath "${1:-$base/../Oak.Editor}")
aot="$editor/artifacts/aot"
out=$(realpath -m "${2:-$base/../artifacts/arch}")
version=${3:-0.6.0.beta.rc1.r$(date -u +%Y%m%d%H%M%S)}
[[ $version =~ ^[0-9][A-Za-z0-9._]*$ ]]
avalonia=$(realpath "${AVALONIA_LICENSE:?Specify licence.md from the pinned Avalonia checkout}")
cd "$base"
mkdir -p "$out"
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
usr="$work/payload/usr"
app=oak-editor-nativeaot
bin="$usr/lib/$app"
licenses="$usr/share/licenses/$app"
files=(Oak.Editor quercus-worker liboakgpu.so libquercus_engine.so libHarfBuzzSharp.so libSkiaSharp.so)
if [[ -x "$aot/oak-opp-reader" ]]; then files+=(oak-opp-reader); fi
for name in "${files[@]}"; do
    install -Dm755 "$aot/$name" "$bin/$name"
    readelf -h "$bin/$name" | grep -F 'Advanced Micro Devices X86-64' >/dev/null
    libraries=$(env -u LD_LIBRARY_PATH ldd "$bin/$name")
    if grep -Ei 'not found|coreclr|hostfxr|libclrjit|hostpolicy' <<<"$libraries"; then exit 1; fi
done
install -d -m755 "$usr/bin"
ln -s "../lib/$app/Oak.Editor" "$usr/bin/$app"
desktop-file-validate "$app.desktop"
install -Dm644 "$app.desktop" "$usr/share/applications/$app.desktop"
install -Dm644 ../../assets/app-icon.png "$usr/share/icons/hicolor/512x512/apps/$app.png"
install -Dm644 ../../LICENSE "$licenses/LICENSE"
install -Dm644 "$avalonia" "$licenses/Avalonia.txt"
cache=${NUGET_PACKAGES:-$HOME/.nuget/packages}
# Resolve notices from the same compiler response and restore as the tested binary.
rsp="$editor/obj/Release/net10.0/linux-x64/native/Oak.Editor.ilc.rsp"
runtime=$(grep -Eo 'microsoft[.]netcore[.]app[.]runtime[.]nativeaot[.]linux-x64/[0-9.]+' "$rsp" | sort -u)
mapfile -t assets < <(grep -Eo '(skiasharp|harfbuzzsharp)[.]nativeassets[.]linux/[0-9.]+' "$editor/obj/project.assets.json" | sort -u)
[[ -n $runtime && ${#assets[@]} == 2 ]]
for dependency in "$runtime" "${assets[@]}"; do
    for notice in LICENSE THIRD-PARTY-NOTICES; do
        install -Dm644 "$cache/$dependency/$notice".[Tt][Xx][Tt] "$licenses/$dependency/$notice.txt"
    done
done
sed "s/@VERSION@/$version/g" PKGBUILD >"$work/PKGBUILD"
cd "$work"
export PKGDEST="$out" BUILDDIR="$work" PKGEXT=.pkg.tar.zst
makepkg --noconfirm --nosign
package=$(makepkg --packagelist)
if ! bsdtar -tvf "$package" | awk -v app="$app" '
    $9 ~ /^usr(\/|$)/ {
        if ($3 != "root" || $4 != "root") bad=1
        if ($1 ~ /^d/ && $1 != "drwxr-xr-x") bad=1
        if ($1 == "lrwxrwxrwx" && $9 == "usr/bin/" app) {
            links++
            if ($10 != "->" || $11 != "../lib/" app "/Oak.Editor") bad=1
        }
    }
    END { if (links != 1) bad=1; exit bad }
'; then
    echo "invalid package archive metadata" >&2
    exit 1
fi
pacman -Qip "$package"
(cd "$out" && sha256sum "$(basename "$package")" >"$(basename "$package").sha256")
