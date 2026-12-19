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

use super::*;
use quercus_engine_rs::edit::Extrapolation as Mode;

#[derive(PartialEq)]
pub(super) struct Shape {
	pub(super) id: String,
	label: String,
	kind: ValueType,
	flags: u32,
	props: Vec<(String, NodeValue)>,
}
impl Shape {
	pub(super) fn enabled(&self) -> bool {
		!self.props.iter().any(|(k, v)| {
			k == "enabled" && matches!(v, NodeValue::Boolean(false) | NodeValue::Int(0))
		})
	}
	pub(super) fn hint(&self) -> Option<String> {
		self.props.iter().find_map(|(k, v)| match v {
			NodeValue::Text(t) if k == "tooltip" && !t.is_empty() => Some(t.clone()),
			_ => None,
		})
	}
}
pub(super) fn shape(params: &[EffectParam]) -> Vec<Shape> {
	params
		.iter()
		.map(|p| Shape {
			id: p.input_id.clone(),
			label: p.display_name.clone(),
			kind: p.value_type,
			flags: p.flags,
			props: p
				.properties
				.iter()
				.filter(|(k, _)| !k.ends_with("_extrapolation"))
				.cloned()
				.collect(),
		})
		.collect()
}
pub(super) fn busy(c: &ParamControl, w: &Window, cx: &App) -> bool {
	if c.keyframe_curve_editor
		.as_ref()
		.is_some_and(|e| e.read(cx).is_dragging())
	{
		return true;
	}
	match &c.kind {
		ControlKind::Slider(s) => s.read(cx).is_dragging(),
		ControlKind::Color(p) => p.read(cx).open,
		ControlKind::Spin(s) => s.iter().any(|(s, _)| s.read(cx).is_editing()),
		ControlKind::Text { editor, .. } => editor.is_focused(w, cx),
		ControlKind::Curve(v) => v.iter().any(|s| s.read(cx).is_dragging()),
		ControlKind::WheelGroup(v) => v.iter().any(|s| s.wheel.read(cx).is_dragging()),
		_ => false,
	}
}
pub(super) fn components(kind: ValueType) -> usize {
	match kind {
		ValueType::Vec2 => 2,
		ValueType::Vec3 => 3,
		ValueType::Vec4 | ValueType::Color => 4,
		_ => 1,
	}
}
pub(super) fn project_keys(keys: &[EffectKeyframe], channel: usize) -> Vec<EffectKeyframe> {
	keys.iter()
		.cloned()
		.map(|mut k| {
			if let Some(v) = value_components(&k.value).get(channel) {
				k.value = NodeValue::Float(*v);
			}
			k
		})
		.collect()
}
pub(super) fn merge_points(
	points: &[crate::widgets::curve_editor::CurvePoint],
	existing: &[EffectKeyframe],
	domain: (f64, f64, f64, f64),
	kind: ValueType,
	tb: (i64, i64),
	channel: usize,
) -> Vec<EffectKeyframe> {
	let mut keys = editor_points_to_keyframes(points, existing, domain, kind, tb);
	if components(kind) > 1 {
		if keys.len() != existing.len() {
			return existing.to_vec();
		}
		for (k, old) in keys.iter_mut().zip(existing) {
			k.value = patch_component(&old.value, channel, k.value.to_double());
		}
	}
	keys
}
pub(crate) fn write<E: AppEngine>(
	e: &mut E,
	effect: EffectId,
	id: &str,
	value: NodeValue,
	auto: bool,
	cx: &mut Context<E>,
) -> Result<(), String> {
	let frame = e.clock_frame(Monitor::Program, cx);
	if auto
		&& e.effect_params_at(effect, frame).is_some_and(|ps| {
			ps.iter()
				.any(|p| p.input_id == id && p.is_keyframable() && p.keyframes.is_empty())
		}) {
		e.upsert_effect_keyframe(
			effect,
			id,
			frame,
			value,
			EffectKeyframeInterpolation::Linear,
			(0., 0.),
			(0., 0.),
			cx,
		)
	} else {
		e.set_effect_param(effect, id, value, cx)
	}
}

