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

### Program viewer overlays

Click the picture for keyboard focus. Space, J/K/L and Control or Command
shortcuts stay with Oak. At fixed zoom, drag with the middle button to pan.
The Program viewer draws over the display image only. Export and scopes use
the original frame. Canonical sequence width includes pixel aspect. A reduced
preview is resampled to the display grid, so the overlay keeps full canonical
coordinates. Offscreen buffers are limited to 4096 pixels per side and about
8 megapixels. The hit test uses that same grid.

DrawSuite text requires an offscreen GL context. Quercus supports opaque
UTF-8 labels up to 1024 bytes with masks up to 8192 by 512 pixels. Transparent
labels are empty and partial opacity is unsupported. If GL or drawing fails
Oak shows the underlying picture and disables overlay hit testing.

### Inspector controls

Expanded effects may provide a parameter interact alongside standard controls.
These widgets share the selected node and its undo history. A release outside
the widget or loss of focus ends the current gesture. Inspector keys are shown
in sequence time and mapped into source time for plugin edits, including trim,
speed and reversal. The ordinary editor remains usable if GL drawing fails.
Custom-only values without a usable widget show an unavailable message.
