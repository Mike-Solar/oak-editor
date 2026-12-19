use super::*;
use crate::i18n::tr_or;
use crate::oakui::{
	component::controls::{SliderModel, SliderValue, SpinBox, SpinBoxEvent, ValueKind},
	engine::CaptionTarget,
};
use gpui_kit::px;

pub(super) struct Controls {
	pub fields: Vec<Entity<SpinBox>>,
	pub target: CaptionTarget,
}
impl<E: AppEngine> InspectorPanel<E> {
	pub(super) fn position_controls(
		&mut self,
		target: CaptionTarget,
		window: &mut Window,
		cx: &mut Context<Self>,
	) -> gpui_kit::Div {
		let colors = cx.default_colors().clone();
		let layout = &target.layout;
		let values = [
			layout.x,
			layout.y,
			layout.width,
			layout.margin_x,
			layout.margin_y,
		];
		let identity = |t: &CaptionTarget| (t.sequence, t.cue, t.individual);
		if let Some(c) = self
			.captions
			.as_mut()
			.filter(|c| identity(&c.target) == identity(&target))
		{
			if c.target.layout != target.layout {
				for (f, v) in c.fields.iter().zip(values) {
					f.update(cx, |f, cx| f.set_value(SliderValue::Float(v * 100.), cx));
				}
			}
			c.target = target.clone();
		} else {
			let mut fields = Vec::new();
			for (index, value) in values.into_iter().enumerate() {
				let (min, max) = match index {
					0 | 1 => (-100., 100.),
					2 => (1., 100.),
					_ => (0., 49.),
				};
				let field = cx.new(|cx| {
					SpinBox::new(
						500 + index,
						SliderModel::new(ValueKind::Float, min, max, 0.1, value * 100.),
						window,
						cx,
					)
				});
				let current = target.clone();
				cx.subscribe(&field, move |this, _, event: &SpinBoxEvent, cx| {
					let (SpinBoxEvent::ValueChanged { value, .. }
					| SpinBoxEvent::EditCommitted { value, .. }) = *event;
					let Some(current) = this
						.engine
						.read(cx)
						.caption_target()
						.filter(|t| identity(t) == identity(&current))
						.cloned()
					else {
						return;
					};
					let mut l = current.layout.clone();
					let n = value.to_f64() / 100.;
					match index {
						0 => l.x = n,
						1 => l.y = n,
						2 => l.width = n,
						3 => l.margin_x = n,
						_ => l.margin_y = n,
					}
					this.engine
						.update(cx, |e, cx| e.position_caption(&current, Some(l), cx));
				})
				.detach();
				fields.push(field);
			}
			self.captions = Some(Controls {
				fields,
				target: target.clone(),
			});
		}
		let mut form = div()
			.id("caption-layout")
			.track_scroll(&self.caption_scroll)
			.on_drop::<crate::widgets::effect_stack::LibraryEffectDrag>(cx.listener(
				|this, payload: &crate::widgets::effect_stack::LibraryEffectDrag, _, cx| {
					this.engine.update(cx, |e, cx| {
						let _ = e.add_effect(usize::MAX, &payload.type_id, cx);
					});
				},
			))
			.overflow_y_scroll()
			.size_full()
			.p_2()
			.flex()
			.flex_col()
			.gap_1()
			.text_sm()
			.text_color(colors.text);
		form = form.children(crate::panels::clip_effects::controls(
			&self.engine,
			None,
			Some(&self.processors),
			cx,
		));
		let action = |id: usize, label: String, on: bool| {
			let target = target.clone();
			crate::panels::chip(&colors, label)
				.id(("caption-action", id))
				.cursor_pointer()
				.when(on, |d| d.border_color(colors.selected))
				.on_click(cx.listener(move |this, _: &gpui_kit::ClickEvent, _, cx| {
					this.engine.update(cx, |e, cx| {
						if e.caption_target() != Some(&target) {
							return;
						}
						let mut l = target.layout.clone();
						match id {
							0 | 1 => return e.caption_scope(id == 1, cx),
							2 => return e.position_caption(&target, None, cx),
							3..=11 => {
								l.anchor = (id - 3) as u8;
								l.x = 0.;
								l.y = 0.;
							}
							12..=14 => l.align = (id - 12) as u8,
							_ => return,
						}
						e.position_caption(&target, Some(l), cx)
					})
				}))
		};
		let row = || div().flex().gap_1();
		form = form.child(
			row()
				.child(action(
					0,
					tr_or("captions.track", "Track"),
					!target.individual,
				))
				.child(action(1, tr_or("captions.cue", "Cue"), target.individual))
				.child(action(2, tr_or("captions.reset", "Reset"), false)),
		);
		if target.locked {
			return div().child("🔒");
		}
		form = form.child(if target.overridden {
			tr_or("captions.override", "Cue override")
		} else {
			tr_or("captions.inherit", "Inherits track")
		});
		if target.warning {
			form = form.child(
				div()
					.text_color(gpui_kit::rgb(0xf1aa41))
					.child(tr_or("captions.warning", "Overlap or clipping")),
			)
		}
		for y in 0..3 {
			let mut line = row();
			for x in 0..3 {
				let index = 3 * y + x;
				line = line.child(action(
					3 + index,
					match index {
						1 => tr_or("captions.top", "Top"),
						7 => tr_or("captions.bottom", "Bottom"),
						_ => ["↖", "↑", "↗", "←", "•", "→", "↙", "↓", "↘"][index].into(),
					},
					layout.anchor as usize == index,
				))
			}
			form = form.child(line);
		}
		form = form.child(
			row()
				.child(action(12, "▏≡".into(), layout.align == 0))
				.child(action(13, "≡".into(), layout.align == 1))
				.child(action(14, "≡▕".into(), layout.align == 2)),
		);
		for (field, label) in self
			.captions
			.as_ref()
			.unwrap()
			.fields
			.iter()
			.zip(["X %", "Y %", "↔ %", "|↔| %", "↕ %"])
		{
			form = form.child(
				row()
					.items_center()
					.child(div().w(px(70.)).child(label))
					.child(div().flex_1().child(field.clone())),
			);
		}
		div().size_full().child(form)
	}
}
