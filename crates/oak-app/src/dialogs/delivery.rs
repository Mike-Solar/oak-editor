use super::*;
use quercus_engine_rs::captions::{Captions, Delivery};
use std::path::PathBuf;
pub(crate) struct Outputs {
	pub doc: Captions,
	pub choice: Delivery,
	pub standalone: Option<(u64, PathBuf)>,
	pub legacy: bool,
	pub error: String,
	pub(crate) approved: bool,
	pending: Vec<PathBuf>,
	preview_tick: Option<i64>,
}
impl Outputs {
	pub fn new(result: Result<Captions, String>, standalone: Option<(u64, PathBuf)>) -> Self {
		let (doc, error) = match result {
			Ok(doc) => (doc, String::new()),
			Err(e) => (Captions::default(), e),
		};
		let mut choice = doc.delivery();
		if standalone.is_some() {
			choice.sidecars = std::mem::take(&mut choice.burn);
		}
		Self {
			doc,
			choice,
			standalone,
			legacy: false,
			error,
			preview_tick: None,
			approved: false,
			pending: vec![],
		}
	}
	pub fn confirm(&mut self, paths: Vec<PathBuf>, cx: &mut Context<Self>) -> Option<Vec<PathBuf>> {
		let existing = paths.into_iter().filter(|p| p.exists()).collect::<Vec<_>>();
		if !existing.is_empty() && (existing != self.pending || !self.approved) {
			self.error.clear();
			self.pending = existing;
			self.approved = false;
			cx.notify();
			return None;
		}
		self.pending.clear();
		self.approved = false;
		self.error.clear();
		cx.notify();
		Some(existing)
	}
	fn extension(&self) -> String {
		self.standalone
			.as_ref()
			.and_then(|(_, p)| p.extension()?.to_str())
			.unwrap_or("srt")
			.to_ascii_uppercase()
	}
	fn times(&self) -> Vec<i64> {
		let mut times = self
			.doc
			.tracks
			.iter()
			.filter(|t| {
				self.choice.burn.contains(&t.id)
					|| self.choice.sidecars.contains(&t.id)
					|| self.choice.streams.iter().any(|s| s.id == t.id)
			})
			.flat_map(|t| t.cues.iter().map(|c| c.start))
			.collect::<Vec<_>>();
		times.sort_unstable();
		times.dedup();
		times
	}
	fn preview(&self, tick: i64) -> String {
		self.doc
			.tracks
			.iter()
			.enumerate()
			.filter_map(|(i, t)| {
				let c = t.active(tick)?;
				let burn = self.choice.burn.contains(&t.id);
				let side = self.choice.sidecars.contains(&t.id);
				let embedded = self.choice.streams.iter().any(|s| s.id == t.id);
				if !burn && !side && !embedded {
					return None;
				}
				let anchor = c.layout.as_ref().unwrap_or(&t.layout).anchor as usize;
				Some(format!(
					"S{} {}{}  {}",
					i + 1,
					if burn {
						["↖", "↑", "↗", "←", "•", "→", "↙", "↓", "↘"][anchor]
					} else {
						""
					},
					if side {
						format!(" {}", self.extension())
					} else {
						String::new()
					},
					format!("{}{}", if embedded { "MKV " } else { "" }, c.text)
				))
			})
			.collect::<Vec<_>>()
			.join("\n")
	}
	fn stream(&mut self, i: usize, k: &str) {
		let id = self.doc.tracks[i].id;
		self.pending.clear();
		self.approved = false;
		self.error.clear();
		let list = &mut self.choice.streams;
		if k == "stream" {
			if list.iter().any(|s| s.id == id) {
				list.retain(|s| s.id != id)
			} else {
				list.push(quercus_engine_rs::captions::SubtitleStream {
					id,
					default: false,
					forced: false,
				})
			}
		} else if k == "defaultStream" {
			for s in list {
				s.default = s.id == id && !s.default
			}
		} else if let Some(s) = list.iter_mut().find(|s| s.id == id) {
			s.forced ^= true
		}
	}
	fn toggle(&mut self, i: usize, sidecar: bool) {
		self.error.clear();
		self.preview_tick = None;
		self.pending.clear();
		self.approved = false;
		if i == usize::MAX {
			if self.standalone.is_some() {
				self.legacy = !self.legacy
			} else {
				self.choice.burn.clear()
			}
			return;
		}
		self.legacy = false;
		let list = if sidecar {
			&mut self.choice.sidecars
		} else {
			&mut self.choice.burn
		};
		let id = self.doc.tracks[i].id;
		if list.contains(&id) {
			list.retain(|x| *x != id)
		} else {
			list.push(id)
		}
	}
}
impl Render for Outputs {
	fn render(&mut self, _: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
		let colors = cx.default_colors().clone();
		let button = |label: String, i: usize, sidecar: bool, on: bool| {
			crate::panels::chip(&colors, format!("{} {label}", if on { "☑" } else { "☐" }))
				.id((
					if sidecar {
						"caption-file"
					} else {
						"caption-burn"
					},
					i,
				))
				.cursor_pointer()
				.when(on, |d| d.border_color(colors.selected))
				.on_click(cx.listener(move |this, _: &gpui_kit::ClickEvent, _, cx| {
					this.toggle(i, sidecar);
					cx.notify()
				}))
		};
		if !self.pending.is_empty() {
			let label = format!(
				"{} {}",
				if self.approved { "☑" } else { "☐" },
				i18n::tr("captions.replace")
			);
			return div()
				.flex()
				.flex_col()
				.gap_2()
				.child(
					crate::panels::chip(&colors, label)
						.id("confirm-overwrite")
						.cursor_pointer()
						.on_click(cx.listener(|this, _: &gpui_kit::ClickEvent, _, cx| {
							this.approved = !this.approved;
							cx.notify()
						})),
				)
				.child(
					div()
						.id("replacement-files")
						.max_h(px(130.))
						.overflow_y_scroll()
						.children(
							self.pending
								.iter()
								.map(|p| div().child(p.display().to_string())),
						),
				);
		}
		let mut form = div()
			.id("caption-delivery")
			.flex()
			.flex_col()
			.gap_1()
			.max_h(px(175.))
			.overflow_y_scroll()
			.text_sm();
		if let Some((_, path)) = &self.standalone {
			form = form.child(path.display().to_string()).child(button(
				i18n::tr("captions.legacy").to_string(),
				usize::MAX,
				false,
				self.legacy,
			));
		} else if !self.doc.tracks.is_empty() {
			form = form.child(button(
				i18n::tr("captions.clean").to_string(),
				usize::MAX,
				false,
				self.choice.burn.is_empty(),
			))
		}
		if self.standalone.is_none() && !self.doc.tracks.is_empty() {
			form = form.child(i18n::tr("captions.muxHint"))
		}
		if !self.legacy {
			for (i, t) in self.doc.tracks.iter().enumerate() {
				let mut row =
					div()
						.flex()
						.gap_1()
						.items_center()
						.child(div().flex_1().child(format!(
							"S{} · {} ({})",
							i + 1,
							t.name,
							t.language
						)));
				if self.standalone.is_none() {
					let stream = self.choice.streams.iter().find(|s| s.id == t.id);
					let mut options = div().flex().flex_wrap().gap_1();
					for (key, on) in [
						("stream", stream.is_some()),
						("defaultStream", stream.is_some_and(|s| s.default)),
						("forced", stream.is_some_and(|s| s.forced)),
					] {
						if key != "stream" && stream.is_none() {
							continue;
						}
						let label = crate::i18n::tr_or(&format!("captions.{key}"), key);
						options = options.child(
							crate::panels::chip(
								&colors,
								format!("{} {label}", if on { "☑" } else { "☐" }),
							)
							.id((key, i))
							.cursor_pointer()
							.on_click(cx.listener(
								move |this, _: &gpui_kit::ClickEvent, _, cx| {
									this.stream(i, key);
									cx.notify()
								},
							)),
						);
					}
					form = form.child(options.child(format!("S{}", i + 1)));
					row = row.child(button(
						i18n::tr("captions.burn").to_string(),
						i,
						false,
						self.choice.burn.contains(&t.id),
					))
				}
				form = form.child(row.child(button(
					self.extension(),
					i,
					true,
					self.choice.sidecars.contains(&t.id),
				)));
			}
		}
		if !self.legacy {
			let times = self.times();
			if let Some(&first) = times.first() {
				let tick = self.preview_tick.unwrap_or(first);
				let index = times.binary_search(&tick).unwrap_or(0);
				let jump = |label: &'static str, time: i64| {
					crate::panels::chip(&colors, label.to_string())
						.id(label)
						.cursor_pointer()
						.on_click(cx.listener(move |this, _: &gpui_kit::ClickEvent, _, cx| {
							this.preview_tick = Some(time);
							cx.notify()
						}))
				};
				form = form
					.child(
						div()
							.flex()
							.items_center()
							.gap_2()
							.child(jump("◀", times[index.saturating_sub(1)]))
							.child(format!("#{} · {}/{}", tick, index + 1, times.len()))
							.child(jump("▶", times[(index + 1).min(times.len() - 1)])),
					)
					.child(
						div()
							.bg(gpui_kit::rgb(0x17191c))
							.text_color(gpui_kit::rgb(0xffffff))
							.p_1()
							.child(self.preview(tick)),
					);
			}
		}
		if self.legacy || !self.choice.sidecars.is_empty() {
			form = form.child(i18n::tr(if self.extension() == "SRT" || self.legacy {
				"captions.plain"
			} else {
				"captions.richLoss"
			}))
		}
		div()
			.flex()
			.flex_col()
			.child(
				div()
					.text_color(gpui_kit::rgb(0xe5a23c))
					.child(self.error.clone()),
			)
			.child(form)
	}
}

#[test]
fn native_captions_output_selection() {
	use quercus_engine_rs::captions::{Cue, Track};
	let mut doc = Captions::default();
	for name in ["First", "Second", "Third"] {
		let mut t = Track::new(name, "en");
		t.cues.push(Cue::new(2, 22, name));
		doc.tracks.push(t);
	}
	doc.tracks[1].visible = false;
	let mut out = Outputs::new(Ok(doc.clone()), None);
	assert_eq!(out.times(), vec![2]);
	assert!(!out.preview(3).contains("Second"));
	out.toggle(1, true);
	out.toggle(1, false);
	assert!(out.preview(3).contains("Second"));
	out.toggle(usize::MAX, false);
	assert_eq!(out.choice.sidecars, vec![doc.tracks[1].id]);
	assert!(out.choice.burn.is_empty());
	out.stream(1, "stream");
	out.stream(1, "defaultStream");
	out.stream(2, "stream");
	out.stream(2, "defaultStream");
	out.stream(1, "forced");
	assert!(
		!out.choice.streams[0].default
			&& out.choice.streams[0].forced
			&& out.choice.streams[1].default
	);
	assert_eq!(out.doc, doc);
}
