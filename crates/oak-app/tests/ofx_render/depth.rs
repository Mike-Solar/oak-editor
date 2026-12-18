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
use oakapp::oakui::renderops;
use quercus_engine_rs::{node::NodeId, types::PixelFormat};

pub(super) fn check(editor: &EditorSession, seq: NodeId, host: NodeId, worker: bool) {
	let p = editor.project();
	let insert = |index, name: &str| {
		editor
			.execute(EditCommand::EffectInsert {
				host,
				index,
				type_id: format!("{ID}.{name}"),
			})
			.unwrap()
			.primary
			.unwrap()
	};
	let ramp = insert(0, "ramp");
	let revision = std::cell::Cell::new(0);
	let sample = |p: &quercus_engine_rs::node::Project, seq, name: &str, steps: f32| {
		revision.set(revision.get() + 1);
		if worker {
			assert!(render::manager_set_graph_snapshot(p, revision.get()));
		} else {
			assert!(render::manager_set_inline_project(p));
		}
		for w in [64, 128] {
			let renderops::RenderedFrame::Sdk(frame) = renderops::render_sequence_frame(
				p,
				seq,
				1,
				(1001, 24000),
				w,
				w * 9 / 16,
				Some(PixelFormat::F32),
			)
			.unwrap();
			let samples = frame.f32_samples();
			assert_eq!(samples.len(), (w * w * 9 / 4) as usize);
			let quant = |v: f32| {
				if steps > 0. {
					(v.clamp(0., 1.) * steps).round() / steps
				} else {
					v
				}
			};
			let tolerance = if name == "halfcopy" { 0.0005 } else { 0.000002 };
			for (i, pixel) in samples.chunks_exact(4).enumerate() {
				let x = i as i32 % w;
				let mut expected = if x < 2 {
					[0.; 4]
				} else {
					[
						x as f32 / w as f32,
						0.3333,
						1.375,
						if x < w / 2 { 0.5 } else { 1. },
					]
					.map(quant)
				};
				let a = expected[3];
				for c in &mut expected[..3] {
					*c *= a;
				}
				assert!(
					pixel
						.iter()
						.zip(expected)
						.all(|(a, b)| (a - b).abs() < tolerance),
					"{name} {x}: {pixel:?} expected {expected:?}"
				);
			}
		}
	};
	sample(&p, seq, "ramp", 0.);
	let path =
		Path::new(&std::env::var_os("OAK_TEST_PROJECT").unwrap()).with_extension("depth.png");
	let capture = |p: &quercus_engine_rs::node::Project, seq, steps: f32| {
		renderops::ProgramCapture::request(
			p,
			seq,
			1,
			(1001, 24000),
			if worker {
				revision.set(revision.get() + 1);
				Some(revision.get())
			} else {
				None
			},
		)
		.unwrap()
		.write_png(&path)
		.unwrap();
		let decoded = image::open(&path).unwrap();
		assert_eq!(decoded.color(), image::ColorType::Rgba16);
		let img = decoded.into_rgba16();
		assert_eq!(img.dimensions(), (640, 360));
		let q = |v: f32| {
			if steps > 0. {
				(v.clamp(0., 1.) * steps).round() / steps
			} else {
				v
			}
		};
		let mut expected = Vec::new();
		for x in 0..640 {
			expected.extend(if x < 2 {
				[0.; 4]
			} else {
				[
					x as f32 / 640.,
					0.3333,
					1.375,
					if x < 320 { 0.5 } else { 1. },
				]
				.map(q)
			});
		}
		use quercus_engine_rs::state;
		quercus_engine_rs::utils::working_to_display_target(
			&mut expected,
			&state::color_working_space(),
			&state::color_output_gamut(),
			&state::color_output_transfer(),
		);
		for (i, (v, refval)) in img.as_raw().iter().zip(expected.iter().cycle()).enumerate() {
			let code = (refval.clamp(0., 1.) * 65535.).round() as u16;
			assert!(v.abs_diff(code) <= 2, "sample {i} got {v} expected {code}");
		}
	};
	capture(&p, seq, 0.);
	// Exercise the sequence encoder with the same translucent F32 ramp.
	let sequence_path = path.with_extension("sequence_[##].png");
	let params = task::EncodingParams {
		format: 5,
		video_enabled: true,
		video_codec: 5,
		video_width: 640,
		video_height: 360,
		video_time_base_num: 1001,
		video_time_base_den: 24000,
		export_length_num: 1001,
		export_length_den: 12000,
		..Default::default()
	};
	let job = task::export(&p, seq, sequence_path.to_str().unwrap(), &params).unwrap();
	assert!(job.wait(), "{}", job.error());
	let reference = image::open(&path).unwrap().into_rgba16();
	for i in 0..2 {
		let img = image::open(path.with_extension(format!("sequence_{i:02}.png"))).unwrap();
		let out = img.as_rgba16().unwrap();
		assert_eq!(out.dimensions(), reference.dimensions());
		assert!(
			out.as_raw()
				.iter()
				.zip(reference.as_raw())
				.all(|(a, b)| a.abs_diff(*b) <= 2)
		);
	}
	assert!(!path.with_extension("sequence_02.png").exists());
	for (name, steps) in [
		("bytecopy", 255.),
		("shortcopy", 65535.),
		("halfcopy", 0.),
		("floatcopy", 0.),
		("byteidentity", 0.),
	] {
		let effect = insert(1, name);
		sample(&p, seq, name, steps);
		editor
			.execute(EditCommand::EffectSetEnabled {
				effect,
				enabled: false,
			})
			.unwrap();
		sample(&p, seq, "bypass", 0.);
		editor
			.execute(EditCommand::EffectRemove { host, effect })
			.unwrap();
	}
	insert(1, "bytecopy");
	capture(&p, seq, 255.);
	insert(2, "shortcopy");
	insert(3, "floatcopy");
	sample(&p, seq, "mixed", 255.);
	use quercus_engine_rs::node::{NodeKind, Project};
	let reopened = Project::from_xml_bytes(&p.to_xml_bytes().unwrap())
		.unwrap()
		.0
		.unwrap();
	let viewer = reopened
		.node_ids()
		.into_iter()
		.find(|n| reopened.node_kind(*n) == Some(NodeKind::Sequence))
		.unwrap();
	sample(&reopened, viewer, "reopened", 255.);
	capture(&reopened, viewer, 255.);

	editor
		.execute(EditCommand::EffectRemove { host, effect: ramp })
		.unwrap();
	let xml = super::geometry::with_proxy(&p);
	let proxied = Project::from_xml_bytes(xml.as_bytes()).unwrap().0.unwrap();
	let viewer = proxied
		.node_ids()
		.into_iter()
		.find(|n| proxied.node_kind(*n) == Some(NodeKind::Sequence))
		.unwrap();
	let config = quercus_engine_rs::state::Config::global();
	let mut original = None;
	for enabled in [false, true, false] {
		config.set_bool("UseProxyMedia", enabled).unwrap();
		revision.set(revision.get() + 1);
		if worker {
			assert!(render::manager_set_graph_snapshot(&proxied, revision.get()));
		} else {
			assert!(render::manager_set_inline_project(&proxied));
		}
		let renderops::RenderedFrame::Sdk(frame) = renderops::render_sequence_frame(
			&proxied,
			viewer,
			1,
			(1001, 24000),
			128,
			72,
			Some(PixelFormat::F32),
		)
		.unwrap();
		let values = frame.f32_samples();
		if enabled {
			for y in 0..72 {
				assert!(values[(y * 128 + 20) * 4] < 0.05 && values[(y * 128 + 108) * 4] > 0.95);
			}
			assert_ne!(original.as_ref(), Some(&values));
		} else if let Some(ref previous) = original {
			assert!(previous == &values);
		} else {
			original = Some(values);
		}
	}
}
