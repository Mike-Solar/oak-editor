//! Audio Properties modal content: per-clip mix/effect controls and the
//! sequence's master-bus effect chain form.

use super::*;
use crate::oakui::engine::{AudioBusEdit, ClipAudioCommit, SidechainTrackOption};
use quercus_engine_rs::editor::{
	AudioBusEffect, ClipAudioEffect, ClipAudioState, LoudnessMeasurement,
};

/// Per-clip audio properties and the sequence's master-bus effect chain.
pub struct AudioPropertiesContent {
	gain: Entity<SpinBox>,
	pan: Entity<SpinBox>,
	fade_in: Entity<SpinBox>,
	fade_out: Entity<SpinBox>,
	clip_effects: Vec<ClipEffectSection>,
	bus_effects: Vec<BusEffectRow>,
	removed_bus_effects: Vec<usize>,
	next_bus_control: usize,
	loudness: Option<LoudnessMeasurement>,
	initial_mix: (f64, f64, f64, f64),
	initial_effects: Vec<ClipAudioEffect>,
	error: Option<String>,
}

struct BusParamSpec {
	input: &'static str,
	label: &'static str,
	min: f64,
	max: f64,
	step: f64,
	default: f64,
}

struct BusEffectSpec {
	id: &'static str,
	name: &'static str,
	add_label: &'static str,
	params: &'static [BusParamSpec],
}

const BUS_EFFECTS: &[BusEffectSpec] = &[
	BusEffectSpec {
		id: "org.olivevideoeditor.Olive.volume",
		name: "audio.props.volume",
		add_label: "audio.props.volume_effect",
		params: &[BusParamSpec {
			input: "volume_in",
			label: "audio.props.volume",
			min: 0.0,
			max: 4.0,
			step: 0.05,
			default: 1.0,
		}],
	},
	BusEffectSpec {
		id: "org.olivevideoeditor.Olive.pan",
		name: "audio.props.pan",
		add_label: "audio.props.pan_effect",
		params: &[BusParamSpec {
			input: "panning_in",
			label: "audio.props.pan_value",
			min: -1.0,
			max: 1.0,
			step: 0.05,
			default: 0.0,
		}],
	},
	BusEffectSpec {
		id: "org.olivevideoeditor.Olive.eq",
		name: "audio.props.eq",
		add_label: "audio.props.eq_effect",
		params: &[
			BusParamSpec {
				input: "low_gain_db",
				label: "audio.props.eq_low",
				min: -24.0,
				max: 24.0,
				step: 1.0,
				default: 0.0,
			},
			BusParamSpec {
				input: "mid_gain_db",
				label: "audio.props.eq_mid",
				min: -24.0,
				max: 24.0,
				step: 1.0,
				default: 0.0,
			},
			BusParamSpec {
				input: "high_gain_db",
				label: "audio.props.eq_high",
				min: -24.0,
				max: 24.0,
				step: 1.0,
				default: 0.0,
			},
		],
	},
	BusEffectSpec {
		id: "org.olivevideoeditor.Olive.compressor",
		name: "audio.props.compressor",
		add_label: "audio.props.comp_effect",
		params: &[
			BusParamSpec {
				input: "threshold_db",
				label: "audio.props.comp_threshold",
				min: -80.0,
				max: 0.0,
				step: 1.0,
				default: -24.0,
			},
			BusParamSpec {
				input: "ratio",
				label: "audio.props.comp_ratio",
				min: 1.0,
				max: 40.0,
				step: 0.1,
				default: 4.0,
			},
			BusParamSpec {
				input: "attack_ms",
				label: "audio.props.comp_attack",
				min: 0.1,
				max: 1000.0,
				step: 0.1,
				default: 10.0,
			},
			BusParamSpec {
				input: "release_ms",
				label: "audio.props.comp_release",
				min: 1.0,
				max: 5000.0,
				step: 1.0,
				default: 100.0,
			},
			BusParamSpec {
				input: "makeup_db",
				label: "audio.props.comp_makeup",
				min: -24.0,
				max: 24.0,
				step: 1.0,
				default: 0.0,
			},
		],
	},
	BusEffectSpec {
		id: "org.olivevideoeditor.Olive.limiter",
		name: "audio.props.bus_limiter",
		add_label: "audio.props.limiter_effect",
		params: &[
			BusParamSpec {
				input: "ceiling_db",
				label: "audio.props.bus_limiter_ceiling",
				min: -60.0,
				max: 0.0,
				step: 0.1,
				default: -1.0,
			},
			BusParamSpec {
				input: "release_ms",
				label: "audio.props.bus_limiter_release",
				min: 1.0,
				max: 5000.0,
				step: 1.0,
				default: 50.0,
			},
		],
	},
	BusEffectSpec {
		id: "org.olivevideoeditor.Olive.gate",
		name: "audio.props.gate",
		add_label: "audio.props.gate_effect",
		params: &[
			BusParamSpec {
				input: "threshold_db",
				label: "audio.props.gate_threshold",
				min: -100.0,
				max: 0.0,
				step: 1.0,
				default: -40.0,
			},
			BusParamSpec {
				input: "attack_ms",
				label: "audio.props.gate_attack",
				min: 0.1,
				max: 1000.0,
				step: 0.1,
				default: 5.0,
			},
			BusParamSpec {
				input: "release_ms",
				label: "audio.props.gate_release",
				min: 1.0,
				max: 5000.0,
				step: 1.0,
				default: 100.0,
			},
			BusParamSpec {
				input: "hold_ms",
				label: "audio.props.gate_hold",
				min: 0.0,
				max: 5000.0,
				step: 1.0,
				default: 20.0,
			},
		],
	},
];

