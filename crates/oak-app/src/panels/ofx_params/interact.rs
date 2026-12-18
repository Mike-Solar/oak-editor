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

//! Custom OFX parameter surfaces live only while the matching card is expanded.
use super::{AppEngine, EffectId, Monitor};
use crate::oakui::ofx::{draw_control, key_symbol};
use gpui_kit::{
	App, Bounds, Context, Entity, FocusHandle, KeyDownEvent, KeyUpEvent, Keystroke, MouseButton,
	MouseDownEvent, MouseMoveEvent, MouseUpEvent, Pixels, Point, Render, Window, canvas, div, img,
	prelude::*, px,
};
use quercus_engine_rs::ofx::{Interact, create_parameter_interact};
use std::{
	cell::{Cell, RefCell},
	collections::HashMap,
	rc::{Rc, Weak},
};

thread_local! {
 static LIVE: RefCell<Vec<Weak<Interact>>>=const{RefCell::new(Vec::new())};
}

/// Close an in-flight plugin edit before undo, detach or project replacement.
pub(crate) fn release_controls() {
	let active = LIVE.take();
	for control in active.into_iter().filter_map(|w| w.upgrade()) {
		control.destroy();
	}
}

pub(super) struct Controls<E: AppEngine> {
	id: Option<u64>,
	views: HashMap<String, Option<Entity<Control<E>>>>,
}

impl<E: AppEngine> Default for Controls<E> {
	fn default() -> Self {
		Self {
			id: None,
			views: HashMap::new(),
		}
	}
}

impl<E: AppEngine> Controls<E> {
	pub(super) fn dragging(&self, cx: &App) -> bool {
		self.views.values().flatten().any(|v| v.read(cx).drag)
	}
	pub(super) fn get(&self, key: &str) -> Option<Entity<Control<E>>> {
		self.views.get(key)?.clone()
	}
	pub(super) fn prune(&mut self, engine: &E, effect: EffectId, cx: &App) {
		let id = engine.ofx_control_target(effect, cx).map(|t| t.0);
		if id != self.id {
			self.views.clear();
			self.id = id;
		}
		if self.views.is_empty() {
			return;
		}
		let params = engine
			.effect_params_at(effect, engine.clock_frame(Monitor::Program, cx))
			.unwrap_or_default();
		self.views.retain(|key, v| {
			if v.as_ref().is_some_and(|v| v.read(cx).drag) {
				return true;
			}
			params.iter().any(|p| {
				p.input_id == *key && p.flags & crate::oakui::engine::input_flags::HIDDEN == 0
			}) && v
				.as_ref()
				.is_none_or(|v| v.read(cx).control.parameter_size().is_some())
		});
	}
	pub(super) fn sync(
		&mut self,
		engine: &Entity<E>,
		effect: EffectId,
		window: &mut Window,
		cx: &mut App,
	) {
		self.prune(engine.read(cx), effect, cx);
		let Some(id) = self.id else { return };
		let e = engine.read(cx);
		let params = e
			.effect_params_at(effect, e.clock_frame(Monitor::Program, cx))
			.unwrap_or_default();
		for p in params {
			if p.flags & crate::oakui::engine::input_flags::HIDDEN != 0 {
				continue;
			}
			if !p.properties.iter().any(|(k, _)| k == "ofx_interact") {
				continue;
			}
			let key = p.input_id;
			let view =
				self.views.entry(key.clone()).or_insert_with(|| {
					let control = Rc::new(create_parameter_interact(id, &key)?);
					let size = control.parameter_size()?;
					LIVE.with_borrow_mut(|v| {
						v.retain(|w| w.strong_count() > 0);
						v.push(Rc::downgrade(&control));
					});
					Some(cx.new(|cx| {
						Control::new(engine.clone(), effect, id, control, size, window, cx)
					}))
				});
			if let Some(view) = view {
				view.update(cx, |_, cx| cx.notify());
			}
		}
	}
}

