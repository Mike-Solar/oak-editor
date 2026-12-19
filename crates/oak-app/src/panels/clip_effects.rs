//! Shared native clip processors. Audio uses an ordered chain and subtitles
//! use the cue's appearance and single animation slot.
use crate::{
	dialogs::audio::CLIP_EFFECTS,
	i18n::tr,
	oakui::{AppEngine, engine::EffectEntry},
	widgets::effect_stack::LibraryEffectDrag,
};
use gpui_kit::{
	AnyElement, App, Context, Entity, SharedString, colors::DefaultColors, div, prelude::*, px,
};
use quercus_engine_rs::captions::{Motion, Style, StyleEdit};

const LOOKS: [&str; 8] = [
	"captions.stroke",
	"captions.glow",
	"captions.shadow",
	"captions.box",
	"captions.fade",
	"captions.slide",
	"captions.reveal",
	"captions.highlight",
];
const MOTIONS: [Motion; 4] = [
	Motion::Fade,
	Motion::Slide,
	Motion::Reveal,
	Motion::Highlight,
];
pub(crate) fn is_native(id: &str) -> bool {
	LOOKS.contains(&id) || CLIP_EFFECTS.iter().any(|s| s.id == id)
}
fn audio_name(key: &'static str) -> &'static str {
	match key {
		"audio.props.volume_effect" => "effect_library.volume",
		"audio.props.pan_effect" => "effect_library.pan",
		"audio.props.eq_effect" => "effect_library.eq",
		"audio.props.comp_effect" => "effect_library.compressor",
		"audio.props.limiter_effect" => "effect_library.limiter",
		"audio.props.gate_effect" => "effect_library.gate",
		"audio.props.duck_effect" => "effect_library.ducking",
		other => other,
	}
}
pub(super) fn library(tab: usize, video: impl FnOnce() -> Vec<EffectEntry>) -> Vec<EffectEntry> {
	let item = |id: &str, label: &'static str| EffectEntry {
		type_id: id.into(),
		name: tr(label).to_string(),
		group: None,
	};
	match tab {
		1 => CLIP_EFFECTS
			.iter()
			.map(|s| item(s.id, audio_name(s.label)))
			.collect(),
		2 => LOOKS.iter().map(|id| item(id, id)).collect(),
		_ => video()
			.into_iter()
			.filter(|e| !is_native(&e.type_id))
			.collect(),
	}
}

fn strength(s: &Style, i: usize) -> f64 {
	let a = &s.effects;
	match i {
		0 => a.stroke,
		1 => a.glow,
		2 => a.shadow_color[3] as f64,
		3 => a.background[3] as f64,
		_ if s.animation.motion == MOTIONS[i - 4] => s.animation.duration as f64,
		_ => 0.,
	}
}
fn apply(s: &mut Style, i: usize, v: f64) {
	let a = &mut s.effects;
	if v > 0. && i < 4 {
		a.bypass = false;
	}
	match i {
		0 => a.stroke = v,
		1 => a.glow = v,
		2 => {
			if a.shadow == [0., 0.] && v > 0. {
				a.shadow = [0.08, 0.08];
			}
			a.shadow_color[3] = v as u8;
		}
		3 => a.background[3] = v as u8,
		_ => {
			s.animation.motion = if v > 0. {
				MOTIONS[i - 4]
			} else {
				Motion::Still
			};
			if v > 0. {
				s.animation.duration = v as i64;
			}
		}
	}
}
fn change<E: AppEngine>(e: &mut E, i: usize, v: f64, cx: &mut Context<E>) -> Result<(), String> {
	let t = e
		.caption_target()
		.filter(|t| !t.locked)
		.ok_or("Select an unlocked subtitle")?;
	let (seq, cue) = (t.sequence, t.cue);
	let mut style = t.style.clone();
	apply(&mut style, i, v);
	let doc = e.captions()?;
	let after = doc.styled(&[cue], StyleEdit::Cue(Some(style)))?;
	e.replace_captions(seq, &doc, &after, cx)
}
pub(crate) fn drop_caption<E: AppEngine>(
	e: &mut E,
	key: u64,
	id: &str,
	cx: &mut Context<E>,
) -> Result<(), String> {
	let i = LOOKS
		.iter()
		.position(|x| *x == id)
		.ok_or("Unknown subtitle effect")?;
	let seq = e.current_sequence_id().ok_or("No active sequence")?;
	let doc = e.captions()?;
	for track in &doc.tracks {
		if let Some(cue) = track
			.cues
			.iter()
			.find(|c| crate::oakui::engine::caption_key(c.id) == key)
		{
			if track.locked {
				return Err("Locked subtitle track".into());
			}
			let mut style = cue.resolved(track).0.clone();
			apply(
				&mut style,
				i,
				match i {
					0 => 0.04,
					1 => 0.12,
					2 | 3 => 180.,
					_ => 12.,
				},
			);
			let after = doc.styled(&[cue.id], StyleEdit::Cue(Some(style)))?;
			return e.replace_captions(seq, &doc, &after, cx);
		}
	}
	Err("Select an unlocked subtitle".into())
}
pub(crate) fn insert<E: AppEngine>(e: &mut E, id: &str, cx: &mut Context<E>) -> Result<(), String> {
	if LOOKS.contains(&id) {
		let cue = e.caption_target().ok_or("Select a subtitle")?.cue;
		return drop_caption(e, crate::oakui::engine::caption_key(cue), id, cx);
	}
	let clip = e.selected_audio_clip().ok_or("Select one audio clip")?;
	e.add_clip_audio_effect(&[clip], id, cx)
}

