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
