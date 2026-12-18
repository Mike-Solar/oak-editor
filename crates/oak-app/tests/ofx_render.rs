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

//! An isolated process per backend keeps OFX discovery and worker settings
//! out of the editor's global test state.
use quercus_engine_rs::{
	edit::EditCommand,
	editor::{EditorSession, TrackKind},
	ofx,
	preview_video::{FrameOrigin, VideoPixelFormat},
	render::{self, RenderBackend},
	task,
	types::Rational,
};
use std::{path::Path, process::Command};

const ID: &str = "org.oak.test-plugin";

#[test]
fn oak_ofx_render() {
	if let Ok(mode) = std::env::var("OAK_OFX_TEST_CHILD") {
		run(&mode);
		return;
	}
	let root = std::env::temp_dir().join(format!(
		"oak-render-ofx-{}-{}",
		std::process::id(),
		std::time::SystemTime::now()
			.duration_since(std::time::UNIX_EPOCH)
			.unwrap()
			.as_nanos()
	));
	std::fs::create_dir(&root).unwrap();
	let (platform, lib, name) = if cfg!(target_os = "macos") {
		("MacOS", "oak_test_plugin.dylib", "plugin")
	} else if cfg!(windows) {
		("Win64", "oak_test_plugin.so", "plugin.dll")
	} else if cfg!(target_arch = "aarch64") {
		("Linux-aarch64", "oak_test_plugin.so", "plugin")
	} else {
		("Linux-x86-64", "oak_test_plugin.so", "plugin")
	};
	let dir = root.join("oak.ofx.bundle/Contents").join(platform);
	std::fs::create_dir_all(&dir).unwrap();
	std::fs::copy(Path::new(env!("OUT_DIR")).join(lib), dir.join(name)).unwrap();
	let empty = root.join("empty");
	std::fs::create_dir(&empty).unwrap();
	for mode in ["empty", "inline", "worker", "missing"] {
		let worker = if mode == "missing" {
			root.join("missing-worker")
		} else {
			env!("CARGO_BIN_EXE_quercus-worker").into()
		};
		let result = Command::new(std::env::current_exe().unwrap())
			.args(["--exact", "oak_ofx_render", "--nocapture"])
			.env("OAK_OFX_TEST_CHILD", mode)
			.env("QUERCUS_WORKER_BIN", worker)
			.env(
				"OFX_PLUGIN_PATH",
				if mode == "empty" { &empty } else { &root },
			)
			.status()
			.unwrap();
		assert!(result.success(), "{mode} render failed");
	}
	std::fs::remove_dir_all(root).unwrap();
}

fn run(mode: &str) {
	if mode == "empty" {
		assert!(ofx::scan_path(&std::env::var("OFX_PLUGIN_PATH").unwrap()));
		assert_eq!(ofx::plugin_count(), 0);
		assert_eq!(ofx::register_plugin_nodes(), 0);
		ofx::install_render_executor();
		let session = EditorSession::new().unwrap();
		session.create_sequence("No plugins").unwrap();
		session.close();
		drop(session);
		ofx::shutdown();
		return;
	}

	if mode == "missing" {
		assert!(!render::manager_init(RenderBackend::Processes));
		assert!(render::manager_init(RenderBackend::Pipeline));
		render::manager_shutdown();
		return;
	}
	assert!(ofx::scan_path(&std::env::var("OFX_PLUGIN_PATH").unwrap()));
	assert!(ofx::plugins().iter().any(|p| p.identifier == ID));
	ofx::register_plugin_nodes();
	ofx::install_render_executor();
	let worker = mode == "worker";
	assert!(render::manager_init(if worker {
		RenderBackend::Processes
	} else {
		RenderBackend::Threads
	}));
	let editor = EditorSession::new().unwrap();
	let sequence = editor.create_sequence("Smoke").unwrap();
	let project = editor.project();
	let footage = project
		.import_footage(concat!(env!("CARGO_MANIFEST_DIR"), "/tests/demo.mp4"))
		.unwrap();
	let host = editor
		.execute(EditCommand::PlaceFootageClip {
			footage,
			kind: TrackKind::Video,
			track_index: 0,
			in_ts: 0,
			out_ts: 10,
			media_in_ts: 0,
		})
		.unwrap()
		.primary
		.unwrap();
	editor
		.execute(EditCommand::EffectInsert {
			host,
			index: usize::MAX,
			type_id: ID.into(),
		})
		.unwrap();
	if worker {
		assert!(render::manager_set_graph_snapshot(&project, 1));
	} else {
		assert!(render::manager_set_inline_project(&project));
	}
	{
		let task = task::render_video(
			&project,
			sequence,
			Rational::new(0, 1),
			(64, 36),
			VideoPixelFormat::F32Rgba,
		)
		.unwrap();
		assert!(task.wait(), "{}", task.error());
		let frame = task.take_video().unwrap();
		assert_eq!(
			frame.info().origin,
			if worker {
				FrameOrigin::SharedMemory
			} else {
				FrameOrigin::Cpu
			}
		);
		let samples = frame.f32_samples();
		assert_eq!(samples.len(), 64 * 36 * 4);
		let center = &samples[(18 * 64 + 32) * 4..][..4];
		for (v, want) in center.iter().zip([0.5, 0.5, 0.5, 1.]) {
			assert!((v - want).abs() < 1e-4, "center {center:?}");
		}
	}
	render::manager_shutdown();
	drop(project);
	editor.close();
	drop(editor);
	ofx::shutdown();
}