fn mode(p: &EffectParam, key: &str) -> Mode {
	match p
		.properties
		.iter()
		.find(|(k, _)| k == key)
		.map(|(_, v)| v.to_double() as i32)
	{
		Some(1) => Mode::Loop,
		Some(2) => Mode::PingPong,
		Some(3) => Mode::Relative,
		_ => Mode::Hold,
	}
}
fn next(m: Mode) -> Mode {
	match m {
		Mode::Hold => Mode::Loop,
		Mode::Loop => Mode::PingPong,
		Mode::PingPong => Mode::Relative,
		Mode::Relative => Mode::Hold,
	}
}
fn mode_label(m: Mode) -> String {
	crate::i18n::tr(match m {
		Mode::Hold => "ofx.keyframe.interp_hold",
		Mode::Loop => "ofx.loop",
		Mode::PingPong => "ofx.pingpong",
		Mode::Relative => "ofx.relative",
	})
	.to_string()
}
pub(super) fn animation_tools<E: AppEngine>(
	v: &OfxParamsView<E>,
	index: usize,
	colors: &gpui_kit::colors::Colors,
	cx: &mut Context<OfxParamsView<E>>,
) -> gpui_kit::AnyElement {
	let c = &v.controls[index];
	let effect = v.effect;
	let frame = v.engine.read(cx).clock_frame(Monitor::Program, cx);
	let mut row = div()
		.flex()
		.flex_wrap()
		.gap_1()
		.text_xs()
		.text_color(colors.text);
	let button = |tag: &str, label: String| {
		div()
			.id(SharedString::from(format!(
				"anim-{}-{}-{tag}",
				effect.0, c.input_id
			)))
			.rounded_sm()
			.px_1()
			.bg(colors.background)
			.cursor_pointer()
			.child(label)
	};
	if components(c.value_type) > 1 {
		let labels = if c.value_type == ValueType::Color {
			["R", "G", "B", "A"]
		} else {
			["X", "Y", "Z", "W"]
		};
		for (channel, name) in labels
			.into_iter()
			.take(
				if v.schema
					.iter()
					.any(|s| s.id == c.input_id && s.props.iter().any(|(k, _)| k == "ofx_rgb"))
				{
					3
				} else {
					components(c.value_type)
				},
			)
			.enumerate()
		{
			row = row.child(
				button(name, name.into())
					.when(channel == c.channel, |b| b.bg(colors.selected))
					.on_click(cx.listener(move |this, _, _, cx| {
						if let Some(c) = this.controls.get_mut(index) {
							c.channel = channel;
							cx.notify();
						}
					})),
			);
		}
	}
	let Some(p) = v
		.engine
		.read(cx)
		.effect_params_at(effect, frame)
		.and_then(|ps| ps.into_iter().find(|p| p.input_id == c.input_id))
	else {
		return row.into_any_element();
	};
	let pre = mode(&p, "pre_extrapolation");
	let post = mode(&p, "post_extrapolation");
	for (label, value, a, b) in [
		("ofx.before", pre, next(pre), post),
		("ofx.after", post, pre, next(post)),
	] {
		let engine = v.engine.clone();
		let input = c.input_id.clone();
		row = row.child(
			button(
				label,
				format!("{} · {}", crate::i18n::tr(label), mode_label(value)),
			)
			.on_click(move |_: &ClickEvent, _, cx| {
				engine.update(cx, |e, cx| e.set_extrapolation(effect, &input, a, b, cx));
			}),
		);
	}
	if let Some(k) = p.keyframe_at_frame(frame) {
		for incoming in [true, false] {
			let mut key = k.clone();
			let tag = if incoming {
				"ofx.ease_in"
			} else {
				"ofx.ease_out"
			};
			let other = if incoming {
				p.prev_keyframe_frame(frame)
			} else {
				p.next_keyframe_frame(frame)
			};
			let Some(other) = other else { continue };
			let tb = v.engine.read(cx).sequence_time_base();
			let dt = (other.0 - frame.0) as f64 * tb.0 as f64 / tb.1 as f64 / 3.;
			if incoming {
				key.bezier_in = (dt, 0.);
			} else {
				key.bezier_out = (dt, 0.);
			}
			let input = c.input_id.clone();
			let engine = v.engine.clone();
			row = row.child(button(tag, crate::i18n::tr(tag).to_string()).on_click(
				move |_: &ClickEvent, _, cx| {
					set_keyframe_interpolation(
						&engine,
						effect,
						&input,
						&key,
						EffectKeyframeInterpolation::Bezier,
						cx,
					)
				},
			));
		}
	}
	if v.engine.read(cx).can_copy_animation() {
		let engine = v.engine.clone();
		let input = c.input_id.clone();
		row = row.child(
			button("copy", crate::i18n::tr("ofx.copy_keys").to_string()).on_click(
				move |_: &ClickEvent, _, cx| {
					engine.update(cx, |e, cx| e.copy_animation(effect, &input, frame, cx));
				},
			),
		);
	}
	row.into_any_element()
}