enum BusEffectSource {
	Existing(usize),
	Added(&'static str),
}

struct BusEffectRow {
	control: usize,
	source: BusEffectSource,
	was_enabled: bool,
	enabled: Entity<CheckBox>,
	params: Vec<BusParamField>,
}

struct BusParamField {
	input: &'static str,
	label: &'static str,
	initial: f64,
	field: Entity<SpinBox>,
}

impl BusEffectRow {
	fn new(
		control: usize,
		source: BusEffectSource,
		spec: Option<&BusEffectSpec>,
		initial: Option<&AudioBusEffect>,
		window: &mut Window,
		cx: &mut Context<AudioPropertiesContent>,
	) -> Self {
		let was_enabled = initial.is_none_or(|effect| effect.enabled);
		let name: SharedString = match spec {
			Some(spec) => i18n::tr(spec.name).into(),
			None => initial
				.map_or_else(String::new, |effect| effect.type_id.clone())
				.into(),
		};
		let enabled = cx.new(|cx| {
			let state = if was_enabled {
				CheckState::Checked
			} else {
				CheckState::Unchecked
			};
			CheckBox::new(control, state, window, cx).with_label(name)
		});
		subscribe_checkbox(&enabled, cx);
		let params = spec
			.into_iter()
			.flat_map(|spec| spec.params)
			.enumerate()
			.map(|(offset, param)| {
				let value = initial
					.and_then(|effect| effect.params.iter().find(|(id, _)| id == param.input))
					.map(|(_, value)| *value)
					.filter(|value| value.is_finite())
					.unwrap_or(param.default);
				let (eff_min, eff_max) = (param.min.min(value), param.max.max(value));
				let field = cx.new(|cx| {
					SpinBox::new(
						control + offset + 1,
						SliderModel::new(ValueKind::Float, eff_min, eff_max, param.step, value),
						window,
						cx,
					)
				});
				BusParamField {
					input: param.input,
					label: param.label,
					initial: value,
					field,
				}
			})
			.collect();
		Self {
			control,
			source,
			was_enabled,
			enabled,
			params,
		}
	}
}

pub(crate) struct ClipParamSpec {
	control: usize,
	pub(crate) input: &'static str,
	pub(crate) label: &'static str,
	pub(crate) min: f64,
	pub(crate) max: f64,
	pub(crate) step: f64,
	pub(crate) default: f64,
}

pub(crate) struct ClipEffectSpec {
	pub(crate) id: &'static str,
	control: usize,
	pub(crate) label: &'static str,
	pub(crate) params: &'static [ClipParamSpec],
}

pub(crate) const CLIP_EFFECTS: &[ClipEffectSpec] = &[
	ClipEffectSpec {
		id: "org.olivevideoeditor.Olive.volume",
		control: 95,
		label: "audio.props.volume_effect",
		params: &[ClipParamSpec {
			control: 96,
			input: "volume_in",
			label: "audio.props.volume",
			min: 0.0,
			max: 4.0,
			step: 0.05,
			default: 1.0,
		}],
	},
	ClipEffectSpec {
		id: "org.olivevideoeditor.Olive.pan",
		control: 97,
		label: "audio.props.pan_effect",
		params: &[ClipParamSpec {
			control: 98,
			input: "panning_in",
			label: "audio.props.pan_value",
			min: -1.0,
			max: 1.0,
			step: 0.05,
			default: 0.0,
		}],
	},
	ClipEffectSpec {
		id: "org.olivevideoeditor.Olive.eq",
		control: 100,
		label: "audio.props.eq_effect",
		params: &[
			ClipParamSpec {
				control: 101,
				input: "low_gain_db",
				label: "audio.props.eq_low",
				min: -24.0,
				max: 24.0,
				step: 1.0,
				default: 0.0,
			},
			ClipParamSpec {
				control: 102,
				input: "mid_gain_db",
				label: "audio.props.eq_mid",
				min: -24.0,
				max: 24.0,
				step: 1.0,
				default: 0.0,
			},
			ClipParamSpec {
				control: 103,
				input: "high_gain_db",
				label: "audio.props.eq_high",
				min: -24.0,
				max: 24.0,
				step: 1.0,
				default: 0.0,
			},
		],
	},
	ClipEffectSpec {
		id: "org.olivevideoeditor.Olive.compressor",
		control: 104,
		label: "audio.props.comp_effect",
		params: &[
			ClipParamSpec {
				control: 105,
				input: "threshold_db",
				label: "audio.props.comp_threshold",
				min: -60.0,
				max: 0.0,
				step: 1.0,
				default: -24.0,
			},
			ClipParamSpec {
				control: 106,
				input: "ratio",
				label: "audio.props.comp_ratio",
				min: 1.0,
				max: 20.0,
				step: 0.1,
				default: 4.0,
			},
			ClipParamSpec {
				control: 107,
				input: "attack_ms",
				label: "audio.props.comp_attack",
				min: 0.1,
				max: 200.0,
				step: 0.1,
				default: 10.0,
			},
			ClipParamSpec {
				control: 108,
				input: "release_ms",
				label: "audio.props.comp_release",
				min: 1.0,
				max: 2000.0,
				step: 1.0,
				default: 100.0,
			},
			ClipParamSpec {
				control: 109,
				input: "makeup_db",
				label: "audio.props.comp_makeup",
				min: -24.0,
				max: 24.0,
				step: 1.0,
				default: 0.0,
			},
		],
	},
	ClipEffectSpec {
		id: "org.olivevideoeditor.Olive.limiter",
		control: 110,
		label: "audio.props.limiter_effect",
		params: &[
			ClipParamSpec {
				control: 111,
				input: "ceiling_db",
				label: "audio.props.limiter_ceiling",
				min: -24.0,
				max: 0.0,
				step: 0.1,
				default: -1.0,
			},
			ClipParamSpec {
				control: 112,
				input: "release_ms",
				label: "audio.props.limiter_release",
				min: 1.0,
				max: 1000.0,
				step: 1.0,
				default: 50.0,
			},
		],
	},
	ClipEffectSpec {
		id: "org.olivevideoeditor.Olive.gate",
		control: 113,
		label: "audio.props.gate_effect",
		params: &[
			ClipParamSpec {
				control: 114,
				input: "threshold_db",
				label: "audio.props.gate_threshold",
				min: -80.0,
				max: 0.0,
				step: 1.0,
				default: -40.0,
			},
			ClipParamSpec {
				control: 115,
				input: "attack_ms",
				label: "audio.props.gate_attack",
				min: 0.1,
				max: 200.0,
				step: 0.1,
				default: 5.0,
			},
			ClipParamSpec {
				control: 116,
				input: "release_ms",
				label: "audio.props.gate_release",
				min: 1.0,
				max: 2000.0,
				step: 1.0,
				default: 100.0,
			},
			ClipParamSpec {
				control: 117,
				input: "hold_ms",
				label: "audio.props.gate_hold",
				min: 0.0,
				max: 500.0,
				step: 1.0,
				default: 20.0,
			},
		],
	},
	ClipEffectSpec {
		id: "org.olivevideoeditor.Olive.ducking",
		control: 118,
		label: "audio.props.duck_effect",
		params: &[
			ClipParamSpec {
				control: 119,
				input: "threshold_db",
				label: "audio.props.duck_threshold",
				min: -80.0,
				max: 0.0,
				step: 1.0,
				default: -30.0,
			},
			ClipParamSpec {
				control: 120,
				input: "amount_db",
				label: "audio.props.duck_amount",
				min: -40.0,
				max: 0.0,
				step: 1.0,
				default: -12.0,
			},
			ClipParamSpec {
				control: 121,
				input: "attack_ms",
				label: "audio.props.duck_attack",
				min: 0.1,
				max: 500.0,
				step: 0.1,
				default: 50.0,
			},
			ClipParamSpec {
				control: 122,
				input: "release_ms",
				label: "audio.props.duck_release",
				min: 1.0,
				max: 3000.0,
				step: 1.0,
				default: 300.0,
			},
		],
	},
];

const DUCKING_EFFECT_TYPE_ID: &str = "org.olivevideoeditor.Olive.ducking";
const DUCKING_SIDECHAIN_CONTROL: usize = 123;

struct ClipParamField {
	input: &'static str,
	label: &'static str,
	initial: f64,
	field: Entity<SpinBox>,
}

struct ClipSidechainField {
	initial: Option<u64>,
	values: Vec<Option<u64>>,
	combo: Entity<ComboBox>,
}

impl ClipSidechainField {
	fn new(
		initial: Option<u64>,
		tracks: &[SidechainTrackOption],
		window: &mut Window,
		cx: &mut Context<AudioPropertiesContent>,
	) -> Self {
		let initial = initial.filter(|&id| id != 0);
		let mut values = vec![None];
		let mut options = vec![ComboBoxOption::new(
			0,
			i18n::tr("audio.props.duck_sidechain_auto"),
		)];
		for track in tracks {
			if track.track_id == 0 || values.contains(&Some(track.track_id)) {
				continue;
			}
			let index = values.len();
			values.push(Some(track.track_id));
			options.push(ComboBoxOption::new(index, track.label.clone()));
		}
		let selected = match initial {
			None => 0,
			Some(id) => match values.iter().position(|&v| v == Some(id)) {
				Some(index) => index,
				None => {
					let index = values.len();
					values.push(Some(id));
					options.push(ComboBoxOption::new(
						index,
						format!(
							"{} (#{id})",
							i18n::tr("audio.props.duck_sidechain_unavailable")
						),
					));
					index
				}
			},
		};
		let combo = cx.new(|cx| ComboBox::new(DUCKING_SIDECHAIN_CONTROL, options, window, cx));
		combo.update(cx, |combo, cx| combo.set_selected(Some(selected), cx));
		let option_count = values.len();
		cx.subscribe(&combo, move |_this, combo, event: &ComboBoxEvent, cx| {
			let ComboBoxEvent::Selected { value } = *event;
			if value < option_count {
				combo.update(cx, |combo, cx| {
					if combo.selected() != Some(value) {
						combo.set_selected(Some(value), cx);
					}
				});
			}
			cx.notify();
		})
		.detach();
		Self {
			initial,
			values,
			combo,
		}
	}

