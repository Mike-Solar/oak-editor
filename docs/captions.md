# Subtitle timeline

Use Sequence → Caption tracks to create a lane and enter a language tag.
Select the destination lane, seek and add a subtitle. The end frame is
exclusive. Select a cue to edit or copy it, or drag and trim directly on
the timeline with normal snapping. A drag moves the grabbed cue to the
destination and shifts the remaining selected cues on their own lanes.
Conflicting edits fail together. Select only captions for group edits.

Use the eye and lock on each lane independently. Isolate saves visibility
for every lane. Invoke the action again to restore it. Track order is
bottom to top. Deleting a populated lane requires confirmation in this
dialog.

Cue times are absolute sequence frames. Video and audio ripple, split and
sync-link operations leave these lanes fixed. Subtitle deletion leaves
a gap, including when invoked through Ripple Delete. Move a selection of
cues explicitly to resync it after a picture edit.

Select a cue and use the Inspector's Track or Cue controls. Top and Bottom
reset both offsets and center the anchor. Width and margins use picture
percentages. Reset in Cue mode restores inheritance. The warning checks
the whole selected interval for overlapping boxes and picture clipping.

Park on a selected cue in Program. Drag its box to snap to the safe edges
or center. Escape cancels, release commits once, and arrow keys nudge by
a sequence pixel. For a cue with its own layout, switch to Cue to drag it.

Import one UTF-8 SRT at a time. Sequence origin is the default. Playhead
adds the current frame after rounding absolute times to the nearest frame
(half up, minimum one frame). Existing destinations keep their language.
Overlaps spill onto new lanes in the preview. Cancel to discard everything.

For old projects select only the desired video Text clips, then use
Sequence → Convert selected Text clips. Review the text, ranges and
discarded inputs. Conversion disables the originals in the same undo
step. Blank, animated or indirectly connected sources are rejected.

### Delivery

In Export Media, each sequence has its own Burn in and SRT selections.
Burn in starts with visible lanes. Clean picture clears only Burn in.
You can explicitly burn hidden tracks and also request sidecars. The
arrows step through selected cues by start frame, showing text, anchor
and SRT membership. This is a text preview of the full sequence. Program
shows the composited image with timeline visibility.

File → Export Subtitles writes sidecars without video. For example,
choosing movie.srt with two English tracks produces movie.S01.en.srt
and movie.S02.en.srt. The track index keeps duplicate languages separate.
Only the explicit legacy option scans video Text clips, including titles.

Sidecars use UTF-8, omit styling and placement, and clip to the half-open
export range. Time zero is the selected In point, or sequence start for
whole-sequence exports. Each clipped boundary rounds independently to
the nearest millisecond, with ties up. Empty ranges, blank text lines and
unrepresentable cues fail preflight. Review the listed existing files
and check the overwrite control before submitting again. Staged sidecars are published after
successful encoding. On volumes without hard links, publication uses exclusive file creation and a copy. Cancellation or an encoder failure can leave partial video or
numbered PNG frames. The PNG encoder never replaces existing frames.

## Editing and appearance

Open Window → Captions. Select a row or Shift-click to extend the selection.
Apply text edits before switching rows. Named styles can be linked across sequences in the project. Save by name, Link another track, Save again to update
linked instances or Detach to keep a copy. Saved values live on their
owning tracks, including after detach. Deleting every owner removes the
preset. A cue override replaces the track style. A span overrides the
resolved fill, weight, slant and underline for the selected graphemes.
Reset removes cue overrides and spans. Changing a style leaves position,
alignment and safe margins in the separate placement editor.

Size is a percentage of picture height. Spacing, padding, corners, stroke,
glow and shadow use em units. Leading is a line height multiplier.
Colors are RRGGBBAA in working RGB. The fixed order is box, shadow,
glow, outline, fill. Alpha zero disables a component. Bypass keeps the
fill. Install matching fonts on every rendering machine. The secondary
fixture font in tests uses original H outlines assigned to several
scripts for deterministic layout tests, not typographic reference art.

