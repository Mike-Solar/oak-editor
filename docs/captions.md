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
