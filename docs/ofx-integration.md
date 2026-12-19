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

### Retiming a clip

Choose the plug-in in the **Retimer** group. The same plug-in may also offer
a General effect with different controls. The project stores the chosen
context. Set **SourceTime** in sequence-rate frames. Fractional values let
the plug-in interpolate adjacent samples. Give two keys the same value to
freeze a frame, or make the later value smaller to play backwards.

Key positions use the timeline. The native clip trim and speed map those
positions to the effect clock once. For example, with a three-frame trim
and 2× speed, a key two frames after the cut is evaluated at effect frame
seven. Its SourceTime value of 8.5 still requests source samples eight and
nine. At 24 fps those samples are at 8/24 and 9/24 seconds, even with
25 fps footage. A source error stops the frame. Check the available media
range and geometry, and any effects before the Retimer.

### Sequential effects

Quercus evaluates required ordered spans on one task thread. A preview
seek replays from the start of the span, including transition handles,
up to 240 frames. For longer spans export a range with a suitable start
point. An isolated OFX host cannot share this state. A failed or cancelled
job ends its sequence before another job can use the same instance.

### Optional masks

In an effect's Inspector, open the drop-down for the optional mask clip.
Its label includes the plug-in clip ID. Choose a video or still image from
the project bin, choose another to replace it, or select **Disconnected**.
The number after the filename distinguishes project items with the same
name. Each change is one undo step. Removing a bin item disconnects its
edge and undo restores it.

The mask follows the effect's source clock, including the host clip's
media offset and speed. The file supplies its own pixel aspect ratio.
For an Alpha input, use media with an alpha channel. A transparent mask
remains connected and has zero coverage. The plug-in decides what to do
when no mask is connected. A plug-in requesting RGBA receives color and
alpha. This picker selects footage, so it cannot create a feedback loop
with a downstream effect. Relink missing media or choose another source
if the mask cannot be read.

### Preview raster and framing (#40)

Playback requests the sequence raster divided by the selected resolution. The
engine can clamp that request for active proxies. Viewer magnification and pan
are display transforms and never modify the ticket or the export size. The
preview window discards stale frames and loop entries on a raster change.
OFX receives the effective X/Y scales, canonical source region and per-input
pixel aspect. Oak requests complete windows. Effects declaring no
multi-resolution support run at the native sequence size before bilinear
resampling. Direct SDK tile requests remain separate.

The grid test uses a 640×360 sequence with 5:4 pixels, square source pixels
and a 160×90 proxy. Inline and worker playback at full, half and quarter
resolution must match every RGBA component within 0.00001. At sampled cell
interiors, decoded H.264 black must be below 0.1 and white above 0.9.

### Depth, alpha and frame capture (#41)

Oak keeps the working sequence in associated F32 RGBA. A plugin may negotiate
Byte, Short, Half or Float. Integer conversion clamps to [0,1] and rounds to
the nearest code. Half and Float retain HDR headroom. Identity and bypass
keep the upstream precision. Backend-specific formats still require separate
GPU negotiation.

Program Viewer → Save Frame requests a fresh frame at the playhead using
the current preview media policy (active proxies can limit resolution). It
removes alpha association before the project output transform, skips the
monitor ICC transform and writes straight RGBA16 PNG. PNG quantization clips
out-of-range values. This capture uses the viewer pipeline. Movie delivery
continues to use the export dialog's separate codec and color settings.

The deterministic ramp covers transparent black, half coverage and blue
at 1.375. Absolute working tolerance is 0.000002 after expected integer
rounding or 0.0005 for Half. Decoded PNG tolerates two 16-bit codes per
channel after the project output transform.

### Backend diagnostics (#42)

Launch Oak or oak-cli with the desired environment. Set it before project
load and restart after changes. Workers inherit the launch environment.

* OpenCL is off by default. Only `QUERCUS_OFX_OPENCL=1` requests it. Quercus
  probes the GPU, context, OpenCL 1.1 compiler and queue. This path supports
  buffers only. It never advertises OpenCL images.
* CUDA is probed automatically. Set `QUERCUS_OFX_GL=1` for optional GL
  effects. GL-only effects can require the context without this flag.
  A Metal viewer does not provide OFX Metal render actions.
* Read startup diagnostics and the effect inspector for policy and the most
  recent completed local action. Unknown means no observed local dispatch.
  Worker stderr reports its PID, plugin and dispatch changes. No result
  is inferred from the editor GPU. Check the worker log for remote fallback
  reasons. If no backend is permitted, disable the effect or install its
  required driver. A failed render must not become a cached purple frame.

