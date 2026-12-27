# Oak Effects

A desktop motion graphics editor built with C#, Avalonia XAML and the Quercus engine.

The GUI lives here. GPU pipelines, file import, media decoding and export belong
in [Quercus](https://github.com/OakVideoEditorCommunity/quercus-engine/pull/90).

## Build the editor

Use .NET 10 and a sibling checkout of Quercus from PR 90. The tested
revision is `be1e53a9662f4effd51eb211df219d80acccda53`. The editor compiles
the C# source binding directly from that tree. The native library must come
from the same revision. The Linux example assumes that the Quercus build
prerequisites, including FFmpeg, are installed.

```sh
export QuercusDir="$(realpath ../quercus-engine)"
(cd "$QuercusDir" && cargo build --release -p quercus-engine)
export LD_LIBRARY_PATH="$QuercusDir/target/release:$QuercusDir/.cache/ffmpeg/lib:${LD_LIBRARY_PATH:-}"
dotnet build
dotnet run --no-build
```

For a different checkout location set `QuercusDir` to its absolute path.
With an external Cargo target directory, point the loader at its release directory.

## Review and test

- Start with `MainWindow.axaml`, `App.axaml`, `VertexDialog.axaml`,
  `LayerDialog.axaml` and `DiscardDialog.axaml` for the view, templates and styles.
- `Editor.cs` owns validated scene snapshots, selection and undo history.
  `Timeline.cs` draws time-dependent geometry and handles pointer scrubbing.
  The main window schedules one preview at a time and uses an independent
  player for export. The final RGBA frame is copied to an Avalonia bitmap.
- Run `dotnet run --no-build -- --smoke /tmp/oak.png` on a GPU machine.
  Append a local binary AEP path to exercise import and scene switching.
  The test creates headless Avalonia windows, edits a Bézier path and an
  effect input, undoes the edits, compares rendered frames, scrubs across
  resolutions and saves a screenshot. It needs the native engine.

## Editing

Use **Set keyframe** to commit the layer name, text and transform values.
Between keys a blank field leaves that animated property unchanged.
Use **Edit Bézier vertices** to change existing contour keys and their
relative handles. Numeric effect inputs can be edited inline when present.
The layer JSON dialog allows changes to other supported scene properties.

AEP import is read-only and partial. Inspect import warnings and relink
local media manually. Changing compositions clears undo history.
**Save as** saves the active composition to Quercus v1 JSON. This format
omits file paths and the editor frame rate. JSON opens at 30 fps.
Preview currently has no sound. Export uses a new MP4 path and the
engine's audio mix where available. OCIO-dependent nodes need host setup.

For a batch of local AEP fixtures, run
`dotnet run --no-build -- --check-aep /path/to/fixtures/*.aep`.
This selects each composition and layer and initializes vector dialogs.
It does not resolve referenced media or check visual fidelity.