	fn selected_track(&self, cx: &App) -> Option<u64> {
		let index = self.combo.read(cx).selected()?;
		self.values.get(index).copied().flatten()
	}
}

struct ClipEffectSection {
	type_id: &'static str,
	initial_index: Option<usize>,
	initial_checked: bool,
	enabled: Entity<CheckBox>,
	params: Vec<ClipParamField>,
	sidechain: Option<ClipSidechainField>,
}

impl ClipEffectSection {
	fn new(
		spec: &ClipEffectSpec,
		effects: &[ClipAudioEffect],
		sidechain_tracks: &[SidechainTrackOption],
		window: &mut Window,
		cx: &mut Context<AudioPropertiesContent>,
	) -> Self {
		// Bind to the first enabled instance of this type, or fall back to the
		// first bypassed instance so checking re-enables it without adding a
		// duplicate and leaving it untouched preserves its bypass state.
		let initial_index = effects
			.iter()
			.position(|effect| effect.type_id == spec.id && effect.enabled)
			.or_else(|| effects.iter().position(|effect| effect.type_id == spec.id));
		let initial = initial_index.map(|index| &effects[index]);
		let initial_checked = initial.is_some_and(|effect| effect.enabled);
		let enabled = cx.new(|cx| {
			let state = if initial_checked {
				CheckState::Checked
			} else {
				CheckState::Unchecked
			};
			CheckBox::new(spec.control, state, window, cx).with_label(i18n::tr(spec.label))
		});
		subscribe_checkbox(&enabled, cx);
		let params = spec
			.params
			.iter()
			.map(|param| {
				let value = initial
					.and_then(|effect| {
						effect
							.params
							.iter()
							.find(|(id, _)| id == param.input)
							.map(|(_, value)| *value)
							.or_else(|| match param.input {
								"volume_in" => effect.volume,
								"panning_in" => effect.pan,
								_ => None,
							})
					})
					.filter(|value| value.is_finite())
					.unwrap_or(param.default);
				let (eff_min, eff_max) = (param.min.min(value), param.max.max(value));
				let field = cx.new(|cx| {
					SpinBox::new(
						param.control,
						SliderModel::new(ValueKind::Float, eff_min, eff_max, param.step, value),
						window,
						cx,
					)
				});
				let initial = field.read(cx).value_on_commit(cx).to_f64();
				ClipParamField {
					input: param.input,
					label: param.label,
					initial,
					field,
				}
			})
			.collect();
		let sidechain = (spec.id == DUCKING_EFFECT_TYPE_ID).then(|| {
			let initial_track = initial
				.and_then(|effect| effect.sidechain_track)
				.map(|id| id.raw());
			ClipSidechainField::new(initial_track, sidechain_tracks, window, cx)
		});
		Self {
			type_id: spec.id,
			initial_index,
			initial_checked,
			enabled,
			params,
			sidechain,
		}
	}
}

const BUS_CONTROL_START: usize = 130;
const BUS_CONTROL_STRIDE: usize = 8;

impl AudioPropertiesContent {
	/// Builds the audio properties editor seeded from `audio` and `bus`.
	///
	/// `audio` is the clip's current audio state: `gain` (`0.0..=4.0`, `1.0` =
	/// unity), `pan` (`-1.0..=1.0`), `fade_in`/`fade_out` (seconds, shown in a
	/// `0.0..=10.0` spin box) seed the mix row, and `audio.effects` drives the
	/// effect sections — a section starts checked when an enabled effect with
	/// that type id is present (bypassed instances start unchecked and stay
	/// bypassed unless explicitly edited), and each parameter falls back to the
	/// documented slider default when the effect or parameter is missing
	/// (Volume `1.0`, Pan `0.0`, EQ gains `0.0`, compressor threshold `-24.0`/
	/// ratio `4.0`/attack `10.0`/release `100.0`/makeup `0.0`, limiter ceiling
	/// `-1.0`/release `50.0`, gate threshold `-40.0`/attack `5.0`/release
	/// `100.0`/hold `20.0`, ducking threshold `-30.0`/amount `-12.0`/attack
	/// `50.0`/release `300.0`).
	///
	/// `bus` seeds the ordered master-bus controls with their stored enabled
	/// states and parameters, and `sidechain_tracks` lists the sequence's
	/// selectable audio tracks for explicit Clip Ducking sidechain routing
	/// (excluding the clip's own track). All edits stay in the dialog until
	/// confirmation, and untouched clip effects (including bypassed or duplicate
	/// instances) remain intact on commit.
	pub fn new(
		audio: &ClipAudioState,
		bus: &[AudioBusEffect],
		sidechain_tracks: &[SidechainTrackOption],
		window: &mut Window,
		cx: &mut Context<Self>,
	) -> Self {
		let initial_gain = Some(audio.gain).filter(|v| v.is_finite()).unwrap_or(1.0);
		let gain = cx.new(|cx| {
			SpinBox::new(
				91,
				SliderModel::new(
					ValueKind::Float,
					0.0_f64.min(initial_gain),
					4.0_f64.max(initial_gain),
					0.05,
					initial_gain,
				),
				window,
				cx,
			)
		});
		let initial_pan = Some(audio.pan).filter(|v| v.is_finite()).unwrap_or(0.0);
		let pan = cx.new(|cx| {
			SpinBox::new(
				92,
				SliderModel::new(
					ValueKind::Float,
					(-1.0_f64).min(initial_pan),
					1.0_f64.max(initial_pan),
					0.05,
					initial_pan,
				),
				window,
				cx,
			)
		});
		let initial_fade_in = Some(audio.fade_in.to_f64())
			.filter(|v| v.is_finite())
			.unwrap_or(0.0);
		let fade_in = cx.new(|cx| {
			SpinBox::new(
				93,
				SliderModel::new(
					ValueKind::Float,
					0.0_f64.min(initial_fade_in),
					10.0_f64.max(initial_fade_in),
					0.1,
					initial_fade_in,
				),
				window,
				cx,
			)
		});
		let initial_fade_out = Some(audio.fade_out.to_f64())
			.filter(|v| v.is_finite())
			.unwrap_or(0.0);
		let fade_out = cx.new(|cx| {
			SpinBox::new(
				94,
				SliderModel::new(
					ValueKind::Float,
					0.0_f64.min(initial_fade_out),
					10.0_f64.max(initial_fade_out),
					0.1,
					initial_fade_out,
				),
				window,
				cx,
			)
		});
		let clip_effects = CLIP_EFFECTS
			.iter()
			.map(|spec| ClipEffectSection::new(spec, &audio.effects, sidechain_tracks, window, cx))
			.collect();
		let bus_effects = bus
			.iter()
			.enumerate()
			.map(|(index, effect)| {
				let spec = BUS_EFFECTS.iter().find(|spec| spec.id == effect.type_id);
				BusEffectRow::new(
					BUS_CONTROL_START + index * BUS_CONTROL_STRIDE,
					BusEffectSource::Existing(index),
					spec,
					Some(effect),
					window,
					cx,
				)
			})
			.collect();
		let mut content = Self {
			gain,
			pan,
			fade_in,
			fade_out,
			clip_effects,
			bus_effects,
			removed_bus_effects: Vec::new(),
			next_bus_control: BUS_CONTROL_START + bus.len() * BUS_CONTROL_STRIDE,
			loudness: None,
			initial_mix: (0.0, 0.0, 0.0, 0.0),
			initial_effects: audio.effects.clone(),
			error: None,
		};
		content.initial_mix = content.mix(cx);
		content
	}

