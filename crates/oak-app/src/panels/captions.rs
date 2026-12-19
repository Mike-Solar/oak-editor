// Oak Video Editor - Non-Linear Video Editor
// Copyright (C) 2026 Oak Team
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

//! Virtualized subtitle editor. Reindex only on a document or filter change.
use super::{PanelFocused, commands::PanelCommandHandler};
use crate::{
	i18n::tr,
	oakui::{AppEngine, Monitor, component::text_input::text_input, engine::caption_key},
	widgets::timeline::{ClipId, Frame, TimelineEvent},
};
use gpui_kit::{
	App, Context, Entity, EventEmitter, FocusHandle, Focusable, MouseButton, Render,
	ScrollStrategy, UniformListScrollHandle, Window,
	base::input::InputState,
	colors::DefaultColors,
	component::{
		dock::{BasePanel, Panel, PanelEvent},
		input::{InputEvent, Textarea, TextareaState},
	},
	div,
	prelude::*,
	px, uniform_list,
};
use quercus_engine_rs::captions::{Captions, Change, Id};
use std::collections::HashSet;

#[derive(Default)]
struct Index {
	rows: Vec<(usize, usize)>,
	starts: Vec<i64>,
}
impl Index {
	fn build(doc: &Captions, filter: &str, find: &str) -> Self {
		let mut rows = vec![];
		for (i, t) in doc.tracks.iter().enumerate() {
			if !filter.is_empty()
				&& ![t.name.as_str(), &t.language, &format!("S{}", i + 1)]
					.iter()
					.any(|s| s.eq_ignore_ascii_case(filter))
			{
				continue;
			}
			for (j, c) in t.cues.iter().enumerate() {
				if c.text.contains(find) {
					rows.push((i, j))
				}
			}
		}
		rows.sort_by_key(|&(i, j)| (doc.tracks[i].cues[j].start, i));
		let starts = rows
			.iter()
			.map(|&(i, j)| doc.tracks[i].cues[j].start)
			.collect();
		Self { rows, starts }
	}
	fn follow(&self, time: i64) -> Option<usize> {
		let n = self.starts.partition_point(|s| *s <= time);
		let start = *self.starts.get(n.checked_sub(1)?)?;
		Some(self.starts.partition_point(|s| *s < start))
	}
}

