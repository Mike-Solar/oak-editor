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
use quercus_engine_rs::{
	codec::{Codec, Format},
	node::NodeId,
	types::PixelFormat,
};
pub(super) fn check(
	editor: &EditorSession,
	seq: NodeId,
	host: NodeId,
	footage: NodeId,
	worker: bool,
) {
	let p = editor.project();
	editor
		.execute(EditCommand::EffectInsert {
			host,
			index: 0,
			type_id: format!("{ID}.ordered"),
		})
		.unwrap();
	assert!(render::manager_set_inline_project(&p));
	let trace = std::env::var("OAK_TEST_PLUGIN_INTERACT_MARKER").unwrap();
	let flag = std::env::var("OAK_TEST_REFUSE").unwrap();
	let read = || std::fs::read_to_string(&trace).unwrap_or_default();
	let reset = || std::fs::write(&trace, "").unwrap();
	let preview = |f| {
		renderops::render_sequence_frame(&p, seq, f, (1001, 24000), 64, 36, Some(PixelFormat::F32))
	};
	reset();
	let result = preview(3);
	assert!(result.is_ok(), "{:?} {}", result.err(), read());
	assert_eq!(read(), "B 3 6\nF 3 1\nF 4 1\nF 5 1\nF 6 1\nE\n");
	if worker {
		render::manager_shutdown();
		assert!(render::manager_init(RenderBackend::Processes));
	}
	reset();
	preview(0).unwrap();
	assert_eq!(read(), "B 3 3\nF 3 1\nE\n");
	// The tail is independent. Its parallel tickets can finish before an
	// earlier ordered frame fails or receives cancellation.
	let next = editor
		.execute(EditCommand::PlaceFootageClip {
			footage,
			kind: TrackKind::Video,
			track_index: 0,
			in_ts: 10,
			out_ts: 20,
			media_in_ts: 4,
		})
		.unwrap()
		.primary
		.unwrap();
	if worker {
		assert!(render::manager_set_graph_snapshot(&p, 1));
	} else {
		assert!(render::manager_set_inline_project(&p));
	}
	let mut params = task::EncodingParams {
		format: Format::MPEG4Video as i32,
		video_enabled: true,
		video_codec: Codec::H264 as i32,
		video_width: 640,
		video_height: 360,
		video_time_base_num: 1001,
		video_time_base_den: 24000,
		export_length_num: 1001,
		export_length_den: 1200,
		has_custom_range: true,
		custom_range_in_num: 1001,
		custom_range_in_den: 24000,
		custom_range_out_num: 8008,
		custom_range_out_den: 24000,
		..Default::default()
	};
	for mode in ["f", "ok", "c", "retry"] {
		reset();
		let mixed = mode != "ok";
		params.custom_range_out_num = if mixed { 18018 } else { 8008 };
		std::fs::write(&flag, mode).unwrap();
		let path = Path::new(&trace).with_extension(format!("{mode}.mp4"));
		let job = task::export(&p, seq, path.to_str().unwrap(), &params).unwrap();
		if mode == "c" {
			let deadline = std::time::Instant::now() + std::time::Duration::from_secs(5);
			while !read().contains("F 4") {
				assert!(std::time::Instant::now() < deadline, "{}", read());
				std::thread::sleep(std::time::Duration::from_millis(5));
			}
			job.cancel();
		}
		let success = job.wait();
		let error = job.error();
		drop(job);
		let log = read();
		assert_eq!(
			success,
			matches!(mode, "ok" | "retry"),
			"{mode} {} {log}",
			error
		);
		assert!(
			log.starts_with(if mixed {
				"B 4 12\nF 4 1\n"
			} else {
				"B 4 10\nF 4 1\n"
			}) && log.ends_with("E\n"),
			"{log}"
		);
		if success {
			super::temporal::check_ids(path.to_str().unwrap(), 0..if mixed { 9 } else { 7 }, |f| {
				[f + 4; 3]
			});
		}
		assert_eq!(log.matches("E\n").count(), 1);
		assert_eq!(
			log.matches("F ").count(),
			match mode {
				"f" => 3,
				"c" => 1,
				"retry" => 9,
				_ => 7,
			}
		);
	}
	reset();
	editor
		.execute(EditCommand::AddTransitionAtSeam {
			previous: host,
			next,
			half: Rational::new(2 * 1001, 24000),
		})
		.unwrap();
	preview(10).unwrap();
	let log = read();
	assert!(
		log.starts_with("B 3 13\n") && log.ends_with("F 13 1\nE\n"),
		"crossfade {log}"
	);
}