	/// Returns the per-clip mix controls as
	/// `(gain, pan, fade_in_seconds, fade_out_seconds)`.
	///
	/// `gain` is linear (`0.0..=4.0`, `1.0` = unity), `pan` runs `-1.0` (hard
	/// left) to `1.0` (hard right), and the fade lengths are in seconds
	/// (`0.0..=10.0`). The host multiplies the two fades by 1000 before passing
	/// them to the engine, which expects milliseconds. `cx` is only used to read
	/// the widgets.
	pub fn mix(&self, cx: &App) -> (f64, f64, f64, f64) {
		(
			self.gain.read(cx).value_on_commit(cx).to_f64(),
			self.pan.read(cx).value_on_commit(cx).to_f64(),
			self.fade_in.read(cx).value_on_commit(cx).to_f64(),
			self.fade_out.read(cx).value_on_commit(cx).to_f64(),
		)
	}

	/// Whether any per-clip audio control changed since the dialog opened.
	pub fn clip_changed(&self, cx: &App) -> bool {
		self.clip_audio_commit(0, cx).is_some()
	}

	/// Returns only the per-clip mix and effect changes the user made.
	///
	/// Untouched effect sections — along with any bypassed instances, duplicate
	/// instances of the same effect type, or unrecognized effects — are omitted
	/// from the commit so their order, parameters, and bypass states stay intact.
	pub(crate) fn clip_audio_commit(&self, clip: u64, cx: &App) -> Option<ClipAudioCommit> {
		let (gain, pan, fade_in, fade_out) = self.mix(cx);
		let gain = (gain != self.initial_mix.0).then_some(gain);
		let pan = (pan != self.initial_mix.1).then_some(pan);
		let fade = (fade_in != self.initial_mix.2 || fade_out != self.initial_mix.3)
			.then_some((fade_in, fade_out));

		let mut updates = Vec::new();
		let mut sidechain_updates = Vec::new();
		let mut enable_indices = Vec::new();
		let mut removals = Vec::new();
		let mut additions = Vec::new();
		let mut addition_sidechains = Vec::new();

		for section in &self.clip_effects {
			let checked = section.enabled.read(cx).state() == CheckState::Checked;
			let changed_params: Vec<(String, f64)> = section
				.params
				.iter()
				.filter_map(|param| {
					let value = param.field.read(cx).value_on_commit(cx).to_f64();
					(value != param.initial).then(|| (param.input.to_string(), value))
				})
				.collect();
			let sidechain_change = section.sidechain.as_ref().and_then(|sidechain| {
				let current = sidechain.selected_track(cx);
				(current != sidechain.initial).then_some(current)
			});
			match (section.initial_index, section.initial_checked, checked) {
				(Some(index), true, false) => {
					removals.push(index);
				}
				(Some(index), false, true) => {
					enable_indices.push(index);
					if !changed_params.is_empty() {
						updates.push((index, changed_params));
					}
					if let Some(track) = sidechain_change {
						sidechain_updates.push((index, track));
					}
				}
				(Some(index), _, _) => {
					if !changed_params.is_empty() {
						updates.push((index, changed_params));
					}
					if let Some(track) = sidechain_change {
						sidechain_updates.push((index, track));
					}
				}
				(None, _, true) => {
					let params = section
						.params
						.iter()
						.map(|param| {
							(
								param.input.to_string(),
								param.field.read(cx).value_on_commit(cx).to_f64(),
							)
						})
						.collect();
					let addition_offset = additions.len();
					additions.push((section.type_id.to_string(), params));
					if let Some(track_id) = section
						.sidechain
						.as_ref()
						.and_then(|sidechain| sidechain.selected_track(cx))
					{
						addition_sidechains.push((addition_offset, track_id));
					}
				}
				(None, _, false) => {}
			}
		}

		removals.sort_unstable();
		removals.dedup();
		let final_len = self.initial_effects.len() - removals.len();
		let commit = ClipAudioCommit {
			clip,
			gain,
			pan,
			fade,
			updates,
			sidechain_updates,
			enable_indices,
			removals,
			final_len,
			additions,
			addition_sidechains,
		};
		(!commit.is_empty()).then_some(commit)
	}