Run `cargo test --locked -p oak-app --test ofx_render -- --nocapture`
for CPU fallback, unavailable-device, cancellation and worker restart.
For actual dispatch, repeat with one of these startup environments.

| Fixture | Environment |
| --- | --- |
| GL texture | `OAK_OFX_DEVICE=gl QUERCUS_OFX_GL=1 QUERCUS_OFX_GL_TRACE=1` |
| CUDA buffer | `OAK_OFX_DEVICE=cuda` |
| OpenCL buffer and rejected program | `OAK_OFX_DEVICE=opencl QUERCUS_OFX_OPENCL=1` |

The device tests require real dispatch and absolute error below 0.0001
against the reference, inline and in a worker. Unselected hardware is
skipped. The probes do not establish third-party compatibility.

Linux x86-64 fixture evidence for #42 (2026-12-19) — GeForce RTX 5070 Ti,
NVIDIA 620.85.02, CUDA driver API 13050, GL 3.2.0 NVIDIA 620.85.02. CUDA,
GL and OpenCL passed in-process and worker pixel checks. OpenCL used
Arch opencl-nvidia 620.85.02-1 via a test-only ICD directory. The deliberately
invalid program was rejected and the CPU retry passed on both paths. No
Metal dispatch was tested or advertised.

## Render intent and fields (#43)

| Request | Interactive | Draft |
| --- | --- | --- |
| Playback and playback prefetch | 1 | 1 |
| Scrub, seek, paused preview and Save Frame | 1 | 0 |
| Background cache generation, UI and CLI timeline export | 0 | 0 |

Raster size and quality are independent. Switching playback state retires
incompatible preview windows and proxy entries. Worker cache keys include
both flags. UI and CLI timeline exports use the same background export task.

Oak exposes one view. It offers no stereo mode or additional view suite.
Full-frame CPU effects can process even-height interlaced video in display
order at half-frame intervals. The decoder keeps alternating lines separate
at reduced preview sizes. Mixed upper/lower inputs, odd heights, region
scaling, tiles, GPU-only effects and sequential state on fielded jobs fail
explicitly. Interlaced timeline delivery uses software H.264 (libx264)
with 4:2:2 chroma. Other encoders and conflicting field orders in one
export range are rejected. Use progressive sources for those encoders.

The intent-p, intent-t and intent-b integration cases compare alternating
lines at two sizes, change quality at the same timestamp, reject odd-height
fielded requests, and decode ten H.264 frames to check order, render flags
and motion. Each case runs inline and through the worker.

## Tracker and Paint (#11)

Choose Tracker or Paint in the OpenFX library and expand that card on
the selected video clip. If several cards are expanded, the first enabled
OpenFX card owns the Program viewer. Collapse the other cards to switch
tools. The Inspector title identifies the selected context. Projects save
that context explicitly even for plugins also supporting General.

Use the left mouse button in the picture. The plugin receives canonical
points and local clip time, including the media in point and retiming.
One stroke is an undoable edit. Losing focus ends the gesture. The viewer
reports interaction failures and OFX status codes. The overlay requires a
working OpenGL context. Unsupported contexts are omitted from the library.

Tracking and painting are plugin algorithms. Oak supplies the controls,
reference images, gestures and history. Quercus's test Tracker locates a
moving pixel by its seed color and marks it green. Test Paint stores one
red segment. Drag to replace it, edit its endpoints in the Inspector, or
set active to zero to remove it. Vendor capabilities vary.

Run the ofx_render test for inline and worker replay with generated media,
and run the oak-app library tests matching ofx_operations with OAK_GPU_TESTS=1
on a GL display for overlay geometry.

## Parameter animation (#12)

The diamond adds or deletes a complete key at the playhead. Auto Key
starts a track on the first numeric, vector or color edit in that card.
Turning it off still edits existing tracks at the playhead. Removing
the final key keeps its value as the static setting. Navigation and
scrubbing are read-only.

Open the curve drawer and choose a component. Each point owns the
whole value, time, interpolation and a shared pair of Bezier handles.
Changing one component preserves the other values. New points sample
the other components at their destination time. Click a key's
interpolation or ease controls at the playhead. Click Before and After
to cycle through hold, loop, ping-pong and relative repeat. Parametric
controls have a separate domain and do not use these time curves.

Select the source clip first, then additional clips. Copy keys to
selected clips replaces the matching parameter on the same occurrence
of that plugin in each chain. The operation uses sequence time and
maps each destination's trim and speed independently. Locked tracks,
missing effects and frozen destinations abort the copy. Undo reverts
the group. The Inspector refreshes dynamic property changes after
active gestures end without replacing the effect node.