mod audit;
mod design;
mod provider;
mod studio;
pub struct CaptionsPanel<E: AppEngine> {
	engine: Entity<E>,
	focus_handle: FocusHandle,
	doc: Captions,
	key: Option<(u64, u64)>,
	index: Index,
	scroll: UniformListScrollHandle,
	selected: HashSet<Id>,
	current: Option<Id>,
	follow: bool,
	last: Option<usize>,
	all: bool,
	newline: bool,
	fields: Vec<Entity<InputState>>,
	studio: studio::Studio,
	tools: design::Tools,
	text: Entity<TextareaState>,
	pending: Option<Captions>,
	message: String,
}
impl<E: AppEngine> CaptionsPanel<E> {
	pub fn new(engine: Entity<E>, w: &mut Window, cx: &mut Context<Self>) -> Self {
		let fields = [
			"filter",
			"find",
			"replaceText",
			"start",
			"end",
			"duration",
			"offset",
		]
		.into_iter()
		.map(|k| {
			let f = cx.new(|cx| {
				InputState::new(w, cx).placeholder(crate::i18n::tr_or(&format!("captions.{k}"), k))
			});
			cx.subscribe(&f, move |this, _, event: &InputEvent, cx| {
				if matches!(event, InputEvent::Change) {
					this.pending = None;
					this.message.clear();
					if matches!(k, "filter" | "find") {
						this.reindex(cx)
					}
					cx.notify()
				}
			})
			.detach();
			f
		})
		.collect();
		let text = cx.new(|cx| TextareaState::new(w, cx).rows(3));
		cx.subscribe(&text, |this, _, event: &InputEvent, cx| {
			if matches!(event, InputEvent::Change) && this.pending.take().is_some() {
				this.message.clear();
				cx.notify()
			}
		})
		.detach();
		cx.observe(&engine, |_, _, cx| cx.notify()).detach();
		let clock = engine.read(cx).program_clock().clone();
		cx.observe(&clock, |_, _, cx| cx.notify()).detach();
		Self {
			engine,
			focus_handle: cx.focus_handle(),
			studio: studio::Studio::new(w, cx),
			tools: design::Tools::new(w, cx),
			doc: Captions::default(),
			key: None,
			index: Index::default(),
			scroll: UniformListScrollHandle::new(),
			selected: HashSet::new(),
			current: None,
			follow: true,
			last: None,
			all: false,
			newline: true,
			fields,
			text,
			pending: None,
			message: String::new(),
		}
	}
	fn val(&self, i: usize, cx: &App) -> String {
		self.fields[i].read(cx).value().to_string()
	}
	fn set(&mut self, i: usize, v: String, w: &mut Window, cx: &mut Context<Self>) {
		self.fields[i].update(cx, |f, cx| f.set_value(v, w, cx))
	}
	fn reindex(&mut self, cx: &App) {
		self.index = Index::build(&self.doc, self.val(0, cx).trim(), &self.val(1, cx));
		self.last = None;
	}
	fn refresh(&mut self, w: &mut Window, cx: &mut Context<Self>) {
		let e = self.engine.read(cx);
		let key = e.current_sequence_id().map(|s| (s, e.caption_revision()));
		if key == self.key {
			return;
		}
		self.tools.report = None;
		let doc = e.captions();
		if self.key.is_some()
			&& self.key.map(|k| k.0) == key.map(|k| k.0)
			&& doc.as_ref().ok() == Some(&self.doc)
		{
			self.key = key;
			return;
		}
		let previous = self
			.current
			.and_then(|id| self.doc.locate(id))
			.map(|(i, j)| self.doc.tracks[i].cues[j].clone());
		let from_panel = self.key.is_none();
		self.key = key;
		self.pending = None;
		self.message = doc.as_ref().err().cloned().unwrap_or_default();
		self.doc = doc.unwrap_or_default();
		self.reindex(cx);
		let alive = self
			.doc
			.tracks
			.iter()
			.flat_map(|t| t.cues.iter().map(|c| c.id))
			.collect::<HashSet<_>>();
		self.selected.retain(|id| alive.contains(id));
		self.current = self.current.filter(|id| self.selected.contains(id));
		if let Some(id) = self.current {
			let (i, j) = self.doc.locate(id).unwrap();
			if from_panel || previous.as_ref() != Some(&self.doc.tracks[i].cues[j]) {
				if !from_panel
					&& previous.is_some_and(|c| {
						self.text.read(cx).value().as_ref() != c.text
							|| self.val(3, cx) != c.start.to_string()
							|| self.val(4, cx) != c.end.to_string()
							|| self.val(5, cx) != (c.end - c.start).to_string()
					}) {
					self.message = "Cue changed. Re-select it to reload before applying.".into();
					self.current = None;
				} else {
					self.load(id, w, cx)
				}
			}
		}
	}
	fn dirty(&self, cx: &App) -> bool {
		self.current
			.and_then(|id| self.doc.locate(id))
			.is_some_and(|(i, j)| {
				let c = &self.doc.tracks[i].cues[j];
				self.text.read(cx).value().as_ref() != c.text
					|| self.val(3, cx) != c.start.to_string()
					|| self.val(4, cx) != c.end.to_string()
					|| self.val(5, cx) != (c.end - c.start).to_string()
			})
	}
	fn load(&mut self, id: Id, w: &mut Window, cx: &mut Context<Self>) {
		let Some((i, j)) = self.doc.locate(id) else {
			return;
		};
		self.sync_style(i, j, w, cx);
		let c = self.doc.tracks[i].cues[j].clone();
		self.text.update(cx, |f, cx| f.set_value(c.text, w, cx));
		for (k, t) in [c.start, c.end, c.end - c.start].into_iter().enumerate() {
			self.set(k + 3, t.to_string(), w, cx)
		}
	}
	fn choose(&mut self, row: usize, extend: bool, w: &mut Window, cx: &mut Context<Self>) {
		if self.dirty(cx) {
			self.message = "Apply or reset edits first".into();
			cx.notify();
			return;
		}
		let Some(&(i, j)) = self.index.rows.get(row) else {
			return;
		};
		let c = &self.doc.tracks[i].cues[j];
		let (id, time) = (c.id, c.start);
		self.pending = None;
		self.message.clear();
		if !extend {
			self.selected.clear()
		}
		self.selected.insert(id);
		self.current = Some(id);
		self.load(id, w, cx);
		self.scroll.scroll_to_item(row, ScrollStrategy::Center);
		self.engine.update(cx, |e, cx| {
			e.set_selected_clips(
				self.selected
					.iter()
					.map(|id| ClipId(caption_key(*id)))
					.collect(),
				cx,
			);
			e.apply_timeline_event(&TimelineEvent::PlayheadChanged(Frame(time)), cx);
		});
		cx.notify()
	}
	fn ids(&self) -> Vec<Id> {
		if self.all {
			self.index
				.rows
				.iter()
				.map(|&(i, j)| self.doc.tracks[i].cues[j].id)
				.collect()
		} else {
			self.selected.iter().copied().collect()
		}
	}
	fn commit(&mut self, next: Captions, cx: &mut Context<Self>) -> Result<(), String> {
		let (seq, _) = self.key.ok_or("Missing sequence")?;
		self.engine
			.update(cx, |e, cx| e.replace_captions(seq, &self.doc, &next, cx))?;
		self.key = None;
		self.pending = None;
		self.message.clear();
		cx.notify();
		Ok(())
	}
	fn action(&mut self, k: &str, w: &mut Window, cx: &mut Context<Self>) -> Result<(), String> {
		if k == "stopJob" {
			return self.studio_action(k, cx);
		}
		if k != "apply" {
			self.pending = None;
			self.message.clear();
			if k == "reset" {
				if let Some(id) = self.current {
					self.load(id, w, cx)
				}
				return Ok(());
			}
			if self.dirty(cx) && !matches!(k, "follow" | "matches" | "selected" | "↵" | "␣") {
				return Err("Apply or reset edits first".into());
			}
		}
		let at = self.engine.read(cx).clock_frame(Monitor::Program, cx).0;
		let num = |n| {
			self.val(n, cx)
				.trim()
				.parse::<i64>()
				.map_err(|_| "Enter whole frames".to_string())
		};
		let ids = if matches!(k, "merge" | "split" | "gap") {
			vec![self.current.ok_or("Select a cue")?]
		} else {
			self.ids()
		};
		let next = match k {
			"◀" | "▶" => {
				let p = self
					.index
					.rows
					.iter()
					.position(|&(i, j)| Some(self.doc.tracks[i].cues[j].id) == self.current);
				let n = p.map_or(0, |i| {
					if k == "◀" {
						i.saturating_sub(1)
					} else {
						i + 1
					}
				});
				self.choose(n, false, w, cx);
				return Ok(());
			}
			"follow" => {
				self.follow = !self.follow;
				self.last = None;
				return Ok(());
			}
			"matches" | "selected" => {
				self.all = !self.all;
				self.pending = None;
				self.message.clear();
				return Ok(());
			}
			"↵" | "␣" => {
				self.newline = !self.newline;
				return Ok(());
			}
			"apply" => {
				if let Some(plan) = self.pending.clone() {
					return self.commit(plan, cx);
				}
				let id = self.current.ok_or("Select a cue")?;
				let (i, j) = self.doc.locate(id).ok_or("Missing cue")?;
				let mut c = self.doc.tracks[i].cues[j].clone();
				let dur = num(5)?;
				let end = num(4)?;
				c.end = if dur != c.end - c.start && end == c.end {
					num(3)?.checked_add(dur).ok_or("Invalid duration")?
				} else {
					end
				};
				c.start = num(3)?;
				let value = self.text.read(cx).value().to_string();
				if c.text != value {
					c.revise_text(value)?;
				}
				self.doc.edited(quercus_engine_rs::captions::Edit::Replace(
					self.doc.tracks[i].id,
					c,
				))?
			}
			"split" => {
				let id = self.current.ok_or("Select a cue")?;
				let (i, j) = self.doc.locate(id).ok_or("Missing cue")?;
				if self.text.read(cx).value().as_ref() != self.doc.tracks[i].cues[j].text {
					return Err("Apply text changes first".into());
				}
				self.doc.change(
					&ids,
					Change::Split {
						frame: at,
						caret: self.text.read(cx).cursor(),
					},
				)?
			}
			"merge" => self.doc.change(
				&ids,
				Change::Merge {
					newline: self.newline,
				},
			)?,
			"gap" => self.doc.change(&ids, Change::Gap(num(6)?))?,
			"offset" => self.doc.change(&ids, Change::Offset(num(6)?))?,
			"replaceText" => {
				let plan = self
					.doc
					.change(&ids, Change::Replace(self.val(1, cx), self.val(2, cx)))?;
				let changes = self
					.doc
					.tracks
					.iter()
					.flat_map(|t| &t.cues)
					.zip(plan.tracks.iter().flat_map(|t| &t.cues))
					.filter(|(a, b)| a.text != b.text)
					.collect::<Vec<_>>();
				if changes.is_empty() {
					return Err("No matches".into());
				}
				self.message = format!(
					"{} × {}\n{}",
					changes.len(),
					tr("captions.apply"),
					changes
						.iter()
						.take(5)
						.map(|(a, b)| format!("{} → {}", a.text, b.text))
						.collect::<Vec<_>>()
						.join("\n")
				);
				self.pending = Some(plan);
				return Ok(());
			}
			_ => return self.design(k, w, cx),
		};
		self.commit(next, cx)
	}
	fn button(&self, k: &'static str, on: bool, cx: &Context<Self>) -> impl IntoElement + use<E> {
		let colors = cx.default_colors();
		let label = if k.is_ascii() {
			crate::i18n::tr_or(&format!("captions.{k}"), k).to_string()
		} else {
			k.to_string()
		};
		super::chip(colors, label)
			.id(k)
			.cursor_pointer()
			.when(on, |d| d.border_color(colors.selected))
			.on_click(cx.listener(move |this, _: &gpui_kit::ClickEvent, w, cx| {
				if let Err(err) = this.action(k, w, cx) {
					this.message = err
				}
				cx.notify()
			}))
	}
}
impl<E: AppEngine> Render for CaptionsPanel<E> {
	fn render(&mut self, w: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
		self.refresh(w, cx);
		self.refresh_report(cx);
		self.poll_review(w, cx);
		let now = self.engine.read(cx).clock_frame(Monitor::Program, cx).0;
		if self.follow {
			let p = self.index.follow(now);
			if p != self.last {
				if let Some(i) = p {
					self.scroll.scroll_to_item(i, ScrollStrategy::Center)
				}
				self.last = p
			}
		}
		let colors = cx.default_colors().clone();
		let list = uniform_list(
			"caption-list",
			self.index.rows.len(),
			cx.processor(move |this, range: std::ops::Range<usize>, _, cx| {
				let colors = cx.default_colors().clone();
				range
					.map(|n| {
						let (i, j) = this.index.rows[n];
						let t = &this.doc.tracks[i];
						let c = &t.cues[j];
						div()
							.id(("caption-row", n))
							.h(px(44.))
							.overflow_hidden()
							.cursor_pointer()
							.when(this.selected.contains(&c.id), |d| d.bg(colors.selected))
							.child(format!(
								"{} S{} · {} [{}]  {} – {}",
								if (c.start..c.end).contains(&now) {
									"▶"
								} else {
									""
								},
								i + 1,
								t.name,
								t.language,
								c.start,
								c.end
							))
							.child(
								div()
									.truncate()
									.child(c.text.lines().collect::<Vec<_>>().join(" ↵ ")),
							)
							.on_click(cx.listener(move |this, e: &gpui_kit::ClickEvent, w, cx| {
								this.choose(n, e.modifiers().shift, w, cx)
							}))
					})
					.collect::<Vec<_>>()
			}),
		)
		.track_scroll(&self.scroll)
		.flex_1();
		let row = || div().flex().flex_wrap().gap_1().items_center();
		let field = |i: usize| {
			div().flex_1().min_w(px(55.)).child(
				text_input(("caption-field", i), cx)
					.state(self.fields[i].downgrade())
					.appearance(true),
			)
		};
		let b = |k| self.button(k, false, cx);
		div()
			.id("caption-editor")
			.track_focus(&self.focus_handle)
			.size_full()
			.flex()
			.flex_col()
			.gap_1()
			.p_1()
			.text_sm()
			.text_color(colors.text)
			.on_mouse_down(
				MouseButton::Left,
				cx.listener(|_, _, _, cx| cx.emit(PanelFocused)),
			)
			.on_key_down(cx.listener(|this, e: &gpui_kit::KeyDownEvent, w, cx| {
				let k = match e.keystroke.key.as_str() {
					"pageup" => "◀",
					"pagedown" => "▶",
					_ => return,
				};
				let _ = this.action(k, w, cx);
				cx.stop_propagation()
			}))
			.child(row().child(field(0)).child(field(1)))
			.child(
				row()
					.child(b("◀"))
					.child(b("▶"))
					.child(self.button("follow", self.follow, cx))
					.child(b(if self.all { "matches" } else { "selected" }))
					.child(format!("{}", self.index.rows.len())),
			)
			.child(list)
			.child(
				div()
					.id("caption-style")
					.max_h(px(245.))
					.overflow_y_scroll()
					.child(self.tools_view(cx)),
			)
			.child(
				div()
					.id("caption-tools")
					.max_h(px(235.))
					.overflow_y_scroll()
					.flex()
					.flex_col()
					.gap_1()
					.child(row().child(field(2)).child(b("replaceText")))
					.child(Textarea::new(&self.text))
					.child(
						row()
							.child("I")
							.child(field(3))
							.child("O")
							.child(field(4))
							.child("Δ")
							.child(field(5)),
					)
					.child(
						row()
							.child(b("apply"))
							.child(b("reset"))
							.child(b("split"))
							.child(b("merge"))
							.child(b(if self.newline { "↵" } else { "␣" })),
					)
					.child(row().child(field(6)).child(b("gap")).child(b("offset")))
					.child(self.message.clone()),
			)
	}
}

impl<E: AppEngine> EventEmitter<PanelEvent> for CaptionsPanel<E> {}

impl<E: AppEngine> EventEmitter<PanelFocused> for CaptionsPanel<E> {}

impl<E: AppEngine> Focusable for CaptionsPanel<E> {
	fn focus_handle(&self, _cx: &App) -> FocusHandle {
		self.focus_handle.clone()
	}
}

impl<E: AppEngine> BasePanel for CaptionsPanel<E> {
	fn panel_name(&self) -> &'static str {
		crate::panels::ids::CAPTION_PANEL
	}
}

impl<E: AppEngine> Panel for CaptionsPanel<E> {
	fn title(&mut self, _window: &mut Window, _cx: &mut Context<Self>) -> impl IntoElement {
		crate::i18n::tr("captions.panel")
	}
}
impl<E: AppEngine> PanelCommandHandler for CaptionsPanel<E> {}
#[cfg(test)]
mod tests;