	/// Returns the currently selected Clip Ducking sidechain source track id
	/// (`None` means `Auto (Legacy Mix)`).
	pub fn ducking_sidechain_track(&self, cx: &App) -> Option<u64> {
		self.clip_effects
			.iter()
			.find_map(|section| section.sidechain.as_ref())
			.and_then(|sidechain| sidechain.selected_track(cx))
	}

	/// Returns the Clip Ducking sidechain picker's `(track_id, label)` entries
	/// in display order (for tests).
	#[cfg(test)]
	pub(crate) fn ducking_sidechain_options(&self, cx: &App) -> Vec<(Option<u64>, String)> {
		let Some(sidechain) = self
			.clip_effects
			.iter()
			.find_map(|section| section.sidechain.as_ref())
		else {
			return Vec::new();
		};
		let combo = sidechain.combo.read(cx);
		sidechain
			.values
			.iter()
			.enumerate()
			.map(|(index, &track)| {
				(
					track,
					combo.option_label(index).unwrap_or_default().to_string(),
				)
			})
			.collect()
	}

	/// Returns the Clip Ducking sidechain combo box entity (for tests).
	#[cfg(test)]
	pub(crate) fn ducking_sidechain_combo(&self) -> Option<&Entity<ComboBox>> {
		self.clip_effects
			.iter()
			.find_map(|section| section.sidechain.as_ref())
			.map(|sidechain| &sidechain.combo)
	}

