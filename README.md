# Oak Effects

Desktop motion graphics editor built with .NET 10, Avalonia XAML and Quercus.
Open **OakEffects.sln** in Rider or Visual Studio. The app starts with an
editable sample. Use **Project → New project** to start with an empty canvas.

## Build

The two upstream dependencies are source references. No engine fork or
copy of the audio driver is embedded here.

| Checkout | Tested revision | Used for |
| --- | --- | --- |
| [quercus-engine PR 90](https://github.com/OakVideoEditorCommunity/quercus-engine/pull/90) | `321d91f296f264f1572bf857844ab62cb9754290` | native library and matching Composition.cs |
| [oak-editor](https://github.com/OakVideoEditorCommunity/oak-editor) | `5a76ca01dae4b627e31eea27422efd44948b8a86` | dotnet/Quercus.NET SDK including AudioOutput |

Use sibling directories named quercus-engine and oak-editor, or set the
MSBuild properties QuercusDir and OakSdkDir to absolute paths. OakSdkDir
is the directory containing Quercus.NET.csproj. A local Directory.Build.props
is ignored by Git. Install the engine prerequisites including FFmpeg.

```sh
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

- Save or Ctrl/Cmd+S writes an Oak Effects project (.oakfx) through a temporary
  sibling. Save as uses a new destination. Projects store all compositions,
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

### Editing

- Select layers in the stack or timeline. Use Up, Down, Copy and Delete.
  Add solid, ellipse, null, media, audio, text, vector and precomposition layers.
- Set keyframe commits the name, caption and nonempty transform fields.
  Between keys blank fields preserve the engine interpolation.
  Drag a diamond to move all coincident keys. Drag a bar edge to trim or
  Shift-drag a bar to move. Trimming the start offsets source in and keys.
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
- The effects picker exposes the 22 native shader IDs accepted by the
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

- `--smoke /tmp/oak.png [optional.aep]` renders the sample and exercises path
  dragging, numeric edits, animation, masks, expressions, history, resolution
  switching and comparison. Writes additional inspector and path screenshots.
- `--check-project /path/to/non-silent.wav` checks on-disk project round trips,
  nested scenes, offline and authorized bindings, import isolation, audio mix
  and device consumption, all 22 effect selections, export progress and cancellation. Requires an active output device and signal in the
  first second. The output test attenuates the signal by 120 dB.
- `--check-aep /path/to/fixtures/*.aep` selects each scene and layer and
  initializes vector dialogs without opening referenced media. This checks
  editor compatibility, not visual fidelity.