Motion uses local frames. A and B select units starting at zero, excluding
B. Blank B means all remaining units. Enter word intervals like
0-8 9-23 for two Unicode words. Clear the field and apply word times
to return to automatic timing before replacing words. Graphemes and lines
use automatic timing. A graphic copies one cue to a new Text source and
retains its timed source for delivery. Choose a free V track and suppress
the source to prevent duplicate burn. Titles use the same renderer when
explicitly styled. Restoring a title returns to its legacy controls.
Edits to the graphic text invalidate copied span and word indices.

Quality checks the sequence or marked range. Times are in sequence
frames, regardless of source rate. Click a warning to seek. Check again
after edits. Reflow previews manual breaks before Apply and rejects
locked, timed or emphasized text. Bounds include effect padding and
conservatively include the travel of an active slide.

## File exchange

Choose a .vtt or .ass extension for standalone export. Video companion
files still use SRT. Import previews spill overlapping cues into new lanes.
WebVTT supports UTF-8 identifiers, percentage line, position and size,
and horizontal alignment. Integer line numbers, regions and CSS are
unsupported. Markup stays literal. ASS requires PlayResX/Y and standard
v4+ field order. It reads named styles, primary color, font, basic weight,
italic, underline, margins, alignment, layers and leading pos/an overrides.
Coordinates scale with the aperture. Expect rounding within one output
pixel at the anchor. Players can differ in wrapping, baselines and fonts.
Script attachments are never loaded. ASS export refuses override syntax
in text. Neither format carries motion, precise spans or effect stacks.
Limits are 16 MiB input, 50,000 rich cues and 256 import lanes. WebVTT
rounds to milliseconds and ASS to centiseconds.

## Speech and translation

Mark In and Out (up to one hour), then select Speech. Enter a local
whisper.cpp model path and language. Install whisper-cli on PATH.
Oak uses the rendered mono 16 kHz mix, never uploads audio, and discards
temporary PCM and JSON after recognition. Edit the result as one phrase
per line, such as `25 40 | Ada | Hello!`. Frames are absolute. Adjacent
words with zero duration share a phrase. Multi-word phrases divide that
interval evenly. Set the minimum gap to zero for continuous speech.
Generate always creates a new track. For a local smoke test set
OAK_TEST_WAV to a 4-second recording saying “This is a test of the video
editor. Welcome to the show.” and OAK_TEST_MODEL to the English model,
then run the native_captions_provider test.

Choose a cue, Translate, and a new name and language. Duplicate makes
an offline copy. Selecting the resulting row shows the source beside it.
A warning flags a changed or removed source. For machine translation,
enter a LibreTranslate /translate endpoint (HTTPS or local loopback).
Confirm before sending. Retry sends only unresolved rows for that server
and language. No API key is stored. A request already sent may run to its
timeout. Check the count and select rows to review results before creating
the new track. Rows with missing results or span emphasis keep original
text for manual translation. Word timings cannot be inferred for changed
translations. The source and prior translations are never overwritten.

## Delivery matrix and keyboard workflow

| Output | Selection | Appearance |
| --- | --- | --- |
| Burn | Any visible combination, override per export | Glyphs, spans, effects, motion and independent placements |
| SRT | One UTF-8 file per selected lane, standalone or alongside video | Plain text and time |
| WebVTT | One standalone file per lane | Percentage cue box and alignment |
| ASS v4+ | One standalone file per lane | Basic styles, margins, layer, alignment and position |
| Matroska | H.264 video and independent UTF-8 SubRip streams | Player controls layout and language |

In Export Media choose Matroska, H.264 and an .mkv path. Embed is
independent of Burn and SRT. Clear Burn to avoid double captions. Choose
one default stream at most and mark forced streams independently. Set the
title and language on the timeline. An FFmpeg executable with SRT support
must be available on PATH. The remux copies encoded video and audio and
stages the result beside the destination. Allow free space for both
versions. Players often display only one stream and may ignore flags.
Use Burn for simultaneous fixed positions. Embedded MP4, CEA-608/708
and OP-47 delivery are unsupported.

In the panel, click a row to seek. Shift-click adds rows. Use the text
caret with the playhead for Split. Enter inserts a line break. Apply
commits the edit. Use the project Undo and Redo commands after leaving
the text field. Review the selection scope before batch changes. Word
times and emphasis must be reset explicitly before destructive text edits.