	/// Collects the currently checked clip audio effect sections.
	///
	/// Returns one `(effect_type_id, params)` pair per checked effect section,
	/// in the dialog's fixed chain order: Volume, Pan, EQ, Compressor, Limiter,
	/// Gate, Ducking. Unchecked sections are omitted entirely. `params` holds
	/// `(input_id, value)` pairs in that effect's own order. Values are raw
	/// slider values in their natural units (dB for gains and thresholds, ms
	/// for times, `1.0` = unity volume). `cx` is only used to read the widgets.
	pub fn effects(&self, cx: &App) -> Vec<(String, Vec<(String, f64)>)> {
		self.clip_effects
			.iter()
			.filter(|section| section.enabled.read(cx).state() == CheckState::Checked)
			.map(|section| {
				let params = section
					.params
					.iter()
					.map(|param| {
						(
							param.input.to_string(),
							param.field.read(cx).value_on_commit(cx).to_f64(),
						)
					})
					.collect();
				(section.type_id.to_string(), params)
			})
			.collect()
	}

	/// Returns only the changes the user made to the master-bus chain.
	pub(crate) fn bus_effect_edits(&self, cx: &App) -> Vec<AudioBusEdit> {
		let mut removed = self.removed_bus_effects.clone();
		removed.sort_unstable_by(|a, b| b.cmp(a));
		let mut edits: Vec<_> = removed.into_iter().map(AudioBusEdit::Remove).collect();
		for (index, row) in self.bus_effects.iter().enumerate() {
			if let BusEffectSource::Added(type_id) = row.source {
				edits.push(AudioBusEdit::Add(type_id));
			}
			let enabled = row.enabled.read(cx).state() == CheckState::Checked;
			if enabled != row.was_enabled {
				edits.push(AudioBusEdit::SetEnabled(index, enabled));
			}
			for param in &row.params {
				let value = param.field.read(cx).value_on_commit(cx).to_f64();
				if value != param.initial {
					edits.push(AudioBusEdit::SetParam(index, param.input, value));
				}
			}
		}
		edits
	}

