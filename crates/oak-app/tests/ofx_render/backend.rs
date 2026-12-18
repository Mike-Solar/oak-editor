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
pub(super) fn mode(s: &str) -> bool {
	s.starts_with("device") || s.starts_with("policy") || s.starts_with("cl-")
}
pub(super) fn check(editor: &EditorSession, seq: NodeId, host: NodeId, worker: bool, mode: &str) {
	let policy = ofx::backend_report(None).unwrap();
	eprintln!("OFX {mode}: {policy}");
	assert!(ofx::backend_report(Some(0)).is_none());
	if mode.starts_with("policy") {
		assert!(policy.contains("OpenCL buffers off"));
	}
	if mode == "cl-loader" {
		assert!(policy.contains("loader or required symbols unavailable"));
	}
	if mode == "cl-empty" {
		assert!(policy.contains("no usable GPU device"));
	}
	if mode.starts_with("cl-") {
		assert!(!policy.contains("OpenCL buffers off"));
	}
	let p = editor.project();
	let revision = std::cell::Cell::new(0);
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
	let sample = || {
		revision.set(revision.get() + 1);
		if worker {
			assert!(render::manager_set_graph_snapshot(&p, revision.get()));
		} else {
			assert!(render::manager_set_inline_project(&p));
		}
		let renderops::RenderedFrame::Sdk(frame) = renderops::render_sequence_frame(
			&p,
			seq,
			0,
			(1001, 24000),
			64,
			36,
			Some(PixelFormat::F32),
		)?;
		Ok::<_, String>(frame.f32_samples())
	};
	let device = mode
		.starts_with("device")
		.then(|| std::env::var("OAK_OFX_DEVICE").unwrap());
	let gl = device.as_deref() == Some("gl");
	let reference = if gl {
		[0.1, 0.2, 0.3, 1.].repeat(64 * 36)
	} else {
		insert(0, "ramp");
		sample().unwrap()
	};
	let run = |name: &str, expected: &str| {
		let effect = insert(if gl { 0 } else { 1 }, name);
		let handle = p.plugin_instance_handle(effect).unwrap();
		assert!(
			ofx::backend_report(Some(handle))
				.unwrap()
				.contains("unknown")
		);
		if name == "clcopy" && mode == "policy-worker" {
			revision.set(revision.get() + 1);
			assert!(render::manager_set_graph_snapshot(&p, revision.get()));
			let pending = renderops::submit_video_frame(
				&p,
				seq,
				3,
				(1001, 24000),
				96,
				54,
				Some(PixelFormat::F32),
			)
			.unwrap();
			pending.cancel();
			assert!(!pending.wait());
			drop(pending);
			render::manager_shutdown();
			assert!(render::manager_init(RenderBackend::Processes));
		}
		let actual = sample();
		if expected == "failure" {
			assert!(
				actual.as_ref().is_err_and(|err| !err.is_empty()),
				"GPU-only plugin succeeded without a device"
			);
		} else {
			let actual = actual.unwrap();
			assert_eq!(actual.len(), reference.len());
			assert!(
				actual
					.iter()
					.zip(&reference)
					.all(|(v, r)| (v - r).abs() < 0.0001),
				"{name} mismatch {:?}",
				&actual[..4]
			);
			if !worker {
				let report = ofx::backend_report(Some(handle)).unwrap();
				assert!(
					report.contains(expected),
					"{name}: {report}, expected {expected}"
				);
			}
		}
		editor
			.execute(EditCommand::EffectRemove { host, effect })
			.unwrap();
	};
	match device.as_deref() {
		Some("gl") => {
			run("gl", "OpenGL");
			let marker = std::env::var_os("OAK_TEST_PLUGIN_INTERACT_MARKER").unwrap();
			let report = std::fs::read_to_string(marker).unwrap();
			assert!(report.contains("GL_RENDERER=") && report.contains("GL_VERSION="));
		}
		Some("cuda") => run("cudacopy", "CUDA"),
		Some("opencl") => {
			assert!(policy.contains("OpenCL buffers available"));
			run("clonly", "OpenCL buffer");
			run("clfail", "OpenCL fallback");
			let marker = std::env::var_os("OAK_TEST_PLUGIN_INTERACT_MARKER").unwrap();
			assert!(
				std::fs::read_to_string(marker)
					.unwrap()
					.contains("rejected invalid OpenCL kernel")
			);
		}
		Some(d) => panic!("unsupported test device {d}"),
		None => {
			if !policy.contains("OpenCL buffers available") {
				run("clonly", "failure");
				run("clcopy", "CPU");
			}
			run("floatcopy", "CPU");
		}
	}
}