pub(super) struct Control<E: AppEngine> {
	engine: Entity<E>,
	effect: EffectId,
	id: u64,
	control: Rc<Interact>,
	preferred: (f64, f64),
	focus: FocusHandle,
	pub(super) bounds: Rc<Cell<Option<Bounds<Pixels>>>>,
	last: Option<std::sync::Arc<gpui_kit::RenderImage>>,
	misses: u8,
	enabled: bool,
	drag: bool,
	held: HashMap<String, (i32, String)>,
	last_time: f64,
}
impl<E: AppEngine> Control<E> {
	fn new(
		engine: Entity<E>,
		effect: EffectId,
		id: u64,
		control: Rc<Interact>,
		preferred: (f64, f64),
		window: &mut Window,
		cx: &mut Context<Self>,
	) -> Self {
		let focus = cx.focus_handle();
		cx.on_focus(&focus, window, |this, _, cx| {
			if let Some(t) = this.time(cx) {
				this.control.gain_focus(t);
			}
		})
		.detach();
		cx.on_blur(&focus, window, |this, _, cx| this.blur(cx))
			.detach();
		cx.on_release(|this, _| this.control.destroy()).detach();
		let this = cx.weak_entity();
		window
			.spawn(cx, async move |cx: &mut gpui_kit::AsyncWindowContext| {
				loop {
					cx.background_executor()
						.timer(std::time::Duration::from_millis(100))
						.await;
					let Ok(true) = cx.update(|_, app| {
						let Some(view) = this.upgrade() else {
							return false;
						};
						view.update(app, |s, cx| {
							if (1..=3).contains(&s.misses) {
								cx.notify();
							}
							if !s.enabled {
								return;
							}
							let before = quercus_engine_rs::node::undo_index();
							if let Some(time) = s.time(cx) {
								s.control.idle_at(time);
							}
							if quercus_engine_rs::node::undo_index() != before {
								s.changed(true, cx);
							}
							if s.control.take_redraw() | s.control.take_swap() {
								cx.notify();
							}
						});
						true
					}) else {
						break;
					};
				}
			})
			.detach();
		Self {
			engine,
			effect,
			id,
			control,
			preferred,
			focus,
			bounds: Default::default(),
			last: None,
			misses: 0,
			enabled: false,
			drag: false,
			held: Default::default(),
			last_time: 0.,
		}
	}
	fn time(&mut self, cx: &App) -> Option<f64> {
		if !self.enabled {
			return None;
		}
		let (id, t) = self.engine.read(cx).ofx_control_target(self.effect, cx)?;
		if id != self.id {
			return None;
		}
		self.last_time = t;
		Some(t)
	}
	fn changed(&self, finished: bool, cx: &mut Context<Self>) {
		self.engine
			.update(cx, |e, cx| e.ofx_control_changed(finished, cx));
		cx.notify();
	}
	fn blur(&mut self, cx: &mut Context<Self>) {
		self.held.clear();
		let time = self.time(cx).unwrap_or(self.last_time);
		self.control.lose_focus(time);
		if std::mem::take(&mut self.drag) {
			self.changed(true, cx);
		}
	}
	fn key(&mut self, k: &Keystroke, down: bool, cx: &mut Context<Self>) {
		let Some(time) = self.time(cx) else { return };
		if down {
			if k.modifiers.control || k.modifiers.platform {
				return;
			}
			let (sym, text) = self
				.held
				.entry(k.key.clone())
				.or_insert_with(|| key_symbol(k));
			self.control.key_down(*sym, text, time);
		} else if let Some((sym, text)) = self.held.remove(&k.key) {
			self.control.key_up(sym, &text, time);
		} else {
			return;
		}
		self.changed(true, cx);
	}
	fn pointer(&mut self, pos: Point<Pixels>, button: Option<bool>, cx: &mut Context<Self>) {
		let Some(time) = self.time(cx) else { return };
		let Some(rect) = self.bounds.get() else {
			return;
		};
		let Some((w, h)) = self.control.parameter_size() else {
			return;
		};
		let local = pos - rect.origin;
		let point = (
			f32::from(local.x) as f64 * w / f32::from(rect.size.width) as f64,
			(1. - f32::from(local.y) as f64 / f32::from(rect.size.height) as f64) * h,
		);
		match button {
			Some(true) => {
				self.drag = self.control.pen_down(point, time) == 0;
			}
			Some(false) if self.drag => {
				self.drag = false;
				self.control.pen_up(point, time);
			}
			None => {
				self.control.pen_motion(point, self.drag, time);
			}
			_ => return,
		}
		if self.drag || button.is_some() {
			self.changed(!self.drag, cx);
		} else {
			cx.notify();
		}
	}
}
impl<E: AppEngine> Render for Control<E> {
	fn render(&mut self, window: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
		let scale = window.scale_factor() as f64;
		let (w, h) = self.preferred;
		let frame = self
			.engine
			.read(cx)
			.ofx_control_target(self.effect, cx)
			.filter(|t| t.0 == self.id)
			.and_then(|(_, time)| {
				draw_control(
					&self.control,
					(w * scale).round() as u32,
					(h * scale).round() as u32,
					scale,
					time,
				)
			});
		// A preview render may briefly own the instance lock. Preserve pointer
		// capture and the last image for three idle ticks while retrying.
		if let Some(frame) = frame {
			self.last = Some(frame);
			self.misses = 0;
		} else {
			self.misses = self.misses.saturating_add(1);
			if self.misses > 3 {
				self.last = None;
			}
		}
		let Some(frame) = self.last.clone() else {
			if std::mem::take(&mut self.enabled) {
				self.blur(cx);
			}
			return div()
				.text_xs()
				.child(crate::i18n::tr_or(
					"inspector.custom_unavailable",
					"Custom control unavailable",
				))
				.into_any_element();
		};
		self.enabled = true;
		let bounds = self.bounds.clone();
		let owner = cx.weak_entity();
		div()
			.relative()
			.id("ofx-control")
			.track_focus(&self.focus)
			.w(px(w as f32))
			.h(px(h as f32))
			.flex_shrink_0()
			.on_mouse_down(
				MouseButton::Left,
				cx.listener(|s, e: &MouseDownEvent, window, cx| {
					s.focus.focus(window, cx);
					s.pointer(e.position, Some(true), cx);
					cx.stop_propagation();
				}),
			)
			.on_mouse_move(cx.listener(|s, e: &MouseMoveEvent, _, cx| {
				if !s.drag {
					s.pointer(e.position, None, cx);
				}
			}))
			.on_key_down(cx.listener(|s, e: &KeyDownEvent, _, cx| s.key(&e.keystroke, true, cx)))
			.on_key_up(cx.listener(|s, e: &KeyUpEvent, _, cx| s.key(&e.keystroke, false, cx)))
			.child(img(frame).size_full())
			.child(
				canvas(
					move |b, _, _| bounds.set(Some(b)),
					move |_, (), window, _| {
						let moving = owner.clone();
						window.on_mouse_event(move |e: &MouseMoveEvent, phase, _, cx| {
							if phase.capture() {
								let _ = moving.update(cx, |s, cx| {
									if s.drag {
										s.pointer(e.position, None, cx);
										cx.stop_propagation();
									}
								});
							}
						});
						window.on_mouse_event(move |e: &MouseUpEvent, phase, _, cx| {
							if phase.capture() && e.button == MouseButton::Left {
								let _ = owner.update(cx, |s, cx| {
									if s.drag {
										s.pointer(e.position, Some(false), cx);
										cx.stop_propagation();
									}
								});
							}
						});
					},
				)
				.absolute()
				.inset_0(),
			)
			.into_any_element()
	}
}