fn button<E: AppEngine>(
	engine: &Entity<E>,
	id: String,
	label: String,
	action: impl Fn(&mut E, &mut Context<E>) -> Result<(), String> + 'static,
) -> impl IntoElement {
	let engine = engine.clone();
	div()
		.id(SharedString::from(id))
		.cursor_pointer()
		.px_1()
		.child(label)
		.on_click(move |_, _, cx| {
			engine.update(cx, |e, cx| {
				if let Err(err) = action(e, cx) {
					eprintln!("Clip effect: {err}");
				}
			});
		})
}
pub(super) fn controls<E: AppEngine>(
	engine: &Entity<E>,
	graph_panel: Option<Entity<super::node_editor::NodeEditorPanel<E>>>,
	scroll: Option<&gpui_kit::ScrollHandle>,
	cx: &App,
) -> Option<AnyElement> {
	let e = engine.read(cx);
	let colors = cx.default_colors();
	let graph = graph_panel.is_some();
	let title = |label: &'static str, index: usize| {
		let Some(panel) = graph_panel.clone() else {
			return div().flex_1().child(tr(label)).into_any_element();
		};
		let panel = panel.downgrade();
		div()
			.id(("inspect-native", index))
			.cursor_pointer()
			.child(tr(label))
			.child(" ↗")
			.on_click(move |_, _, cx| {
				let _ = panel.update(cx, |_, cx| {
					cx.emit(super::node_editor::RevealInspector(Some(index)))
				});
			})
			.into_any_element()
	};
	let mut row = div()
		.id("clip-processors")
		.text_sm()
		.text_color(colors.text)
		.flex()
		.gap_2()
		.p_2()
		.when(graph, |d| d.max_h(px(144.)).flex_shrink_0())
		.when(!graph, |d| d.min_h_0())
		.overflow_y_scroll();
	if let Some(handle) = scroll {
		row = row.track_scroll(handle);
	}
	row = if graph {
		row.overflow_x_scroll()
	} else {
		row.flex_col()
	};
	let card = || {
		div()
			.flex_shrink_0()
			.flex()
			.flex_col()
			.gap_1()
			.bg(colors.container)
			.p_2()
			.rounded_sm()
			.border_1()
			.border_color(colors.border)
	};
	let line = || div().flex().gap_1().items_center();
	if let Some(t) = e.caption_target() {
		let (seq, cue) = (t.sequence, t.cue);
		let mut index = 0;
		for (i, key) in LOOKS.iter().enumerate() {
			let v = strength(&t.style, i);
			if v <= 0. {
				continue;
			}
			let (step, max) = match i {
				0 | 1 => (0.01, 2.),
				2 | 3 => (5., 255.),
				_ => (1., 3600.),
			};
			let mut c = line().child(title(key, index)).child(format!("{v:.2}"));
			index += 1;
			if !t.locked {
				for (j, (label, value)) in [
					("−", (v - step).max(step)),
					("+", (v + step).min(max)),
					("×", 0.),
				]
				.into_iter()
				.enumerate()
				{
					c = c.child(button(
						engine,
						format!("appearance-{i}-{j}"),
						label.into(),
						move |e, cx| {
							if e.caption_target().is_some_and(|t| {
								t.sequence == seq && t.cue == cue && strength(&t.style, i) == v
							}) {
								change(e, i, value, cx)
							} else {
								Ok(())
							}
						},
					));
				}
			}
			row = row.child(card().child(c));
		}
	} else {
		let clip = e.selected_audio_clip()?;
		let state = e.clip_audio(clip)?;
		if state.effects.is_empty() {
			return None;
		}
		for (index, fx) in state.effects.iter().enumerate() {
			let Some(spec) = CLIP_EFFECTS.iter().find(|s| s.id == fx.type_id) else {
				continue;
			};
			let valid = move |e: &E| {
				e.selected_audio_clip() == Some(clip)
					&& e.clip_audio(clip).is_some_and(|s| {
						s.effects.get(index).is_some_and(|fx| fx.type_id == spec.id)
					})
			};
			let enabled = fx.enabled;
			let mut c = card().child(
				line()
					.child(button(
						engine,
						format!("bypass-{index}"),
						if enabled { "⏻" } else { "○" }.into(),
						move |e, cx| {
							if valid(e) {
								e.set_clip_audio_effect_enabled(clip, index, !enabled, cx)
							} else {
								Ok(())
							}
						},
					))
					.child(title(audio_name(spec.label), index))
					.child(button(
						engine,
						format!("remove-{index}"),
						"×".into(),
						move |e, cx| {
							if valid(e) {
								e.remove_clip_audio_effect(clip, index, cx)
							} else {
								Ok(())
							}
						},
					)),
			);
			for p in spec.params {
				let v = fx
					.params
					.iter()
					.find(|(id, _)| id == p.input)
					.map(|x| x.1)
					.or(match p.input {
						"volume_in" => fx.volume,
						"pan_in" => fx.pan,
						_ => None,
					})
					.unwrap_or(p.default);
				let mut l = line().child(div().flex_1().child(tr(p.label)));
				for (j, (label, value)) in [
					("−".into(), v - p.step),
					(format!("{v:.3}"), p.default),
					("+".into(), v + p.step),
				]
				.into_iter()
				.enumerate()
				{
					l = l.child(button(
						engine,
						format!("audio-{index}-{}-{j}", p.input),
						label,
						move |e, cx| {
							if valid(e) {
								e.set_clip_audio_effect_param(
									clip,
									index,
									p.input,
									value.clamp(p.min, p.max),
									cx,
								)
							} else {
								Ok(())
							}
						},
					));
				}
				c = c.child(l);
			}
			if graph && index > 0 {
				row = row.child("→");
			}
			row = row.child(c);
		}
	}
	let engine = engine.clone();
	Some(
		row.on_drop::<LibraryEffectDrag>(move |payload, _, cx| {
			engine.update(cx, |e, cx| {
				let _ = e.add_effect(usize::MAX, &payload.type_id, cx);
			});
		})
		.into_any_element(),
	)
}

#[test]
fn presets_are_independent_and_animation_uses_one_slot() {
	let mut style = Style::default();
	style.effects.bypass = true;
	apply(&mut style, 4, 12.);
	assert!(style.effects.bypass);
	for i in 0..8 {
		apply(&mut style, i, 1.);
		assert_eq!(strength(&style, i), 1.);
		if i > 4 {
			assert_eq!(strength(&style, i - 1), 0.);
		}
	}
	for i in [0, 1, 2, 3, 7] {
		assert_eq!(strength(&style, i), 1.);
		apply(&mut style, i, 0.);
		assert_eq!(strength(&style, i), 0.);
	}
	assert_eq!(style.animation.motion, Motion::Still);
}
