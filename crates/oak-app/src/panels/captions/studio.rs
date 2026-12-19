use super::*;
use provider::{Control, Replies};
use quercus_engine_rs::captions::{Segment, Track, segment};
use std::sync::atomic::Ordering;
type Key = (u64, u64);
type Range = (i64, i64);
pub(super) struct Studio {
	control: Option<Control>,
	pending: Option<Result<Review, String>>,
	pub(super) speech: Entity<TextareaState>,
	mix: Option<(Key, Range)>,
	batch: Option<(Key, Id, String, String)>,
	answers: Replies,
	consent: Option<(String, Id, String, Key)>,
}
impl Drop for Studio {
	fn drop(&mut self) {
		if let Some(c) = &self.control {
			c.cancel()
		}
	}
}
enum Review {
	Transcript(Key, Range, String),
	Translation(Key, Id, String, String, Replies),
}
impl Studio {
	pub(super) fn new(w: &mut Window, cx: &mut App) -> Self {
		Self {
			control: None,
			pending: None,
			speech: cx.new(|cx| TextareaState::new(w, cx).rows(7)),
			mix: None,
			batch: None,
			answers: Replies::new(),
			consent: None,
		}
	}
}
impl<E: AppEngine> CaptionsPanel<E> {
	fn live(&self, cx: &App) -> Option<Key> {
		let e = self.engine.read(cx);
		Some((e.current_sequence_id()?, e.caption_revision()))
	}
	fn in_out(&self, cx: &App) -> Option<Range> {
		self.engine.read(cx).workarea().map(|(a, b)| (a.0, b.0))
	}
	fn launch(
		&mut self,
		run: impl FnOnce(Control) -> Result<Review, String> + Send + 'static,
		cx: &mut Context<Self>,
	) {
		let ctl = Control::default();
		self.studio.control = Some(ctl.clone());
		let ex = cx.background_executor().clone();
		cx.spawn(async move |this, cx| {
			let result = ex.spawn(async move { run(ctl) }).await;
			let _ = this.update(cx, |p, cx| {
				p.studio.pending = Some(result);
				cx.notify()
			});
		})
		.detach();
		let ex = cx.background_executor().clone();
		cx.spawn(async move |this, cx| {
			loop {
				ex.timer(std::time::Duration::from_millis(250)).await;
				if !this
					.update(cx, |p, cx| {
						cx.notify();
						p.studio.control.is_some()
					})
					.unwrap_or(false)
				{
					break;
				}
			}
		})
		.detach()
	}
	pub(super) fn poll_review(&mut self, w: &mut Window, cx: &mut Context<Self>) {
		let Some(result) = self.studio.pending.take() else {
			return;
		};
		if self
			.studio
			.control
			.take()
			.is_some_and(|v| v.check().is_err())
		{
			self.message = "Cancelled".into();
			return;
		}
		match result {
			Err(e) => self.message = e,
			Ok(Review::Transcript(k, r, text))
				if Some(k) == self.live(cx) && Some(r) == self.in_out(cx) =>
			{
				self.studio.mix = Some((k, r));
				self.studio
					.speech
					.update(cx, |s, cx| s.set_value(text, w, cx));
			}
			Ok(Review::Translation(k, id, lang, endpoint, replies)) if Some(k) == self.live(cx) => {
				if self.studio.batch.as_ref() != Some(&(k, id, lang.clone(), endpoint.clone())) {
					self.studio.answers.clear()
				}
				self.studio.batch = Some((k, id, lang, endpoint));
				self.studio.answers.extend(replies);
				let count = self
					.doc
					.tracks
					.iter()
					.find(|t| t.id == id)
					.map_or(0, |t| t.cues.len());
				self.message = format!("{} / {count}", self.studio.answers.len());
			}
			_ => self.message = "Sequence changed. Run again.".into(),
		}
	}
	pub(super) fn studio_view(&self, mut d: gpui_kit::Div, cx: &Context<Self>) -> gpui_kit::Div {
		let b = |k| self.button(k, false, cx);
		if let Some(ctl) = &self.studio.control {
			return d
				.child(format!("{} %", ctl.progress.load(Ordering::Relaxed)))
				.child(b("stopJob"));
		}
		d = d
			.child(self.tool_field("laneName", cx))
			.child(self.tool_field("lang", cx));
		if self.tools.tab == "speech" {
			d = d
				.child(tr("captions.local"))
				.child(self.tool_field("model", cx))
				.child(b("recognize"))
				.child(tr("captions.transcript"))
				.child(Textarea::new(&self.studio.speech));
			for k in ["columns", "lines", "pause", "minGap", "maximum"] {
				d = d.child(self.tool_field(k, cx))
			}
			return d.child(b("generate"));
		}
		d = d
			.child(b("duplicate"))
			.child(self.tool_field("endpoint", cx))
			.child(tr("captions.external"))
			.child(b(if self.studio.consent.is_some() {
				"sendText"
			} else {
				"translateBatch"
			}));
		if let Some((i, j)) = self.current.and_then(|id| self.doc.locate(id)) {
			let t = &self.doc.tracks[i];
			let c = &t.cues[j];
			if t.cues.iter().any(|c| !c.spans.is_empty()) {
				d = d.child(tr("captions.manualSpans"))
			}
			if let Some(link) = &c.source {
				let original = self
					.doc
					.locate(link.id)
					.map(|(i, j)| &self.doc.tracks[i].cues[j].text)
					.unwrap_or(&link.text);
				d = d.child(pair(original, &c.text));
				if self.doc.stale_translation(c) {
					d = d.child(tr("captions.stale"))
				}
			}
			if self
				.studio
				.batch
				.as_ref()
				.is_some_and(|(key, id, lang, url)| {
					*id == t.id
						&& self.live(cx) == Some(*key)
						&& lang == &self.tools.get("lang", cx)
						&& url == &self.tools.get("endpoint", cx)
				}) {
				let a = &self.studio.answers;
				d = d
					.child(format!("{}/{}", a.len(), t.cues.len()))
					.child(pair(&c.text, a.get(&c.id).map_or("⚠", String::as_str)))
					.child(b("applyBatch"))
			}
		}
		d
	}
	pub(super) fn studio_action(&mut self, k: &str, cx: &mut Context<Self>) -> Result<(), String> {
		if let Some(c) = &self.studio.control {
			if k == "stopJob" {
				c.cancel();
				return Ok(());
			}
			return Err("Job running".into());
		}
		let key = self.live(cx).ok_or("Select a sequence")?;
		if self.key != Some(key) {
			return Err("Refresh the timeline".into());
		}
		let lang = self.tools.get("lang", cx);
		let name = self.tools.get("laneName", cx);
		if lang
			.split('-')
			.any(|s| s.is_empty() || s.len() > 8 || !s.bytes().all(|b| b.is_ascii_alphanumeric()))
			|| name.trim().is_empty()
		{
			return Err("Choose a name and language code".into());
		}
		if k == "recognize" || k == "generate" {
			let range = self.in_out(cx).ok_or("Set In and Out first")?;
			if k == "recognize" {
				let model = self.tools.get("model", cx);
				if !std::path::Path::new(&model).is_file() {
					return Err("Choose a local whisper.cpp model".into());
				}
				let e = self.engine.read(cx);
				let tb = e.sequence_time_base();
				let task = e.speech_mix(range)?;
				self.launch(
					move |ctl| {
						provider::recognize(task, range, tb, model, lang, ctl)
							.map(|s| Review::Transcript(key, range, s))
					},
					cx,
				);
				return Ok(());
			}
			if self.studio.mix.is_some_and(|v| v != (key, range)) {
				return Err("Stale transcript. Run recognition again.".into());
			}
			let v = |k| {
				self.tools
					.get(k, cx)
					.parse::<i64>()
					.map_err(|_| format!("Invalid {k}"))
			};
			let cfg = Segment {
				columns: v("columns")?.try_into().map_err(|_| "Invalid width")?,
				lines: v("lines")?.try_into().map_err(|_| "Invalid lines")?,
				max: v("maximum")?,
				gap: v("minGap")?,
				pause: v("pause")?,
			};
			let mut t = Track::new(name, lang);
			t.cues = segment(&self.studio.speech.read(cx).value(), range, cfg)?;
			let mut next = self.doc.clone();
			next.tracks.push(t);
			self.commit(next, cx)?;
			self.studio.mix = self.live(cx).map(|key| (key, range));
			return Ok(());
		}
		let (i, _) = self
			.current
			.and_then(|id| self.doc.locate(id))
			.ok_or("Choose a source cue")?;
		let t = &self.doc.tracks[i];
		let id = t.id;
		let source = t.language.clone();
		let endpoint = self.tools.get("endpoint", cx);
		let same = self.studio.batch.as_ref() == Some(&(key, id, lang.clone(), endpoint.clone()));
		match k {
			"duplicate" => {
				self.commit(self.doc.translation(id, &name, &lang, &Replies::new())?, cx)
			}
			"translateBatch" => {
				self.studio.consent = Some((endpoint, id, lang, key));
				Ok(())
			}
			"sendText" => {
				if self.studio.consent.take() != Some((endpoint.clone(), id, lang.clone(), key)) {
					return Err("Confirm the destination and language again".into());
				}
				let rows = t
					.cues
					.iter()
					.filter(|c| {
						c.spans.is_empty() && (!same || !self.studio.answers.contains_key(&c.id))
					})
					.map(|c| (c.id, c.text.clone()))
					.collect();
				self.launch(
					move |ctl| {
						provider::translate(rows, endpoint.clone(), source, lang.clone(), ctl)
							.map(|r| Review::Translation(key, id, lang, endpoint, r))
					},
					cx,
				);
				Ok(())
			}
			"applyBatch" if same && !self.studio.answers.is_empty() => {
				let d = self
					.doc
					.translation(id, &name, &lang, &self.studio.answers)?;
				self.commit(d, cx)?;
				self.studio.batch = None;
				self.studio.answers.clear();
				Ok(())
			}
			_ => Err("Source changed. Retry translation.".into()),
		}
	}
}
fn pair(a: &str, b: &str) -> gpui_kit::Div {
	div()
		.flex()
		.gap_2()
		.child(div().flex_1().child(a.to_owned()))
		.child(div().flex_1().child(b.to_owned()))
}
