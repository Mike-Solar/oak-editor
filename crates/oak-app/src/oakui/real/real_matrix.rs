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

//! Opt-in native plugin verification. See docs/ofx-real-matrix.md.
use super::*;
use crate::oakui::{
	effectchain,
	engine::{AppEngine, EffectKeyframeInterpolation, EffectValue},
	renderops,
};
use crate::panels::ofx_params::OfxParamsView;
use crate::widgets::timeline::Frame;
use gpui_kit::{TestAppContext, size};
use quercus_engine_rs::{
	node::{self, NodeId, NodeKind, Project},
	ofx as host_api,
	preview_video::FrameOrigin,
	render::{self, RenderBackend},
	state,
	types::PixelFormat,
};
use std::{io::Write, path::Path};

const CROP: &str = "net.sf.openfx.CropPlugin";
const INVERT: &str = "net.sf.openfx.Invert";
const BLUR: &str = "net.sf.cimg.CImgBlur";
const ORDER: [i64; 9] = [0, 1, 2, 3, 4, 2, 0, 4, 1];
const N: usize = 64 * 36;
fn media(dir: &Path, mask: bool) -> String {
	let path = dir.join(if mask { "mask.y4m" } else { "source.y4m" });
	let mut file = std::fs::File::create_new(&path).unwrap();
	writeln!(file, "YUV4MPEG2 W64 H36 F25:1 Ip A1:1 C444alpha").unwrap();
	for f in 0..8 {
		writeln!(file, "FRAME").unwrap();
		let mut y = [48; N];
		y[18 * 64 + 32] = 208;
		file.write_all(&y).unwrap();
		file.write_all(&[128; N * 2]).unwrap();
		file.write_all(&[if mask { [0, 128, 255][f % 3] } else { 255 }; N])
			.unwrap();
	}
	path.to_str().unwrap().to_owned()
}

