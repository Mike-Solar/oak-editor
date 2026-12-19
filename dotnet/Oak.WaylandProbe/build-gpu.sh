#!/bin/sh
set -eu
cd "$(dirname "$0")"
mkdir -p artifacts/aot
xml="$(pkg-config --variable=pkgdatadir wayland-protocols)/stable/presentation-time/presentation-time.xml"
wayland-scanner client-header "$xml" artifacts/presentation-time.h
wayland-scanner private-code "$xml" artifacts/presentation-time.c
cc -O2 -std=c11 -fPIC -shared -Iartifacts artifacts/presentation-time.c -Wall -Wextra -Werror gpu.c \
    $(pkg-config --cflags --libs vulkan libplacebo wayland-client) -o artifacts/aot/liboakgpu.so
cc -O2 -std=c11 -Iartifacts artifacts/presentation-time.c -Wall -Wextra -Werror feedback-test.c \
    $(pkg-config --cflags --libs vulkan libplacebo wayland-client) -o artifacts/feedback-test
artifacts/feedback-test