	/// Shows an integrated-LUFS / peak measurement under the audio form.
	///
	/// `loudness` is the measurement to display (`None` hides the row); `cx` is
	/// notified so the dialog repaints. The text is formatted as
	/// "N.N LUFS / N.N dBFS". This is display-only: the value is not read by
	/// [`Self::mix`], [`Self::effects`] or [`Self::bus_effect_edits`], so it never
	/// feeds back into the commit.
	pub fn set_loudness(&mut self, loudness: Option<LoudnessMeasurement>, cx: &mut Context<Self>) {
		self.loudness = loudness;
		cx.notify();
	}

	/// The effect chain as it was when the dialog opened.
	pub fn initial_effects(&self) -> &[ClipAudioEffect] {
		&self.initial_effects
	}

	/// Sets or clears the validation error shown under the audio form.
	///
	/// `error` is rendered in red below the fields while it is `Some`; passing
	/// `None` removes the row. `cx` is notified so the dialog repaints. The host
	/// calls this with the engine's message when the commit is rejected, and the
	/// dialog stays open so the user can correct the values.
	pub fn set_error(&mut self, error: Option<String>, cx: &mut Context<Self>) {
		self.error = error;
		cx.notify();
	}
}

impl Render for AudioPropertiesContent {
	fn render(&mut self, window: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
		let colors = cx.default_colors().clone();
		let fields = div()
			.flex()
			.flex_col()
			.gap_3()
			.w_full()
			.child(section_header(
				&colors,
				i18n::tr("audio.props.master_bus").into(),
			))
			.child(
				div()
					.flex()
					.flex_wrap()
					.gap_2()
					.children(BUS_EFFECTS.iter().map(|spec| {
						let name = spec.id.rsplit('.').next().unwrap_or(spec.id);
						let on_add = cx.listener(move |this, _, window, cx| {
							this.bus_effects.push(BusEffectRow::new(
								this.next_bus_control,
								BusEffectSource::Added(spec.id),
								Some(spec),
								None,
								window,
								cx,
							));
							this.next_bus_control += BUS_CONTROL_STRIDE;
							cx.notify();
						});
						pill_button(
							spec.id,
							i18n::tr(spec.add_label),
							colors.background,
							crate::widgets::theme::neutral_hover(&colors),
							colors.text,
						)
						.debug_selector(move || format!("master-bus-add-{name}"))
						.on_click(on_add)
					})),
			)
			.children(self.bus_effects.iter().enumerate().map(|(index, row)| {
				let on_remove = cx.listener(move |this, _, _, cx| {
					if let BusEffectSource::Existing(original) =
						this.bus_effects.remove(index).source
					{
						this.removed_bus_effects.push(original);
					}
					cx.notify();
				});
				div()
					.id(ElementId::named_usize("master-bus-effect", row.control))
					.flex()
					.flex_col()
					.gap_2()
					.p_2()
					.rounded_md()
					.border_1()
					.border_color(colors.border)
					.child(
						div()
							.flex()
							.items_center()
							.justify_between()
							.gap_2()
							.child(
								div()
									.debug_selector(move || format!("master-bus-enable-{index}"))
									.child(row.enabled.clone()),
							)
							.child(
								pill_button(
									"remove-master-bus-effect",
									i18n::tr("inspector.context.remove"),
									colors.background,
									crate::widgets::theme::neutral_hover(&colors),
									colors.text,
								)
								.debug_selector(move || format!("master-bus-remove-{index}"))
								.on_click(on_remove),
							),
					)
					.children(row.params.iter().map(|param| {
						let input = param.input;
						form_row(
							&colors,
							i18n::tr(param.label).into(),
							div()
								.debug_selector(move || format!("master-bus-param-{index}-{input}"))
								.child(param.field.clone()),
						)
					}))
			}))
			.child(div().h_px().border_t_1().border_color(colors.border))
			.child(section_header(
				&colors,
				i18n::tr("audio.props.clip_audio").into(),
			))
			.child(form_row(
				&colors,
				i18n::tr("audio.props.gain").into(),
				div()
					.debug_selector(|| "clip-audio-gain".into())
					.child(self.gain.clone()),
			))
			.child(form_row(
				&colors,
				i18n::tr("audio.props.pan").into(),
				self.pan.clone(),
			))
			.child(form_row(
				&colors,
				i18n::tr("audio.props.fade_in").into(),
				self.fade_in.clone(),
			))
			.child(form_row(
				&colors,
				i18n::tr("audio.props.fade_out").into(),
				self.fade_out.clone(),
			))
			.children(self.clip_effects.iter().map(|section| {
				let short_name = section
					.type_id
					.rsplit('.')
					.next()
					.unwrap_or(section.type_id);
				div()
					.flex()
					.flex_col()
					.gap_3()
					.child(
						div()
							.debug_selector(move || format!("clip-effect-enable-{short_name}"))
							.child(section.enabled.clone()),
					)
					.when_some(section.sidechain.as_ref(), |col, sidechain| {
						col.child(form_row(
							&colors,
							i18n::tr("audio.props.duck_sidechain").into(),
							div()
								.debug_selector(move || {
									format!("clip-effect-sidechain-{short_name}")
								})
								.child(sidechain.combo.clone()),
						))
					})
					.children(section.params.iter().map(|param| {
						let input = param.input;
						form_row(
							&colors,
							i18n::tr(param.label).into(),
							div()
								.debug_selector(move || {
									format!("clip-effect-param-{short_name}-{input}")
								})
								.child(param.field.clone()),
						)
					}))
			}));
		div()
			.flex()
			.flex_col()
			.gap_2()
			.child(
				div()
					.id("audio-properties-scroll")
					.overflow_y_scroll()
					.max_h(window.viewport_size().height * 0.65)
					.pr_2()
					.child(fields),
			)
			.child(if let Some(l) = self.loudness {
				gpui_kit::div().text_xs().child(format!(
					"{}: {:.1} LUFS / {:.1} dBFS",
					i18n::tr("audio.props.loudness"),
					l.integrated_lufs,
					l.peak_dbfs
				))
			} else {
				gpui_kit::div()
			})
			.child(if let Some(error) = &self.error {
				div()
					.debug_selector(|| "audio-props-error".into())
					.text_color(gpui_kit::rgb(0xe5484d))
					.text_xs()
					.child(error.clone())
			} else {
				div()
			})
	}
}

/// Creates a single-line text field already holding `value`.
///
/// `value` is moved into a new [`TextValue`] that wraps a fresh [`InputState`]
/// built against `window`; `cx` is the caller's context and is used both to
/// create the nested input entity and to seed the text. `T` is only the caller's
/// view type, it is not stored anywhere. The returned entity is readable
/// immediately, so callers can inspect the seeded text without another update;
/// an empty `value` yields an empty field.
pub(crate) fn text_field<T: 'static>(
	value: String,
	window: &mut Window,
	cx: &mut Context<T>,
) -> Entity<TextValue> {
	let field = cx.new(|cx| {
		let editor = cx.new(|cx| InputState::new(window, cx));
		TextValue { editor }
	});
	field.update(cx, |field, cx| field.set_value(value, window, cx));
	field
}