#[gpui_kit::test]
async fn ofx_real_matrix(cx: &mut TestAppContext) {
	let Ok(mode) = std::env::var("OAK_MATRIX_MODE") else {
		return;
	};
	eprintln!("matrix host {}", std::process::id());
	let worker = match mode.as_str() {
		"worker" => true,
		"inline" => false,
		_ => panic!("unknown backend"),
	};
	let dir = std::path::PathBuf::from(std::env::var_os("OAK_MATRIX_DIR").unwrap());
	assert!(dir.is_absolute());
	let dir = dir.join(&mode);
	std::fs::create_dir(&dir).unwrap();
	let source_path = media(&dir, false);
	let mask_path = media(&dir, true);
	let _guard = crate::oakui::graphops::test_lock();
	let _host = crate::oakui::ofx::tests::HOST_LOCK.lock().unwrap();
	assert!(host_api::scan_path("/usr/OFX/Plugins"));
	let plugins = host_api::plugins();
	for (id, major, bundle) in [(CROP, 1, "Misc"), (INVERT, 2, "Misc"), (BLUR, 3, "CImg")] {
		let matches = plugins
			.iter()
			.filter(|p| p.identifier == id)
			.collect::<Vec<_>>();
		assert_eq!(matches.len(), 1);
		assert_eq!(matches[0].version, (major, 0));
		assert!(
			matches[0]
				.path
				.starts_with(&format!("/usr/OFX/Plugins/{bundle}.ofx.bundle")),
			"{}",
			matches[0].path
		);
	}
	host_api::register_plugin_nodes();
	host_api::install_render_executor();
	assert!(render::manager_init(if worker {
		RenderBackend::Processes
	} else {
		RenderBackend::Threads
	}));
	cx.update(|cx| {
		gpui_kit::init(cx);
		cx.init_colors();
	});
	let engine = cx.update(|cx| cx.new(RealEngine::create));
	let mut matrix = Matrix {
		worker,
		revision: 10000,
		dir: &dir,
	};
	for id in [CROP, INVERT, BLUR] {
		let (effect, mask, base) = cx.update(|app| {
			engine.update(app, |e, cx| {
				e.new_project(cx);
				e.set_project_color_settings(
					"srgb_legacy".into(),
					"srgb".into(),
					"srgb".into(),
					cx,
				);
				assert_eq!(state::color_working_space(), "srgb_legacy");
				assert!(!crate::oakui::displaycolor::is_active());
				let p = e.project.clone().unwrap();
				let seq = e.sequence.unwrap();
				assert!(p.sequence_set_video_params(seq, 64, 36, 25, 1));
				let footage = p.import_footage(&source_path).unwrap();
				let mask = p.import_footage(&mask_path).unwrap();
				let s = e.session.as_ref().unwrap();
				let host = s
					.execute(EditCommand::PlaceFootageClip {
						footage,
						kind: DomainTrackKind::Video,
						track_index: 0,
						in_ts: 0,
						out_ts: 5,
						media_in_ts: 0,
					})
					.unwrap()
					.primary
					.unwrap();
				crate::oakui::ofx::update_project(&p, seq).unwrap();
				let base = if id == CROP {
					vec![]
				} else {
					matrix.snapshot(&p);
					matrix.frame(&p, seq, 0, &format!("{id}-base"), false)
				};
				let node = s
					.execute(EditCommand::EffectInsert {
						host,
						index: 0,
						type_id: id.into(),
					})
					.unwrap()
					.primary
					.unwrap();
				e.apply_stack_change(cx);
				e.set_selected_clips(vec![ClipId(host.raw())], cx);
				e.expanded_effects.insert(node.raw());
				(EffectId(node.raw()), mask, base)
			})
		});
		let window = cx.open_window(size(px(600.), px(900.)), |w, cx| {
			OfxParamsView::new(effect, engine.clone(), w, cx)
		});
		cx.run_until_parked();
		let view = window.root(cx).unwrap();
		if id == CROP {
			let visual = gpui_kit::VisualTestContext::from_window(window.into(), cx).into_mut();
			for extent in [1, 0, 1] {
				visual.update(|_, app| {
					engine.update(app, |e, cx| {
						e.set_effect_param(effect, "extent", EffectValue::Combo(extent), cx)
							.unwrap();
						let v = e
							.effect_params_at(effect, Frame(0))
							.unwrap()
							.into_iter()
							.find(|p| p.input_id == "extent")
							.unwrap()
							.value;
						assert_eq!(v.to_double(), extent as f64);
					});
				});
				visual.run_until_parked();
				visual.update(|w, app| {
					w.draw(app).clear(app);
					assert_eq!(
						view.read(app).matrix_control("size"),
						extent == 1,
						"extent {extent}"
					);
				});
			}
			eprintln!("matrix Crop passed");
			continue;
		}
		let key = if id == INVERT { "mix" } else { "size" };
		let expected = |f: i64| {
			if id == INVERT {
				EffectValue::Float(f as f64 / 4.)
			} else {
				EffectValue::Vec2([f as f64, f as f64 / 2.])
			}
		};
		cx.update(|app| {
			engine.update(app, |e, cx| {
				e.set_effect_param(
					effect,
					"NatronOfxParamProcessA",
					EffectValue::Boolean(false),
					cx,
				)
				.unwrap();
				if id == BLUR {
					e.set_effect_param(effect, "uniform", EffectValue::Boolean(false), cx)
						.unwrap();
					e.set_effect_param(effect, "boundary", EffectValue::Combo(1), cx)
						.unwrap();
				}
				for f in [0, 4] {
					e.upsert_effect_keyframe(
						effect,
						key,
						Frame(f),
						expected(f),
						EffectKeyframeInterpolation::Linear,
						(0., 0.),
						(0., 0.),
						cx,
					)
					.unwrap();
				}
				let param = |e: &RealEngine, name: &str, f| {
					e.effect_params_at(effect, Frame(f))
						.unwrap()
						.into_iter()
						.find(|p| p.input_id == name)
						.unwrap()
				};
				assert!(node::undo());
				assert_eq!(param(e, key, 0).keyframes.len(), 1);
				assert!(node::redo());
				for f in ORDER {
					assert_eq!(param(e, key, f).value, expected(f));
				}
				let p = e.project.clone().unwrap();
				let seq = e.sequence.unwrap();
				let mut references = std::collections::HashMap::<(bool, i64), Vec<f32>>::new();
				let mut run = |p: &Project, seq, stage: &str, connected: bool| {
					matrix.snapshot(p);
					for (i, f) in ORDER.into_iter().enumerate() {
						let samples = matrix.frame(p, seq, f, &format!("{id}-{stage}-{i}"), i < 5);
						verify(id, f, connected, &base, &samples);
						if let Some(reference) = references.get(&(connected, f)) {
							assert!(
								reference
									.iter()
									.zip(samples)
									.all(|(a, b)| (a - b).abs() <= 1e-5),
								"{stage} {id} f={f}"
							);
						} else {
							references.insert((connected, f), samples);
						}
					}
				};
				run(&p, seq, "live", false);
				if id == INVERT {
					let choices = effectchain::combo_options(&param(e, "Mask", 0));
					let choice = choices
						.iter()
						.find(|s| s.ends_with(&format!("[#{}]", mask.raw())))
						.unwrap();
					for (stage, v, on) in [
						("connected", choice, true),
						("disconnected", &choices[0], false),
						("reconnected", choice, true),
					] {
						e.set_effect_param(effect, "Mask", EffectValue::StrCombo(v.clone()), cx)
							.unwrap();
						run(&p, seq, stage, on);
					}
					assert!(node::undo());
					run(&p, seq, "undo", false);
					assert!(node::redo());
					run(&p, seq, "redo", true);
				}
				let file = dir.join(format!("{id}.xml"));
				std::fs::write(&file, p.to_xml_bytes().unwrap()).unwrap();
				let reopened = Project::from_xml_bytes(&std::fs::read(file).unwrap())
					.unwrap()
					.0
					.unwrap();
				let restored = reopened
					.node_ids()
					.into_iter()
					.find(|n| reopened.node_kind(*n) == Some(NodeKind::Sequence))
					.unwrap();
				let restored_fx = reopened
					.node_ids()
					.into_iter()
					.find(|n| reopened.node_type_id(*n).as_deref() == Some(id))
					.unwrap();
				for f in ORDER {
					let values = reopened
						.value_at_time(
							restored_fx,
							key,
							-1,
							quercus_engine_rs::types::Rational::new(f, 25),
						)
						.unwrap()
						.f;
					match expected(f) {
						EffectValue::Vec2(v) => assert_eq!(values[..2], v),
						EffectValue::Float(v) => assert_eq!(values[0], v),
						_ => unreachable!(),
					}
				}
				run(&reopened, restored, "restored", id == INVERT);
				matrix.snapshot(&p);
				let settings = crate::oakui::engine::ExportSettings {
					format: 5,
					video_codec: 5,
					..Default::default()
				};
				let session = e
					.start_export_of(
						seq.raw(),
						&settings,
						dir.join(format!("{mode}-{id}_[###].png")),
					)
					.unwrap();
				loop {
					if let crate::oakui::engine::ExportEvent::Finished(ok, reason) = session
						.events
						.recv_timeout(std::time::Duration::from_secs(30))
						.unwrap()
					{
						assert!(ok, "{reason}");
						break;
					}
				}
				for f in 0..5 {
					let file = dir.join(format!("{mode}-{id}_{f:03}.png"));
					let image =
						image::open(&file).unwrap_or_else(|err| panic!("{} {err}", file.display()));
					let rgba = image.as_rgba16().unwrap();
					assert_eq!(rgba.dimensions(), (64, 36));
					for (i, (&a, &b)) in references[&(id == INVERT, f)]
						.iter()
						.zip(rgba.as_raw())
						.enumerate()
					{
						assert!(
							(a.clamp(0., 1.) - b as f32 / 65535.).abs() <= 1. / 65535.,
							"sequence {id} f={f} i={i} display={a} PNG={b}"
						);
					}
				}
				assert!(!dir.join(format!("{mode}-{id}_005.png")).exists());
				eprintln!("matrix {id} passed");
			})
		});
	}
}

