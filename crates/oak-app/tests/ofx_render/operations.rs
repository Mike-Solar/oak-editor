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
use oakapp::oakui::{effectchain, renderops};
use quercus_engine_rs::{
	codec::{DecoderSession, RetrieveParams},
	node::{NodeId, NodeKind, NodeValue, Project, redo, undo, undo_index},
	types::PixelFormat,
};

pub(super) fn media() -> String {
	use std::io::Write;
	let path =
		Path::new(&std::env::var_os("OAK_TEST_PROJECT").unwrap()).with_extension("moving.y4m");
	let mut file = std::fs::File::create(&path).unwrap();
	writeln!(file, "YUV4MPEG2 W640 H360 F24000:1001 Ip A1:1 C444").unwrap();
	for f in 0..16 {
		writeln!(file, "FRAME").unwrap();
		let mut y = vec![16; 640 * 360];
		y[80 * 640 + 100 + f * 8] = 235;
		file.write_all(&y).unwrap();
		file.write_all(&vec![128; 640 * 360 * 2]).unwrap();
	}
	path.to_str().unwrap().into()
}

pub(super) fn check(editor: &EditorSession, seq: NodeId, host: NodeId, worker: bool, mode: &str) {
	let tracker = mode.starts_with("tracker");
	let kind = if tracker { "tracker" } else { "paint" };
	let group = if tracker { "Tracker" } else { "Paint" };
	let id = format!("ofx:{kind}:org.quercus.test-plugin.{kind}");
	let p = editor.project();
	assert!(
		effectchain::addable_effects()
			.iter()
			.any(|e| e.type_id == id && e.group.as_deref() == Some(group))
	);
	let insert = || {
		editor
			.execute(EditCommand::EffectInsert {
				host,
				index: 0,
				type_id: id.clone(),
			})
			.unwrap()
	};
	insert();
	let find = || {
		p.effect_chain(host)
			.into_iter()
			.find(|&n| p.node_type_id(n).as_deref() == Some(&id))
			.unwrap()
	};
	let node = find();
	let handle = p.plugin_instance_handle(node).unwrap();
	let read = |key: &str| p.standard_value(node, key, -1).unwrap().f[0];
	let params = effectchain::params_from_sdk(&editor.parameters(node).unwrap(), &id);
	for key in ["startX", "endX", "seedFrame", "active"] {
		assert!(params.iter().any(|p| p.input_id == key));
	}
	let before = undo_index();
	let reject = std::env::var_os("OAK_TEST_OVERLAY_REJECT").unwrap();
	std::fs::write(&reject, "!").unwrap();
	assert_eq!(
		oakapp::oakui::ofx::try_sync_active_interact(Some(handle)),
		Err(1)
	);
	assert!(oakapp::oakui::ofx::active_interact().is_none());
	std::fs::remove_file(reject).unwrap();
	oakapp::oakui::ofx::sync_active_interact(Some(handle));
	let (target, ui, _) = oakapp::oakui::ofx::active_interact().unwrap();
	assert_eq!(handle, target);
	let t = 3. * 1001. / 24000.;
	ui.gain_focus(t);
	assert_eq!(ui.pen_down((124.5, 80.5), t), 0);
	assert_eq!(ui.pen_motion((160.5, 80.5), true, t), 0);
	assert_eq!(ui.pen_up((180.5, 80.5), t), 0);
	assert_eq!(undo_index(), before + 1);
	assert_eq!(read("active"), 1.);
	assert!(
		(read("seedFrame") - 3.).abs() < 1e-6,
		"seed {}",
		read("seedFrame")
	);
	assert_eq!(read("startX"), 124.5);
	assert_eq!(read("startY"), 279.5);
	assert_eq!(read("endX"), 180.5);
	assert!(undo());
	assert_eq!(read("active"), 0.);
	assert!(redo());
	assert_eq!(read("active"), 1.);
	oakapp::oakui::ofx::sync_active_interact(None);
	assert!(oakapp::oakui::ofx::active_interact().is_none());
	assert_ne!(ui.pen_down((1., 1.), t), 0);
	drop(ui);
	insert();
	let second = find();
	assert_ne!(second, node);
	assert_eq!(p.standard_value(second, "active", -1).unwrap().f[0], 0.);
	editor
		.execute(EditCommand::EffectRemove {
			host,
			effect: second,
		})
		.unwrap();
	assert_eq!(read("active"), 1.);
	let bind = |p: &Project, revision| {
		if worker {
			assert!(render::manager_set_graph_snapshot(p, revision))
		} else {
			assert!(render::manager_set_inline_project(p))
		}
	};
	let check = |project: &Project, viewer: NodeId, f: i64, active: bool| {
		let renderops::RenderedFrame::Sdk(frame) = renderops::render_sequence_frame(
			project,
			viewer,
			f,
			(1001, 24000),
			640,
			360,
			Some(PixelFormat::F32),
		)
		.unwrap();
		let samples = frame.f32_samples();
		let px = |x: usize| &samples[(80 * 640 + x) * 4..(80 * 640 + x) * 4 + 3];
		let moving = (124 + 8 * f) as usize;
		if tracker {
			let want = if active { [0., 1., 0.] } else { [1., 1., 1.] };
			assert!(
				px(moving)
					.iter()
					.zip(want)
					.all(|(a, b)| (a - b).abs() < 0.04),
				"{mode} frame {f} {:?}",
				px(moving)
			);
		} else {
			for x in [124, 150, 180] {
				if active {
					assert_eq!(px(x), [1., 0., 0.]);
				} else {
					assert!((px(x)[0] - px(x)[1]).abs() < 0.02);
				}
			}
			assert!(px(181)[0] < 0.02);
		}
	};
	bind(&p, 1);
	for f in [0, 8, 3, 9, 1, 0] {
		check(&p, seq, f, true);
	}
	let write = |key: &str, v| {
		editor
			.execute(EditCommand::SetNodeStandardValue {
				node,
				input_id: key.into(),
				element: -1,
				value: NodeValue::float(v),
			})
			.unwrap()
	};
	if !tracker {
		write("endX", 130.5);
		assert_eq!(read("endX"), 130.5);
		assert!(undo());
		assert_eq!(read("endX"), 180.5);
	}
	write("active", 0.);
	bind(&p, 2);
	check(&p, seq, 2, false);
	assert!(undo());
	assert_eq!(read("active"), 1.);
	let reopened = Project::from_xml_bytes(&p.to_xml_bytes().unwrap())
		.unwrap()
		.0
		.unwrap();
	let viewer = reopened
		.node_ids()
		.into_iter()
		.find(|n| reopened.node_kind(*n) == Some(NodeKind::Sequence))
		.unwrap();
	bind(&reopened, 3);
	check(&reopened, viewer, 5, true);
	check(&reopened, viewer, 0, true);
	let path =
		Path::new(&std::env::var_os("OAK_TEST_PROJECT").unwrap()).with_extension("operation.mp4");
	let file = path.to_str().unwrap();
	use quercus_engine_rs::codec::{Codec, Format};
	let params = task::EncodingParams {
		format: Format::MPEG4Video as i32,
		video_enabled: true,
		video_codec: Codec::H264 as i32,
		video_width: 640,
		video_height: 360,
		video_time_base_num: 1001,
		video_time_base_den: 24000,
		export_length_num: 1001,
		export_length_den: 2400,
		..Default::default()
	};
	let job = task::export(&reopened, viewer, file, &params).unwrap();
	assert!(job.wait(), "{}", job.error());
	drop(job);
	// H.264 4:2:0 shares chroma across pixels. Check the exact one-pixel
	// geometry and color on a lossless export, then motion and contrast on MP4.
	let pattern = path.with_extension("frames_[##].png");
	let png = task::EncodingParams {
		format: Format::PNG as i32,
		video_codec: Codec::PNG as i32,
		..params
	};
	let job = task::export(&reopened, viewer, pattern.to_str().unwrap(), &png).unwrap();
	assert!(job.wait(), "{}", job.error());
	drop(job);
	let decoder = DecoderSession::open(None, file, 0).unwrap();
	for f in 0..10 {
		let mut frame = decoder
			.retrieve_video_frame(
				&RetrieveParams::new()
					.stream(file, 0)
					.time(Rational::new(f * 1001, 24000))
					.mode(true),
			)
			.unwrap();
		let moving = 124 + 8 * f as u32;
		let img = image::open(path.with_extension(format!("frames_{f:02}.png"))).unwrap();
		let out = img.as_rgba16().unwrap();
		assert_eq!(out.dimensions(), (640, 360));
		for y in 79..=81 {
			for x in 120..=200 {
				let expected = if y == 80 && !tracker && (124..=180).contains(&x) {
					[65535, 0, 0]
				} else if y == 80 && x == moving {
					if tracker { [0, 65535, 0] } else { [65535; 3] }
				} else {
					[0; 3]
				};
				let pixel = out.get_pixel(x, y).0;
				assert!(
					pixel.iter().zip(expected).all(|(a, b)| a.abs_diff(b) <= 2),
					"{mode} PNG frame {f} ({x}, {y}) {pixel:?} expected {expected:?}"
				);
			}
		}
		let stride = frame.linesize_bytes() as usize;
		let step = frame.channel_count() as usize * 4;
		let buf = frame.data().unwrap();
		let signal = |x: u32, y: usize, channel: usize| {
			let i = y * stride + x as usize * step + channel * 4;
			f32::from_ne_bytes(buf[i..i + 4].try_into().unwrap())
		};
		let x = if tracker { moving } else { 150 };
		let red = signal(x, 80, 0);
		let green = signal(x, 80, 1);
		// The untouched source also moves, but its marker is white.
		if tracker {
			assert!(
				red < 0.9,
				"{mode} MP4 frame {f} unmarked source ({red}, {green})"
			);
		}
		let value = if tracker { green } else { red };
		let background = if tracker {
			signal(x - 8, 80, 1).max(signal(x + 8, 80, 1))
		} else {
			signal(x, 76, 0).max(signal(x, 84, 0))
		};
		assert!(
			value > background + if tracker { 0.35 } else { 0.12 },
			"{mode} MP4 frame {f} signal {value} background {background}"
		);
	}
	bind(&p, 4);
	let pending =
		renderops::submit_video_frame(&p, seq, 7, (1001, 24000), 640, 360, Some(PixelFormat::F32))
			.unwrap();
	pending.cancel();
	let _ = pending.wait();
	check(&p, seq, 7, true);
	let trace =
		std::fs::read_to_string(std::env::var_os("OAK_TEST_PLUGIN_INTERACT_MARKER").unwrap())
			.unwrap();
	let down = trace.find("operation 124.5 279.5 3").unwrap();
	let end = trace[down..].find("operation 180.5 279.5 3").unwrap();
	assert!(trace[down + end..].contains(&format!("{kind} OfxImageEffectActionRender")));
}
