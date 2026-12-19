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
pub(super) fn media(mode: &str) -> String {
	use std::io::Write;
	let path =
		Path::new(&std::env::var_os("OAK_TEST_PROJECT").unwrap()).with_extension("field.y4m");
	let mut file = std::fs::File::create(&path).unwrap();
	let order = mode.chars().nth(7).unwrap();
	writeln!(file, "YUV4MPEG2 W640 H360 F24000:1001 I{order} A1:1 C444").unwrap();
	for f in 0..16 {
		writeln!(file, "FRAME").unwrap();
		for y in 0..360 {
			let value = if (f + y) % 2 == 0 { 235 } else { 16 };
			file.write_all(&[value; 640]).unwrap();
		}
		file.write_all(&vec![128; 640 * 360 * 2]).unwrap();
	}
	path.to_str().unwrap().into()
}
pub(super) fn check(editor: &EditorSession, seq: NodeId, host: NodeId, worker: bool, mode: &str) {
	let p = editor.project();
	editor
		.execute(EditCommand::EffectInsert {
			host,
			index: 0,
			type_id: format!("{ID}.intent"),
		})
		.unwrap();
	if worker {
		assert!(render::manager_set_graph_snapshot(&p, 1));
	} else {
		assert!(render::manager_set_inline_project(&p));
	}
	let order = mode.as_bytes()[7];
	for (frame, draft, w) in [
		(0, true, 320),
		(1, true, 320),
		(1, false, 320),
		(0, false, 640),
		(1, true, 640),
	] {
		let h = w * 9 / 16;
		let task = if draft {
			renderops::submit_playback_video_frame(
				&p,
				seq,
				frame,
				(1001, 24000),
				w,
				h,
				Some(PixelFormat::F32),
				frame,
				1,
			)
		} else {
			renderops::submit_video_frame(
				&p,
				seq,
				frame,
				(1001, 24000),
				w,
				h,
				Some(PixelFormat::F32),
			)
		}
		.unwrap();
		assert!(task.wait(), "{}", task.error());
		let image = task.take_video().unwrap();
		let pixels = image.f32_samples();
		for y in 0..h {
			let at = (y * w * 4) as usize;
			let tag = pixels[at + (w as usize - 1) * 4 + 2];
			let expected = if order == b'p' {
				0.5
			} else if y % 2 == 0 {
				0.25
			} else {
				0.75
			};
			assert_eq!(
				[pixels[at], pixels[at + 1], tag],
				[1., if draft { 1. } else { 0. }, expected],
				"{mode} f={frame} y={y}"
			);
			if order != b'p' {
				let v = ((frame + y as i64) % 2) as f32;
				assert!(
					(pixels[at + 2] - v).abs() < 0.03,
					"{mode} f={frame} y={y} sample {}",
					pixels[at + 2]
				);
			}
		}
	}
	if order != b'p' {
		let odd = renderops::submit_video_frame(
			&p,
			seq,
			0,
			(1001, 24000),
			320,
			179,
			Some(PixelFormat::F32),
		)
		.unwrap();
		assert!(
			!odd.wait() && !odd.error().is_empty(),
			"odd height silently accepted"
		);
	}
	super::temporal::export_ids(&p, seq, mode, |_| {
		[
			5,
			match order {
				b't' => 17,
				b'b' => 23,
				_ => 9,
			},
			31,
		]
	});

	use quercus_engine_rs::codec::{DecoderSession, RetrieveParams};
	let path = Path::new(&std::env::var_os("OAK_TEST_PROJECT").unwrap())
		.with_extension(format!("{mode}.mp4"));
	let file = path.to_str().unwrap();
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
		assert_eq!(
			frame.params().unwrap().interlacing,
			match order {
				b't' => 1,
				b'b' => 2,
				_ => 0,
			}
		);
		if order != b'p' {
			let stride = frame.linesize_bytes() as usize;
			let buf = frame.data().unwrap();
			for y in 270..274 {
				let i = y * stride + 128;
				let val = f32::from_ne_bytes(buf[i..i + 4].try_into().unwrap());
				assert!(
					(val - ((f + y as i64) % 2) as f32).abs() < 0.1,
					"{mode} frame {f} row {y}: {val}"
				);
			}
		}
	}
}