struct Matrix<'a> {
	worker: bool,
	revision: u64,
	dir: &'a Path,
}
impl Matrix<'_> {
	fn snapshot(&mut self, p: &Project) {
		self.revision += 1;
		if self.worker {
			assert!(render::manager_set_graph_snapshot(p, self.revision));
		} else {
			assert!(render::manager_set_inline_project(p));
		}
	}
	fn frame(&self, p: &Project, seq: NodeId, f: i64, label: &str, playback: bool) -> Vec<f32> {
		let tb = (1, 25);
		let frame = if playback {
			renderops::wait_video_frame(
				renderops::submit_playback_video_frame(
					p,
					seq,
					f,
					tb,
					64,
					36,
					Some(PixelFormat::F32),
					f,
					self.revision,
				)
				.unwrap(),
			)
			.unwrap()
		} else {
			renderops::render_sequence_frame(p, seq, f, tb, 64, 36, Some(PixelFormat::F32)).unwrap()
		};
		let renderops::RenderedFrame::Sdk(raw) = &frame;
		// The unfiltered source may take the compositor GPU readback path.
		if self.worker {
			assert_eq!(raw.info().origin, FrameOrigin::SharedMemory);
		} else {
			assert_ne!(raw.info().origin, FrameOrigin::SharedMemory);
		}
		let display = frame.to_display().unwrap().2.unwrap();
		assert_eq!(display.len(), N * 4);
		let path = self.dir.join(format!("{label}.png"));
		renderops::ProgramCapture::request(p, seq, f, tb, None)
			.unwrap()
			.write_png(&path)
			.unwrap();
		let png = image::open(&path).unwrap();
		let png = png.as_rgba16().unwrap();
		assert_eq!(png.dimensions(), (64, 36));
		for (i, ((a, b), c)) in raw
			.f32_samples()
			.iter()
			.zip(&display)
			.zip(png.as_raw())
			.enumerate()
		{
			assert!(
				a.is_finite()
					&& (a - b).abs() <= 1e-5
					&& (b.clamp(0., 1.) - (*c as f32 / 65535.)).abs() <= 1. / 65535.,
				"{label} {i}: raw {a}, display {b}, png {c}"
			);
		}
		let reference = self
			.dir
			.with_file_name("inline")
			.join(format!("{label}.f32"));
		if self.worker {
			let bytes = std::fs::read(reference).unwrap();
			assert_eq!(bytes.len(), display.len() * 4);
			for (i, (b, v)) in bytes.chunks_exact(4).zip(&display).enumerate() {
				let a = f32::from_le_bytes(b.try_into().unwrap());
				assert!(
					(a - v).abs() <= 1e-5,
					"{label} sample {i}: inline {a}, worker {v}"
				);
			}
		} else {
			std::fs::write(
				reference,
				display
					.iter()
					.flat_map(|v| v.to_le_bytes())
					.collect::<Vec<_>>(),
			)
			.unwrap();
		}
		display
	}
}
fn verify(id: &str, f: i64, connected: bool, base: &[f32], samples: &[f32]) {
	let center = (18 * 64 + 32) * 4;
	assert!(base[center] > base[0] + 0.4);
	if id == BLUR && f > 0 {
		assert!(
			samples[center] < base[center] - 1e-5
				&& samples[center + 4] > base[center + 4] + 1e-5
				&& samples[center + 256] > base[center + 256] + 1e-5,
			"blur f={f}: {:?}",
			&samples[center..center + 8]
		);
		return;
	}
	let mask = if connected {
		[0., 128. / 255., 1.][f as usize % 3]
	} else {
		1.
	};
	for (i, (&a, &b)) in base.iter().zip(samples).enumerate() {
		let expected = if i % 4 == 3 {
			a
		} else {
			a + (1. - 2. * a) * mask * (f as f32 / 4.)
		};
		assert!(
			(expected - b).abs() <= 1e-5,
			"{id} f={f} mask={mask} i={i} input={a} got={b} expected={expected}"
		);
	}
}
