#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
: "${QUERCUS_INCLUDE:?Set QUERCUS_INCLUDE to the public header directory}"
: "${QUERCUS_LIB:?Set QUERCUS_LIB to the SDK library directory}"
export LD_LIBRARY_PATH="$QUERCUS_LIB${LD_LIBRARY_PATH:+:$LD_LIBRARY_PATH}"
mkdir -p artifacts
python3 ../Quercus.NET/generate.py "$QUERCUS_INCLUDE/quercus_engine.h" > artifacts/Native.txt
cmp ../Quercus.NET/Native.g.cs artifacts/Native.txt
cc -std=c11 -Wall -Werror -I"$QUERCUS_INCLUDE" layout.c -L"$QUERCUS_LIB" -lquercus_engine -o artifacts/layout
artifacts/layout
dotnet publish -c Release -r linux-x64 -p:PublishAotUsingRuntimePack=true \
    -p:NETCoreSdkRuntimeIdentifier=linux-x64 -o artifacts/aot
timeout 20 artifacts/aot/Oak.SdkTests