/// Keeps a dialog checkbox in sync with its own toggle events.
///
/// A [`CheckBox`] is request-only: it emits [`CheckBoxEvent::Toggled`] carrying
/// the state it *would* move to, and leaves changing itself to its owner. This
/// subscribes to `check` on `cx` and accepts every toggle by writing the
/// proposed state back through [`CheckBox::set_state`], which is how the
/// dialogs in this module react to checkbox clicks without a separate model.
/// The subscription is detached, so it lives as long as `cx` (the owning view);
/// `check` must stay alive at least that long. `T` is the subscribing view type
/// and is not stored.
pub(crate) fn subscribe_checkbox<T: 'static>(check: &Entity<CheckBox>, cx: &mut Context<T>) {
	cx.subscribe(check, |_this, check, event: &CheckBoxEvent, cx| {
		let CheckBoxEvent::Toggled { state, .. } = event;
		check.update(cx, |check, cx| check.set_state(*state, cx));
	})
	.detach();
}

pub(crate) fn rgba_from_array(color: [f64; 4]) -> gpui_kit::Rgba {
	gpui_kit::Rgba {
		r: color[0] as f32,
		g: color[1] as f32,
		b: color[2] as f32,
		a: color[3] as f32,
	}
}

pub(crate) fn color_from_rgba(color: gpui_kit::Rgba) -> [f64; 4] {
	[
		color.r as f64,
		color.g as f64,
		color.b as f64,
		color.a as f64,
	]
}

#[allow(dead_code)]
fn parse_hex_color(text: SharedString) -> Option<[f64; 4]> {
	let text = text.trim().trim_start_matches('#');
	if text.len() != 6 {
		return None;
	}
	let r = u8::from_str_radix(&text[0..2], 16).ok()?;
	let g = u8::from_str_radix(&text[2..4], 16).ok()?;
	let b = u8::from_str_radix(&text[4..6], 16).ok()?;
	Some([r as f64 / 255.0, g as f64 / 255.0, b as f64 / 255.0, 1.0])
}
