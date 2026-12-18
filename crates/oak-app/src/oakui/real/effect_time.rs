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

//! Match ClipBlock's input time adjustment for OFX nodes. The Inspector
//! displays sequence seconds, the plugin and its key tracks use media seconds.
use super::RealEngine;
use crate::oakui::effectchain::rational_to_frame_nearest;
use crate::oakui::engine::EffectKeyframe;
use quercus_engine_rs::{node::NodeId, types::Rational};

#[derive(Clone, Copy)]
pub(super) struct Clock {
	start: Rational,
	origin: Rational,
	speed: f64,
}

impl RealEngine {
	pub(super) fn effect_clock(&self, node: NodeId) -> Option<Clock> {
		let p = self.editor_session()?.project();
		let host = self
			.selected_clip_node()
			.map(|n| NodeId::from_raw(n.raw()))
			.into_iter()
			.chain(self.selected_clips.iter().map(|id| NodeId::from_raw(id.0)))
			.find(|host| p.effect_chain(*host).contains(&node))?;
		if p.plugin_instance_handle(node).is_none() || !p.effect_chain(host).contains(&node) {
			return None;
		}
		let reverse = p.block_reversed(host);
		let mut origin = p.block_media_in(host);
		let mut speed = p.block_speed(host);
		if reverse {
			origin = origin + p.block_length(host);
			speed = -speed;
		}
		Some(Clock {
			start: p.block_in(host),
			origin,
			speed,
		})
	}
}

impl Clock {
	pub(super) fn reversed(self) -> bool {
		self.speed < 0.
	}
	pub(super) fn present(self, p: &mut crate::oakui::engine::EffectParam, tb: (i64, i64)) {
		self.keys(&mut p.keyframes, tb, false);
		if self.reversed() {
			for (key, _) in &mut p.properties {
				match key.as_str() {
					"pre_extrapolation" => *key = "post_extrapolation".into(),
					"post_extrapolation" => *key = "pre_extrapolation".into(),
					_ => {}
				}
			}
		}
	}
	pub(super) fn check_copy(self, dest: Self, hold: bool) -> Result<(), String> {
		if self.speed.abs() < 1e-12 || dest.speed.abs() < 1e-12 {
			return Err("Cannot copy animation to or from frozen media".into());
		}
		if self.reversed() != dest.reversed() && hold {
			return Err("Hold interpolation requires the same playback direction".into());
		}
		Ok(())
	}

	pub(super) fn local(self, t: Rational) -> Rational {
		let delta = t - self.start;
		self.origin
			+ if self.speed.abs() < 1e-12 {
				Rational::new(0, 1)
			} else if (self.speed.abs() - 1.).abs() <= 1e-9 {
				delta * Rational::new(self.speed.signum() as i64, 1)
			} else {
				Rational::from_f64(delta.to_f64() * self.speed)
			}
	}
	pub(super) fn display(self, t: Rational) -> Rational {
		if self.speed.abs() < 1e-12 {
			self.start
		} else {
			self.start + (t - self.origin) / Rational::from_f64(self.speed)
		}
	}
	pub(super) fn handles(
		self,
		mut left: (f64, f64),
		mut right: (f64, f64),
		to_media: bool,
	) -> ((f64, f64), (f64, f64)) {
		if self.speed.abs() >= 1e-12 {
			let factor = if to_media {
				self.speed
			} else {
				1. / self.speed
			};
			left.0 *= factor;
			right.0 *= factor;
			if factor < 0. {
				return (right, left);
			}
		}
		(left, right)
	}
	pub(super) fn keys(self, keys: &mut [EffectKeyframe], tb: (i64, i64), to_media: bool) {
		for key in keys.iter_mut() {
			let t = if key.time_den > 0 {
				Rational::new(key.time_num, key.time_den)
			} else {
				Rational::new(tb.0, tb.1).timestamp_to_time(key.frame.0)
			};
			let mapped = if to_media {
				self.local(t)
			} else {
				self.display(t)
			};
			key.frame = rational_to_frame_nearest(mapped, tb);
			key.time_num = mapped.num;
			key.time_den = mapped.den;
			(key.bezier_in, key.bezier_out) = self.handles(key.bezier_in, key.bezier_out, to_media);
		}
		keys.sort_by_key(|k| Rational::new(k.time_num, k.time_den));
	}
}

