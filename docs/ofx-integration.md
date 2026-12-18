# OpenFX in Oak

Build the editor, CLI and optional `quercus-worker` together with
`cargo build --workspace --locked` after initializing the pinned submodule.
Install the three executables together. A worker from a different SDK revision
may speak an incompatible protocol.

The desktop editor uses the in-process Pipeline backend. The CLI uses Threads.
Neither requires a separate worker or any installed plugin. SDK clients that
explicitly request Processes should check the return from `manager_init` and
verify the worker path and permissions on failure. If no manager exists, the
client can retry with Pipeline. An explicit worker path can be supplied through
`QUERCUS_WORKER_BIN` before initialization.

Run `cargo test --locked -p oak-app --test ofx_render` for the isolated
empty-directory, inline, worker and missing-worker checks. The test uses the
bundled C fixture and asserts frame origin as well as output pixels.
