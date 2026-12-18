# Oak OFX editor matrix v1

## Frozen protocol

The baseline before measurements is Oak 63b91c1246bac17a6fa006e537fe474f20a758b7 with Quercus dd1bea68b443c1c5a636bb99851ffc637db4a782. Run the revision adding this harness to reproduce. Arch Linux x86-64 kernel 7.3.8-arch1-1, NVIDIA GeForce RTX 5070 Ti driver 620.85.02. Require CPU dispatch, both in-process and via the packaged worker with shared memory. Neither filter declares CUDA, OpenGL or Metal rendering. Third-party device gates are tracked in [Quercus #11](https://github.com/OakVideoEditorCommunity/quercus-engine/issues/11).

These local 0.0.1d1 builds match the [Quercus matrix](https://github.com/OakVideoEditorCommunity/quercus-engine/blob/dd1bea68b443c1c5a636bb99851ffc637db4a782/docs/ofx-real-matrix.md). Both come from the Natron openfx-misc source family (GPL-2.0). The exact build commits and distributor are unknown.

| Plugin | Linux executable | SHA-256 |
|---|---|---|
| [Invert](https://github.com/NatronGitHub/openfx-misc/tree/master/Invert) 2.0 and [CropPlugin](https://github.com/NatronGitHub/openfx-misc/tree/master/Crop) 1.0 | Misc.ofx | 33b6a9c0cc9cc6b85ef323111927468ae129aaf897a0114914c3743bf4e98d9e |
| [CImgBlur](https://github.com/NatronGitHub/openfx-misc/tree/master/CImg) 3.0 | CImg.ofx | e1f3a2b545cca24daa25cef546c522e5faca42211825f181fa91666035772686 |

Run `bash tooling/ofx-real-matrix.sh` after setting up the normal Linux Oak build. Discovery loads native code. Use an isolated installation with only trusted bundles in /usr/OFX/Plugins. The script verifies both executable hashes, builds the matching worker and leaves logs, generated media, XML, float references and PNGs in a temporary directory. Normal CI continues running the redistributable OFX fixture suite.

* Generate 64×36 square-pixel 25 fps progressive Y4M C444alpha, luma 48 with a 208 impulse at (32,18), neutral chroma and opaque alpha. The matte cycles through 0,128,255. Place five frames at zero without trim. Use srgb_legacy to sRGB gamut and sRGB transfer with OS monitor management. This is pass-through for the opaque signal. Compare the F32 samples sent to the viewer before physical monitor conversion and PNG16 files decoded after Oak Program Viewer Save Frame. Exercise all frames 0 through 4 then seek 2,0,4,1.
* Require exact Inspector values for representable linear keys. Toggle Crop extent 1,0,1 and verify the live size control. Invert mix goes from 0 to 1. Expect source + mix × mask × (1 − 2 × source) per RGB sample, with unchanged alpha and absent mask treated as 1. Disconnect, reconnect, undo, redo and restore from disk. CImgBlur size goes from (0,0) to (4,2) with uniform off and Neumann boundary. Require identity at zero and energy spreading from the impulse to its right neighbor at positive sizes. Check key undo/redo and XML restore.
* Reject nonfinite values. Require absolute error at most 1e-5 for the Invert model, identity and full-frame CPU/worker comparisons. Require the impulse center to fall and neighbor to rise by more than 1e-5. Allow one 16-bit code between clamped display and PNG.

## Reproduction notes

* On the baseline, add Crop to a clip and change extent to zero. Oak rejected the edit as an incompatible POD value. The parameter type ordinal 16 had been used in place of the wire tag 9. Fixing the tag revealed that Quercus ignored integer-backed Choice values during instance synchronization, so size remained visible. The [companion Quercus fix](https://github.com/OakVideoEditorCommunity/quercus-engine/commit/f47120b5c46e72ed6b3afc8808dfc3e18ea9f6da) accepts both integer and combo storage for declared Choice parameters. The XML format is unchanged.
* Set NatronOfxParamProcessA off explicitly on both filters. With the Invert default, a quarter mix also inverts alpha, and comparing the associated RGB against straight PNG gives a false failure. The opaque protocol and thresholds above remain unchanged.
* Use the editor project color settings. Changing only the process color state left the worker with the default ACEScg project. The first unfiltered sample was 0.14509805 inline and 0.018500237 in the worker. The harness now sets the project and viewer together.

## Sequence export extension

The baseline had a PNG format entry but no working encoder. Select PNG in Export Media to write progressive RGBA16 frames using the project's delivery transform. Audio, interlaced output and subtitle streams are unsupported. A path such as shot.png produces shot_00000.png and subsequent frames. A placeholder such as shot_[###].png starts at shot_000.png. A collision stops the job, preserving existing files and any completed frames. Use a fresh output directory when retrying a cancelled or failed job.

The second check runs the same project through RealEngine::start_export_of and decodes all five PNGs per effect. Use the original one-code tolerance. For the blur also require vertical spread, exact restored X and Y and full-raster agreement with the first playback for repeated seeks and restored frames. The harness checks the actual CPU dispatch process ID separately from the compositor, which can use GPU readback for unfiltered frames and identity passes.

## Linux results

The final run used `taskset -c 0-3 bash tooling/ofx-real-matrix.sh` to limit worker count. Choose four available CPUs on other hosts. With all 24 logical CPUs available, the same checks passed but device initialization logged GPU allocation failures in some workers. No out-of-memory errors appeared in the limited run. Only CPU dispatch was requested and verified. Driver initialization logs do not count as plugin GPU evidence.

* The live Crop Inspector passed the 1 → 0 → 1 cycle in each process. Invert and CImgBlur ran on the inline host (PID 968481) and two worker processes (968696 and 968870, distinct from host 968655). Workers returned shared-memory frames.
* Each mode passed 83 full-frame preview and Save Frame comparisons, including two unfiltered baselines, 63 Invert frames and 18 CImgBlur frames. Both five-frame exports per mode decoded to 64×36 RGBA16 and passed the viewer comparison. Each of the 93 PNG files matched its counterpart byte for byte.
* For this build the SHA-256 of the concatenated binary SHA-256 digests of those 93 PNGs was `9494e6ba6e6a5c3e2c3947aace2b446857a6f80b655a950469b620d45fdf516d` in both modes. Sort by filename after removing the leading inline- or worker- prefix. Compression can change across builds. Use decoded sample tolerances for acceptance.
* Coverage ends at the transformed viewer samples before upload. Physical monitor calibration, other operating systems, third-party GPU execution and licensed DRX plugins were not tested. See [#42](https://github.com/OakVideoEditorCommunity/oak-editor/issues/42) for separate fixture coverage.

The Oak source in this revision has Git tree IDs `e09b133ba25cf81e23bcb982e5dfdfbdca32b6d3` for crates and `205cfe3f4dd50db9fbf4eacdacd5b26218dfc405` for tooling. Check them with `git ls-tree HEAD crates tooling`. The [tracking issue](https://github.com/OakVideoEditorCommunity/oak-editor/issues/45) links the complete revision.

The final run used [Quercus d7828ac70166f0ae926d1d0eb33efee7ea9da304](https://github.com/OakVideoEditorCommunity/quercus-engine/commit/d7828ac70166f0ae926d1d0eb33efee7ea9da304). The public SDK workflow had exposed a regression in strict plugin error handling. Add the built-in Clamp to a clip with animated max_in and run the headless preview to reproduce. The montage now evaluates the native RGBA bounds directly. The GPU input path reads back before applying Clamp. The SDK preview, save/reopen and export workflow passed with this fix.
