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
	edit::Extrapolation as Mode,
	editor::KeyframeInterpolation,
	node::{NodeId, NodeKind, NodeValue, Project, redo, undo},
	types::PixelFormat,
};
pub(super) fn check(editor: &EditorSession, seq: NodeId, host: NodeId, worker: bool, mode: &str) {
	let p = editor.project();
	let id = format!("{ID}.animation");
	let node = editor
		.execute(EditCommand::EffectInsert {
			host,
			index: 0,
			type_id: id.clone(),
		})
		.unwrap()
		.primary
		.unwrap();
	let time = |f| Rational::new(f * 1001, 24000);
	for (i, key) in ["gain", "position", "tint"].into_iter().enumerate() {
		for (t, n) in [(5, 8), (8, 20)] {
			let v = n as f64 / 32.;
			let value = NodeValue {
				kind: [2, 6, 5][i],
				f: [if i == 0 { v } else { 0.25 }, v, v, 1.],
				..Default::default()
			};
			editor
				.execute(EditCommand::UpsertNodeKeyframe {
					node,
					input_id: key.into(),
					element: -1,
					time: time(t),
					value,
					interpolation: KeyframeInterpolation::Linear,
					bezier_in: (0., 0.),
					bezier_out: (0., 0.),
				})
				.unwrap();
		}
		let behavior = [Mode::Loop, Mode::PingPong, Mode::Relative][i];
		editor
			.execute(EditCommand::SetNodeExtrapolation {
				node,
				input_id: key.into(),
				element: -1,
				pre: behavior,
				post: behavior,
			})
			.unwrap();
	}
	let expected = |f: i64| {
		let i = f - 2;
		let ping = i.rem_euclid(6);
		[
			if i == 3 { 20 } else { 8 + i.rem_euclid(3) * 4 },
			8 + ping.min(6 - ping) * 4,
			8 + i * 4,
		]
	};
	let params = || effectchain::params_from_sdk(&editor.parameters(node).unwrap(), &id);
	assert!(!params().iter().any(|p| p.input_id == "debug"));
	editor
		.execute(EditCommand::PushNodeButton {
			node,
			input_id: "configure".into(),
		})
		.unwrap();
	let dynamic = || {
		let ps = params();
		let gain = ps.iter().find(|p| p.input_id == "gain").unwrap();
		assert_eq!(gain.display_name, "Dynamic gain");
		assert!(
			gain.properties
				.iter()
				.any(|(k, v)| k == "tooltip" && format!("{v:?}").contains("New limits"))
		);
		assert_eq!(gain.keyframes.len(), 2);
		let debug = ps.iter().find(|p| p.input_id == "debug").unwrap();
		assert!(debug.properties.iter().any(|(k, v)| k == "enabled"
			&& matches!(v, oakapp::oakui::engine::EffectValue::Boolean(false))));
		assert_eq!(
			effectchain::combo_options(ps.iter().find(|p| p.input_id == "mode").unwrap()),
			["One", "Two", "Three"]
		);
	};
	dynamic();
	assert!(undo());
	assert!(!params().iter().any(|p| p.input_id == "debug"));
	assert!(redo());
	dynamic();
	use oakapp::oakui::engine::EffectValue;
	effectchain::set_sdk_input_value_at_time(editor, node, "mode", time(3), EffectValue::Combo(2))
		.unwrap();
	assert_eq!(
		params()
			.into_iter()
			.find(|p| p.input_id == "mode")
			.unwrap()
			.value
			.to_double(),
		2.
	);
	let check = |p: &Project, viewer, node, f| {
		assert_eq!(
			p.value_at_time(node, "mode", -1, time(f + 3)).unwrap().num,
			2
		);
		let want = expected(f);
		let got = ["gain", "position", "tint"]
			.into_iter()
			.enumerate()
			.map(|(i, key)| {
				(p.value_at_time(node, key, -1, time(f + 3)).unwrap().f[i] * 32.).round() as i64
			})
			.collect::<Vec<_>>();
		assert_eq!(got, want, "evaluated {f}");
		let renderops::RenderedFrame::Sdk(frame) = renderops::render_sequence_frame(
			p,
			viewer,
			f,
			(1001, 24000),
			640,
			360,
			Some(PixelFormat::F32),
		)
		.unwrap();
		let samples = frame.f32_samples();
		let mut actual = [0; 3];
		for bit in 0..18 {
			let x = (2 * bit + 1) * 640 / 36;
			actual[bit / 6] |= i64::from(samples[x * 4] > 0.5) << (bit % 6);
		}
		assert_eq!(actual, want, "{mode} frame {f}");
	};
	let bind = |p: &Project, n| {
		if worker {
			assert!(render::manager_set_graph_snapshot(p, n))
		} else {
			assert!(render::manager_set_inline_project(p))
		}
	};
	bind(&p, 1);
	for f in [0, 4, 9, 6, 2, 1, 5, 7, 8, 3] {
		check(&p, seq, node, f);
	}
	let project = Project::from_xml_bytes(&p.to_xml_bytes().unwrap())
		.unwrap()
		.0
		.unwrap();
	let viewer = project
		.node_ids()
		.into_iter()
		.find(|&n| project.node_kind(n) == Some(NodeKind::Sequence))
		.unwrap();
	let selected = project
		.node_ids()
		.into_iter()
		.find(|&n| project.node_type_id(n).as_deref() == Some(&id))
		.unwrap();
	bind(&project, 2);
	check(&project, viewer, selected, 9);
	super::temporal::export_ids(&project, viewer, mode, expected);
}