#[test]
fn trimmed_reversed_and_frozen() {
	let r = |v| Rational::new(v, 1);
	let c = Clock {
		start: r(10),
		origin: r(2),
		speed: 2.,
	};
	let freeze = Clock { speed: 0., ..c };
	let reverse = Clock { speed: -1., ..c };
	assert!(freeze.check_copy(c, false).is_err());
	assert!(c.check_copy(freeze, false).is_err());
	assert!(reverse.check_copy(c, true).is_err());
	assert!(c.check_copy(reverse, false).is_ok());
	assert!(reverse.check_copy(reverse, true).is_ok());
	assert_eq!(c.local(r(11)), r(4));
	assert_eq!(
		Clock {
			origin: r(8),
			speed: -2.,
			..c
		}
		.local(r(11)),
		r(6)
	);
	assert_eq!(Clock { speed: 0., ..c }.local(r(11)), r(2));
}

#[test]
fn subframe_keys_and_handles_round_trip() {
	let r = |n| Rational::new(n, 25);
	for speed in [0.25, 0.5, 2., -2.] {
		let c = Clock {
			start: r(0),
			origin: r(25),
			speed,
		};
		for i in 0..4 {
			assert_eq!(c.display(c.local(r(i))), r(i));
		}
		let handles = ((-0.3, 0.1), (0.5, 0.2));
		let (a, b) = c.handles(handles.0, handles.1, true);
		assert_eq!(c.handles(a, b, false), handles);
	}
}

impl RealEngine {
	/// Replace the same occurrence of this effect on each selected clip.
	/// Translate sequence keys separately, including the direction of handles.
	pub(super) fn copy_animation_to_selection(
		&self,
		effect: crate::widgets::effect_stack::EffectId,
		input: &str,
		frame: crate::widgets::timeline::Frame,
	) -> Result<(), String> {
		use crate::oakui::{AppEngine, effectchain};
		use quercus_engine_rs::edit::{EditCommand, Extrapolation};
		let session = self.editor_session().ok_or("No project")?;
		let p = session.project();
		let source = NodeId::from_raw(effect.0);
		let kind = p.node_type_id(source).ok_or("Missing effect")?;
		let host = self.selected_clip_node().ok_or("No selected clip")?;
		let matching = |node| {
			p.effect_chain(node)
				.into_iter()
				.filter(|&n| p.node_type_id(n).as_deref() == Some(&kind))
				.collect::<Vec<_>>()
		};
		let ordinal = matching(NodeId::from_raw(host.raw()))
			.iter()
			.position(|n| *n == source)
			.ok_or("Effect missing from selection")?;
		let param = self
			.effect_params_at(effect, frame)
			.and_then(|ps| ps.into_iter().find(|p| p.input_id == input))
			.filter(|p| !p.keyframes.is_empty())
			.ok_or("No animation")?;
		let behavior = |key: &str| match param
			.properties
			.iter()
			.find(|(k, _)| k == key)
			.map(|(_, v)| v.to_double() as i32)
		{
			Some(1) => Extrapolation::Loop,
			Some(2) => Extrapolation::PingPong,
			Some(3) => Extrapolation::Relative,
			_ => Extrapolation::Hold,
		};
		let pre = behavior("pre_extrapolation");
		let post = behavior("post_extrapolation");
		let tb = self.effective_time_base();
		let mut targets = Vec::new();
		for clip in &self.selected_clips {
			if clip.0 == host.raw() {
				continue;
			}
			let block = self.clip_block(*clip).ok_or("Missing clip")?;
			if self.clip_track_locked(block) {
				return Err("Locked track".into());
			}
			let dest = *matching(NodeId::from_raw(clip.0))
				.get(ordinal)
				.ok_or("Selected clip lacks matching effect")?;
			let mut keys = param.keyframes.clone();
			let from = self
				.effect_clock(source)
				.ok_or("Missing source time mapping")?;
			let clock = self
				.effect_clock(dest)
				.ok_or("Missing destination time mapping")?;
			from.check_copy(
				clock,
				keys.iter().any(|k| {
					k.interpolation == crate::oakui::engine::EffectKeyframeInterpolation::Hold
				}),
			)?;
			clock.keys(&mut keys, tb, true);
			let modes = if clock.reversed() {
				(post, pre)
			} else {
				(pre, post)
			};
			targets.push((dest, keys, modes));
		}
		if targets.is_empty() {
			return Err("Select another matching clip".into());
		}
		let group = effectchain::UndoGroupGuard::begin("Copy animation")?;
		for (node, keys, (pre, post)) in targets {
			effectchain::replace_ungrouped(&session, node, input, &keys, tb, |cmd| {
				session.execute(cmd).map(|_| ())
			})?;
			session.execute(EditCommand::SetNodeExtrapolation {
				node,
				input_id: input.into(),
				element: -1,
				pre,
				post,
			})?;
		}
		group.commit()
	}
}
