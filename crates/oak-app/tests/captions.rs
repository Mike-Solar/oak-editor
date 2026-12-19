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

//! OakTestH is an original one-glyph font with a rectangular H outline.
//! Both subprocesses inherit its directory to avoid platform font selection.
use oakapp::oakui::renderops::{RenderedFrame, render_sequence_frame};
use quercus_engine_rs::{
	captions::{Cue, Track},
	codec::{Codec, Format},
	editor::EditorSession,
	render::{self, RenderBackend},
	task,
	types::PixelFormat,
};

#[test]
fn simultaneous_captions() {
	let Ok(mode) = std::env::var("OAK_CAPTION_TEST") else {
		for mode in ["inline", "worker"] {
			assert!(
				std::process::Command::new(std::env::current_exe().unwrap())
					.args(["--exact", "simultaneous_captions", "--nocapture"])
					.env("OAK_CAPTION_TEST", mode)
					.env(
						"QUERCUS_FONT_DIR",
						concat!(env!("CARGO_MANIFEST_DIR"), "/tests/caption-font")
					)
					.env("QUERCUS_WORKER_BIN", env!("CARGO_BIN_EXE_quercus-worker"))
					.status()
					.unwrap()
					.success(),
				"{mode}"
			);
		}
		return;
	};
	let worker = mode == "worker";
	assert!(render::manager_init(if worker {
		RenderBackend::Processes
	} else {
		RenderBackend::Threads
	}));
	let session = EditorSession::new().unwrap();
	let seq = session.create_sequence("Captions").unwrap();
	let p = session.project();
	assert!(p.sequence_set_video_params(seq, 320, 180, 24000, 1001));
	assert!(p.set_working_color_space("srgb_legacy"));
	assert!(p.set_output_color_spec("srgb", "srgb"));
	assert!(render::font_families().iter().any(|f| f == "Oak Test H"));
	let before = session.captions(seq).unwrap();
	let mut doc = before.clone();
	for (i, anchor) in [7, 1, 0].into_iter().enumerate() {
		let mut t = Track::new(format!("S{i}"), "en");
		t.style.font = "Oak Test H".into();
		t.style.size = 0.15;
		t.style.rgba = [0, 0, 0, 255];
		t.style.rgba[i] = 255;
		t.layout.anchor = anchor;
		t.cues.push(Cue::new(1, 3, "HH"));
		doc.tracks.push(t);
	}
	let bind = |revision| {
		assert!(if worker {
			render::manager_set_graph_snapshot(&p, revision)
		} else {
			render::manager_set_inline_project(&p)
		})
	};
	let frame = |tick, w, h| {
		let RenderedFrame::Sdk(frame) =
			render_sequence_frame(&p, seq, tick, (1001, 24000), w, h, Some(PixelFormat::F32))
				.unwrap();
		frame.f32_samples().to_vec()
	};
	session.replace_captions(seq, &before, &doc).unwrap();
	bind(1);
	let base = frame(1, 320, 180);
	let peak = |buf: &[f32], ch: usize, x: usize, y: usize| {
		buf.chunks_exact(4)
			.enumerate()
			.filter(|(i, _)| (i % 320).abs_diff(x) < 27 && (i / 320).abs_diff(y) < 22)
			.map(|(_, p)| p[ch])
			.fold(0f32, f32::max)
	};
	for (i, x, y) in [(0, 160, 155), (1, 160, 25), (2, 34, 25)] {
		let [a, b, w, h] = session.caption_bounds(seq, i, 1).unwrap();
		assert!(
			(a..=a + w).contains(&(x as f64 / 320.)) && (b..=b + h).contains(&(y as f64 / 180.)),
			"{a} {b} {w} {h}"
		);
		assert!(session.caption_bounds(seq, i, 3).is_none());
		assert!(peak(&base, i, x, y) > 0.95, "{mode}: missing {i}");
	}
	for tick in [2, 0, 3, 1] {
		let f = frame(tick, 320, 180);
		if tick == 1 || tick == 2 {
			assert_eq!(f, base)
		} else {
			assert!(f.chunks_exact(4).all(|p| p[..3] == [0.; 3]))
		}
	}
	assert!(frame(1, 160, 90).chunks_exact(4).any(|p| p[1] > 0.9));
	let dir = std::env::temp_dir().join(format!("oak-captions-{}", std::process::id()));
	std::fs::create_dir(&dir).unwrap();
	let params = task::EncodingParams {
		format: Format::PNG as i32,
		video_codec: Codec::PNG as i32,
		video_enabled: true,
		video_width: 320,
		video_height: 180,
		video_time_base_num: 1001,
		video_time_base_den: 24000,
		export_length_num: 1001,
		export_length_den: 8000,
		..Default::default()
	};
	let verify = |name: &str, expected: &[f32]| {
		let job = task::export(
			&p,
			seq,
			dir.join(format!("{name}_[##].png")).to_str().unwrap(),
			&params,
		)
		.unwrap();
		assert!(job.wait(), "{}", job.error());
		drop(job);
		let img = image::open(dir.join(format!("{name}_01.png")))
			.unwrap()
			.into_rgba16();
		let mut hits = [0; 3];
		for (px, src) in img.pixels().zip(expected.chunks_exact(4)) {
			assert!((px.0[3] as f32 / 65535. - src[3]).abs() < 0.001);
			for ch in 0..3 {
				if src[ch] > 0.999
					&& src[(ch + 1) % 3] < 0.001
					&& src[(ch + 2) % 3] < 0.001
					&& src[3] > 0.99
				{
					assert!(
						px.0[ch] > 64000 && px.0[(ch + 1) % 3] < 2000 && px.0[(ch + 2) % 3] < 2000,
						"{name} {:?}",
						px.0
					);
					hits[ch] += 1;
				}
			}
		}
		assert!(hits.iter().all(|&n| n > 20), "{hits:?}");
	};
	verify("test", &base);

	let mut moved = doc.clone();
	moved.tracks[1].layout.x = 0.25;
	session.replace_captions(seq, &doc, &moved).unwrap();
	bind(2);
	let f = frame(1, 320, 180);
	assert_eq!(peak(&f, 1, 160, 25), 0.);
	assert!(peak(&f, 1, 240, 25) > 0.95);
	for (a, b) in base.chunks_exact(4).zip(f.chunks_exact(4)) {
		assert_eq!((a[0], a[2]), (b[0], b[2]));
	}
	let mut overlap = moved.clone();
	overlap.tracks[2].layout.anchor = 7;
	session.replace_captions(seq, &moved, &overlap).unwrap();
	bind(3);
	assert!(peak(&frame(1, 320, 180), 2, 160, 155) > 0.95);
	let mut flip = overlap.clone();
	flip.tracks.reverse();
	session.replace_captions(seq, &overlap, &flip).unwrap();
	bind(4);
	assert!(peak(&frame(1, 320, 180), 0, 160, 155) > 0.95);
	let mut mute = flip.clone();
	mute.tracks[2].visible = false;
	session.replace_captions(seq, &flip, &mute).unwrap();
	bind(5);
	assert_eq!(peak(&frame(1, 320, 180), 0, 160, 155), 0.);
	let mut safe = doc.clone();
	safe.tracks.truncate(1);
	let t = &mut safe.tracks[0];
	t.style.rgba[3] = 128;
	t.layout.margin_x = 0.2;
	t.layout.width = 1.;
	t.cues[0].text = "HHHHHHHHHHHHHHH".into();
	session.replace_captions(seq, &mute, &safe).unwrap();
	bind(51);
	let wrapped = frame(1, 320, 180);
	let mut peak_alpha = 0f32;
	for (i, px) in wrapped.chunks_exact(4).enumerate() {
		if px[3] > 0. {
			assert!((64..256).contains(&(i % 320)));
		}
		peak_alpha = peak_alpha.max(px[3]);
	}
	assert!((peak_alpha - 128. / 255.).abs() < 0.001);
	session.replace_captions(seq, &safe, &doc).unwrap();
	let footage = p
		.import_footage(concat!(env!("CARGO_MANIFEST_DIR"), "/tests/demo.mp4"))
		.unwrap();
	session
		.execute(quercus_engine_rs::edit::EditCommand::PlaceFootageClip {
			footage,
			kind: quercus_engine_rs::editor::TrackKind::Video,
			track_index: 0,
			in_ts: 0,
			out_ts: 3,
			media_in_ts: 0,
		})
		.unwrap();
	bind(6);
	let picture = frame(1, 320, 180);
	assert!(
		picture
			.chunks_exact(4)
			.any(|px| px[0] > 0.1 && px[1] > 0.1 && px[2] > 0.1)
	);
	verify("picture", &picture);
	std::fs::remove_dir_all(dir).unwrap();
	let mut changed = doc.clone();
	changed.tracks[0].cues[0].text = "H".into();
	session.replace_captions(seq, &doc, &changed).unwrap();
	bind(7);
	assert_ne!(frame(1, 320, 180), picture);
	let count = |pixels: &[f32]| {
		pixels
			.chunks_exact(4)
			.filter(|px| px[0] > 0.99 && px[1] < 0.01 && px[2] < 0.01)
			.count()
	};
	let normal = count(&frame(1, 320, 180));
	assert!(p.sequence_set_pixel_aspect(seq, 2, 1));
	bind(8);
	let narrow = count(&frame(1, 320, 180));
	assert!(narrow > 0 && narrow < normal, "{narrow} vs {normal}");
	assert!(p.sequence_set_video_params(seq, 180, 320, 24000, 1001));
	assert!(p.sequence_set_pixel_aspect(seq, 1, 1));
	bind(9);
	let portrait = frame(1, 180, 320);
	assert!(count(&portrait[180 * 240 * 4..]) > 50);
	changed.tracks[0].style.size = 1e-60;
	let last = session.captions(seq).unwrap();
	session.replace_captions(seq, &last, &changed).unwrap();
	bind(10);
	frame(1, 180, 320);
	render::manager_shutdown();
}
