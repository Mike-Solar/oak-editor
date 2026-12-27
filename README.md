# Oak Effects

Desktop motion graphics editor built with .NET 10, Avalonia XAML and Quercus.
Open **OakEffects.sln** in Rider or Visual Studio. The 0.1 preview starts with a
blank composition. **Project → Open sample** opens the optional example.

## Languages

Switch between English and Simplified Chinese from the toolbar. Oak Editor's
LanguagePacks loads the embedded flat YAML files in assets/i18n. To override
individual strings, put a file such as zh-CN.yaml under the local application
data directory in oak-effects/i18n. OAK_EFFECTS_LANGUAGE overrides the saved
preference for the process. The system UI culture is used on first launch.
Project data, property IDs and user text stay unchanged. Native diagnostics
and some import warnings can appear in English.

## Build

The two upstream dependencies are source references. No engine fork or
copy of the audio driver is embedded here.

| Checkout | Tested revision | Used for |
| --- | --- | --- |
| [quercus-engine PR 90](https://github.com/OakVideoEditorCommunity/quercus-engine/pull/90) | `e545e0bc7e2941e2a034fbcc1d96a0bbb22bbdd8` | native library and matching Composition.cs |
| [oak-editor](https://github.com/OakVideoEditorCommunity/oak-editor) | `3fc4a993b14b6627afbd7cc5cdbf2f6e0cfc5ee9` | Quercus.NET, Oak.Application, WaylandBackend and Oak.WaylandProbe |

Use sibling directories named quercus-engine and oak-editor, or set the
MSBuild properties QuercusDir and OakSdkDir to absolute paths. OakSdkDir
is the directory containing Quercus.NET.csproj. A local Directory.Build.props
is ignored by Git. Install the engine prerequisites including FFmpeg.

```sh
git -C ../oak-editor submodule update --init third_party/Avalonia
(cd ../quercus-engine && cargo build --release -p quercus-engine)
dotnet build OakEffects.sln
dotnet run --no-build --project OakEffects.csproj
```

The build stages the release library beside the executable. Set QuercusLibDir
to override its location if using a separate Cargo target directory. Dynamic
dependencies must also be on the loader path. Use a hardware GPU with the
required compute features. The UI receives the completed RGBA preview.

## Review the interface

| View | Files and behavior |
| --- | --- |
| Shell | MainWindow.axaml, App.axaml. Application, selection, preview and transport bindings |
| Project | ProjectDialog.axaml, AssetsDialog.axaml, DiscardDialog.axaml. Composition settings, authorized local media and unsaved changes |
| Properties | InspectorDialog.axaml. Shared typed fields, lists, navigation and validation. InspectorAnimation.cs and InspectorPaths.cs supply the editable properties |
| Vector | VertexDialog.axaml. Coordinates and relative Bézier handles. PathCanvas.cs draws and hit-tests control geometry |
| Timeline | Timeline.cs draws the ruler, bars and keys and handles frame-snapped edits |
| Advanced | LayerDialog.axaml. Direct editing of the selected v1 layer |

### Project and media

- Save or Ctrl/Cmd+S writes to the SQLite project library in
  `<LocalApplicationData>/oak-effects/library.db`. Open the Media page to
  refresh, select or open a project. Save as new library project creates a
  separate UUID. A stale revision is rejected. Save a copy to keep edits
  before opening the latest revision. The editor uses Oak's library snapshot
  and commit APIs and stores the composition payload in the project setting
  `oakeffects_v1`. Oak Video Editor integration and shared editing are pending.
- Open existing .oakfx files and save to create a library entry. Export portable
  copy writes a separate .oakfx without changing the active library entry or
  its saved state. Projects store all compositions,
  names, rates, active frame, preview resolution, import report and external
  media paths. Review media paths before sharing. Media is not embedded.
- Opening a project with paths asks whether to allow them or open offline.
  Manage media lists referenced assets across compositions, including nested
  content. Relink or unlink there. AEP hints never auto-open.
- Import compositions adds scenes without replacing the project. Bindings are
  scoped per import. A nested layer is a snapshot copy, not a live link.
  Switching scenes and changing composition settings clear layer undo history.
  Project management operations are outside layer undo.
- Export current scene JSON writes one Quercus v1 document for other hosts.
  It excludes media paths and frame rate. JSON opens at 30 fps.

### Nodes and preview cache

Choose a layer and a scalar property in the timeline, then open **Nodes**.
Both tabs share a draft. Apply commits the expression and effect changes as
one undo step. Cancel discards them.

- **Expressions** accepts numbers, parentheses, +, -, *, time, value,
  sin(x), cos(x), loop(seconds) and property(layerId, channel). For example,
  `value + 40 * sin(time * 4)` oscillates around the keyed position.
  Time is layer-local, angles for sin/cos are radians, and scale, opacity
  and saturation use ratios. A property reference reads another raw track
  in the current composition. Source time cannot be a reference target.
  **Build graph** checks the formula and samples it with Quercus at the
  current playhead. The grammar deliberately excludes scripting.
- Click a card to select a branch. Replace it with a formula or use the
  operation buttons. Drag an output onto an input to copy the branch.
  Cycles are rejected. The project stores the expression tree. Card
  positions are temporary and branches are independent after copying.
- **Effects** shows the ordered GPU chain. Reorder, bypass, animate numeric
  parameters or route an earlier layer into Merge or KeyMix. Use Layer
  properties for vector parameters, typography, shape operators and shutter.
- **Motion tools** includes signed speed curves, canvas trajectories, work
  area (B/N), layer and composition markers and .oakmotion presets. Shift
  select keys across properties on one layer. Use F9 for ease, Shift+F9
  and Ctrl+F9 for directional easing. Shutter samples transform and opacity,
  with source, masks and effects evaluated at the center time.
- **Edit** trims the selected layer at the playhead, including the current
  frame when trimming the end. **Color** uses the same effect stack.
  **Deliver** shares the MP4 queue and cancellation controls. Each job
  captures a composition snapshot. All five pages keep one editor session.
- Optional disk caching reuses preview frames for the current snapshot only.
  Replacing or closing the player releases that cache.
- **Preview cache** in the status bar sets a session budget (default 128
  MiB, up to 1024 MiB, zero disables it). Apply and clear resets cached
  frames and readers. Snapshot changes also invalidate all resolutions
  while retaining GPU pipelines. Export uses a separate zero-cache player.
  Rebuild the native engine and bindings together for the new replace API.

### Animation and compositing

- **Graph** switches the timeline to the selected scalar property's value
  curve. Drag a square to change frame and value. Drag a round Bézier handle
  to change the tangent. The graph previews edits during drag and commits
  once on release. Hold, linear, single-ended quadratic and two-ended cubic
  segments follow Quercus conventions. Expression-driven channels stay read-only.
- **Rectangle mask** and **Ellipse mask** activate the canvas path overlay.
  Select a mask to edit its vertices, feather (0–128 px) or inversion. Use
  **Toggle path key** at another time to animate a static mask. Keys share
  vertex topology. Removing the last key requires removing the mask.
- **Transform parent** lists eligible layers. Apply preserves local transforms,
  so assigning a parent can move the child in the viewer. Select None to detach.
- **Precompose** takes the selected layer and the requested number of consecutive
  layers including it, counting down the stack. Include dependent parents,
  children and matte pairs. The group retains the current canvas and duration.
  **Open precomp** edits that embedded instance in place. **Up one level**
  returns to the previous selection and frame. Undo and redo restore the edit
  context. Saving inside a group saves the entire project. Reopening
  starts at the top level. Preview, JSON and MP4 target the open composition.
  Copies are independent. External blend interactions can change when grouped.

### Editing

- Select layers in the stack or timeline. Use Up, Down, Copy and Delete.
  Add solid, ellipse, null, media, audio, text, vector and precomposition layers.
- Add a text layer and apply multiline text, family, point size and RGB or
  RGBA hex color in the inspector.
- Select a property lane to edit its current value. Set inserts or updates a
  key. The diamond toggles a key and the arrows jump between keys. Click the
  interpolation button at a key to cycle linear, hold and Bézier. Drag a
  property key independently. Ctrl/Cmd+C and V copy and paste within the same
  property. Delete removes the active key outside text inputs.
- Animate exposure, saturation and blur directly. Reorder, bypass or remove
  effects in the stack. Filter the timeline to animated properties plus the
  active lane. Drag the layer row's summary marker to move coincident keys.
  Drag a bar edge to trim or Shift-drag a bar to move. Trimming the start
  offsets source in and keys.
- Layer properties edits source dimensions, color, fonts, parenting, visibility,
  timing, blend and matte. A matte consumes the layer immediately below the
  selected row in the displayed stack.
- Animation supplies twelve scalar tracks including remap, anchor, scale,
  opacity, exposure, saturation and blur. Edit key times, hold/linear/Bézier
  interpolation and relative tangents. Expressions builds the engine's
  arithmetic, trigonometry, property, loop, time and value nodes. It does
  not execute JavaScript.
- Enable Paths and pause to drag vertices and handles on the preview.
  Shift-drag a vertex to create an outgoing handle, Alt-drag for incoming.
  An edit of a single-key path changes the static shape. Between animated
  keys it inserts a key. Use Layer properties for topology, shape order,
  transforms, compound contours, winding, gradient stops, stroke and mask
  options. Singular transforms cannot be dragged.
- The effects picker exposes the 35 native shader IDs accepted by the
  composition backend. Reorder, disable and remove entries, edit numeric
  and vector parameters, or enter trusted registered effect IDs and inputs.
  Some nodes require OCIO or a configured host plugin executor. No plugin
  discovery or arbitrary graph editor is provided.
- Audio-only layers enable their mix on import. Enable Audio mix in Layer
  properties for video with sound. Controls include gain, pan and mute.
  Preview uses the existing SDK output clock and 48 kHz stereo mixer.
  The Mute button affects preview only. Video remapping does not retime audio.
- Export MP4 renders an independent snapshot to a **new** path with progress
  and cancellation. H.264 requires even dimensions. An audible mix adds AAC.

### Read-only AEP

Import is partial. Open the import report for approximations and omissions.
Project → Compare current frame with AE compares a full-resolution frame
against a matching PNG decoded to straight RGBA8 or a raw .rgba file. No
tolerance is applied. Compare like color spaces and alpha conventions.
A match validates only the selected frame. The engine repository also
provides tooling/check_aep_import.py for batch reference comparisons.
No AE-rendered golden frames are bundled or certified here.

### Tests

Run these switches after `dotnet run --no-build --project OakEffects.csproj --`.
Use disposable output paths and authorized local fixtures.

- `--nodes-check /tmp/nodes.png` exercises the formula parser, visual
  connections, native evaluation, effect chain, playback and cache reset.
  It records nine paired cold/warm render samples, compares first renders
  with a new player and a replaced snapshot, and saves both tabs.
- `--edit-check /tmp/edit.png` starts blank, edits bilingual text, drags a
  property key, checks interpolation and effect pixels, reopens the project,
  checks language switching, moves a graph handle and key, animates a mask,
  verifies parenting and nested edit history, then captures the window.
- `--smoke /tmp/oak.png [optional.aep]` renders the sample and exercises path
  dragging, numeric edits, animation, masks, expressions, history, resolution
  switching and comparison. Writes additional inspector and path screenshots.
- `--check-project /path/to/non-silent.wav` checks on-disk project round trips,
  nested scenes, offline and authorized bindings, import isolation, audio mix
  and device consumption, all 35 effect selections, export progress and cancellation. Requires an active output device and signal in the
  first second. The output test attenuates the signal by 120 dB.
- `--check-aep /path/to/fixtures/*.aep` selects each scene and layer and
  initializes vector dialogs without opening referenced media. This checks
  editor compatibility, not visual fidelity.

## Preview display

Linux builds require a C compiler, pkg-config, wayland-scanner, wayland-protocols
and development files for Vulkan, libplacebo and wayland-client. Oak's
WaylandBackend builds the Wayland platform from its pinned Avalonia fork.
Use -p:OakWayland=false for an X11-only build.

The GPU compositor works in linear ACEScg RGBA32F. On native Wayland the
completed float frame passes through host memory to Oak's Vulkan presenter.
Automatic requests 10-bit SDR where available. Choose HDR10 for PQ/BT.2020.
The compositor and driver negotiate the actual format. Path overlays and
compatibility mode use the 8-bit SDR bitmap. Other desktop backends currently
use the same bitmap. Display settings apply to the current window only.

Wayland, macOS and Windows ACM defer to the system. On X11 and Windows without
ACM, Preview display also accepts a monitor ICC file. The default passes
sRGB through unchanged, which does not guarantee correction on X11.
The ICC transform only touches a copy for display. Export remains SDR.

Run with --display-check in a Wayland session to exercise presentation,
HDR negotiation and path editing. On X11 pass --display-check /absolute/profile.icc
with a non-sRGB monitor profile to test conversion and isolation.


### Additional checks

- `--library-check test` uses a temporary SQLite database to test two checkouts,
  stale writes, independent copies, workspace changes, trim, color and save.
- `--motion-check preview.png` exercises keys, motion, presets, disk cache,
  queue cancellation and continuation. Run in both locales.
