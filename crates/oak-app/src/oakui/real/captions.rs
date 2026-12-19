use super::*;
use quercus_engine_rs::captions::{Captions, Edit, Id};

impl RealEngine {
	pub(super) fn project_captions(&self, tracks: &mut [RealTrack]) -> Result<(), String> {
		if !tracks.iter().any(|t| t.kind == TrackKind::Subtitle) {
			return Ok(());
		}
		let doc = self.captions()?;
		for row in tracks.iter_mut().filter(|t| t.kind == TrackKind::Subtitle) {
			let Some(t) = doc.tracks.get(row.track_index) else {
				continue;
			};
			row.name = format!("S{} · {} ({})", row.track_index + 1, t.name, t.language).into();
			for cue in &t.cues {
				row.clips.push(RealClip {
					id: ClipId(super::super::engine::caption_key(cue.id)),
					range: FrameRange::new(Frame(cue.start), Frame(cue.end)),
					media_in: Frame(0),
					label: cue.text.clone().into(),
					color: clip_color(row.track_index as u64),
					block: NodeId::INVALID,
					multicam: false,
					in_transition: None,
					out_transition: None,
				});
			}
		}
		Ok(())
	}
	pub(super) fn caption_edit(
		&mut self,
		id: ClipId,
		all: &[ClipId],
		cx: &mut Context<Self>,
		op: impl FnOnce(&Self, &Captions, Id, Vec<Id>) -> Result<Edit, String>,
	) -> bool {
		if !self
			.tracks
			.iter()
			.any(|t| t.kind == TrackKind::Subtitle && t.clips.iter().any(|c| c.id == id))
		{
			return false;
		}
		let result = (|| {
			let doc = self.captions()?;
			let find = |clip: ClipId| {
				doc.tracks
					.iter()
					.flat_map(|t| &t.cues)
					.find(|c| super::super::engine::caption_key(c.id) == clip.0)
					.map(|c| c.id)
					.ok_or("Select only subtitles")
			};
			let primary = find(id)?;
			let group = all
				.iter()
				.map(|&clip| find(clip))
				.collect::<Result<Vec<_>, _>>()?;
			let next = doc.edited(op(self, &doc, primary, group)?)?;
			self.replace_captions(
				self.current_sequence_id().ok_or("No sequence")?,
				&doc,
				&next,
				cx,
			)
		})();
		if let Err(err) = result {
			self.edit_error = Some(err);
			cx.notify()
		}
		true
	}
	pub(super) fn caption_event(&mut self, event: &TimelineEvent, cx: &mut Context<Self>) -> bool {
		match *event {
			TimelineEvent::ClipTrimRequested {
				clip,
				edge,
				new_frame,
			} => self.caption_edit(clip, &[], cx, |_, doc, id, _| {
				let (i, j) = doc.locate(id).ok_or("Missing cue")?;
				let mut c = doc.tracks[i].cues[j].clone();
				match edge {
					TrimEdge::Start => c.start = new_frame.0,
					TrimEdge::End => c.end = new_frame.0,
				}
				Ok(Edit::Replace(doc.tracks[i].id, c))
			}),
			TimelineEvent::ClipMoveRequested {
				clip,
				new_track,
				new_start,
			} => {
				let ids = if self.selected_clips.contains(&clip) {
					self.selected_clips.clone()
				} else {
					vec![clip]
				};
				self.caption_edit(clip, &ids, cx, |engine, doc, primary, ids| {
					let (i, j) = doc.locate(primary).ok_or("Missing cue")?;
					let t = engine
						.tracks
						.get(new_track)
						.filter(|t| t.kind == TrackKind::Subtitle)
						.ok_or("Choose a subtitle lane")?;
					let destination = doc.tracks.get(t.track_index).ok_or("Missing track")?.id;
					Ok(Edit::Move {
						ids,
						primary,
						destination,
						delta: new_start.0.saturating_sub(doc.tracks[i].cues[j].start),
						copy: false,
					})
				})
			}
			_ => false,
		}
	}
}
