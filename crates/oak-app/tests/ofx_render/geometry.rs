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
	assert!(p.sequence_set_pixel_aspect(seq, 5, 4));
	for (revision, name) in ["grid", "native"].into_iter().enumerate() {
		let effect = editor
			.execute(EditCommand::EffectInsert {
				host,
				index: 0,
				type_id: format!("{ID}.{name}"),
			})
			.unwrap()
			.primary
			.unwrap();
		if name == "native" {
			let matte = p
				.import_footage(&super::mask::media("gridmask", false))
				.unwrap();
			editor
				.execute(EditCommand::Connect {
					from: matte,
					to: effect,
					input_id: "MatteA".into(),
				})
				.unwrap();
		}
		if worker {
			assert!(render::manager_set_graph_snapshot(
				&p,
				revision as u64 * 2 + 1
			));
		} else {
			assert!(render::manager_set_inline_project(&p));
		}
		let old = renderops::submit_playback_video_frame(
			&p,
			seq,
			1,
			(1001, 24000),
			640,
			360,
			Some(PixelFormat::F32),
			1,
			0,
		)
		.unwrap();
		old.cancel();
		for (generation, div) in [1, 2, 4, 2, 1].into_iter().enumerate() {
			let (w, h) = (640 / div, 360 / div);
			let ticket = renderops::submit_playback_video_frame(
				&p,
				seq,
				2,
				(1001, 24000),
				w,
				h,
				Some(PixelFormat::F32),
				2,
				generation as u64 + 1,
			)
			.unwrap();
			assert!(ticket.wait(), "{name} /{div}: {}", ticket.error());
			let frame = ticket.take_video().unwrap();
			let pixels = frame.f32_samples();
			assert_eq!(pixels.len(), (w * h * 4) as usize);
			for (i, pixel) in pixels.chunks_exact(4).enumerate() {
				let (x, y) = (i as i32 % w, i as i32 / w);
				let v = ((x * 8 / w + y * 6 / h) % 2) as f32;
				assert!(
					pixel
						.iter()
						.zip([v, v, v, 1.])
						.all(|(a, b)| (a - b).abs() < 1e-5),
					"{name} /{div} at {x},{y} got {pixel:?}"
				);
			}
		}
		let _ = old.wait();
		use oakapp::widgets::viewer::{PictureRect, ViewerZoom};
		for (i, zoom) in [ViewerZoom::Fit, ViewerZoom::Level(4)]
			.into_iter()
			.enumerate()
		{
			let rect = PictureRect::new((400., 180.), (800., 360.), zoom, (0., 0.)).unwrap();
			let viewport =
				oakapp::oakui::ofx::InteractViewport::displayed(rect, (800., 360.), 1.).unwrap();
			assert_eq!(viewport.render_scale, (1., 1.));
			super::temporal::export_ids(&p, seq, &format!("{name}-{i}"), |_| {
				let mut bits = [0; 3];
				for bit in 0..18 {
					let x = (2 * bit + 1) * 640 / 36;
					bits[bit / 6] |= (((x / 80 + 1) % 2) as i64) << (bit % 6);
				}
				bits
			});
		}
		if name == "grid" {
			use quercus_engine_rs::node::{NodeKind, Project};
			let xml = with_proxy(&p);
			let reopened = Project::from_xml_bytes(xml.as_bytes()).unwrap().0.unwrap();
			let viewer = reopened
				.node_ids()
				.into_iter()
				.find(|n| reopened.node_kind(*n) == Some(NodeKind::Sequence))
				.unwrap();
			if worker {
				assert!(render::manager_set_graph_snapshot(&reopened, 2));
			} else {
				assert!(render::manager_set_inline_project(&reopened));
			}
			let renderops::RenderedFrame::Sdk(frame) = renderops::render_sequence_frame(
				&reopened,
				viewer,
				8,
				(1001, 24000),
				160,
				90,
				Some(PixelFormat::F32),
			)
			.unwrap();
			for (i, pixel) in frame.f32_samples().chunks_exact(4).enumerate() {
				let v = ((i % 160 / 20 + i / 160 / 15) % 2) as f32;
				assert!((pixel[0] - v).abs() < 1e-5);
			}
		}
		editor
			.execute(EditCommand::EffectRemove { host, effect })
			.unwrap();
	}
}

pub(super) fn with_proxy(p: &quercus_engine_rs::node::Project) -> String {
	use std::io::Write;
	let proxy =
		Path::new(&std::env::var_os("OAK_TEST_PROJECT").unwrap()).with_extension("grid.y4m");
	let mut file = std::fs::File::create(&proxy).unwrap();
	writeln!(file, "YUV4MPEG2 W160 H90 F25:1 Ip A1:1 C420jpeg").unwrap();
	for _ in 0..32 {
		writeln!(file, "FRAME").unwrap();
		for _ in 0..90 {
			file.write_all(&[16; 80]).unwrap();
			file.write_all(&[235; 80]).unwrap();
		}
		file.write_all(&[128; 160 * 45]).unwrap();
	}
	drop(file);
	let xml = String::from_utf8(p.to_xml_bytes().unwrap()).unwrap();
	let xml = xml.replacen(
		"</filename>",
		&format!(
			r#"</filename><proxy enabled="1" state="ready" stream="0" preset="1">{}</proxy>"#,
			proxy.display()
		),
		1,
	);
	xml
}
