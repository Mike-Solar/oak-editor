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
	editor::KeyframeInterpolation,
	node::{NodeId, NodeValue},
	types::PixelFormat,
};

pub(super) fn check(editor: &EditorSession, seq: NodeId, host: NodeId, worker: bool) {
	let p = editor.project();
	let reference = (!worker).then(|| {
		assert!(render::manager_set_inline_project(&p));
		(0..10)
			.map(|f| {
				let renderops::RenderedFrame::Sdk(frame) = renderops::render_sequence_frame(
					&p,
					seq,
					f,
					(1001, 24000),
					64,
					36,
					Some(PixelFormat::F32),
				)
				.unwrap();
				frame
					.f32_samples()
					.chunks_exact(4)
					.map(|p| p[0] as f64)
					.sum::<f64>() as f32
					/ (64. * 36.)
			})
			.collect::<Vec<_>>()
	});
	for (index, kind) in ["code", "temporal"].into_iter().enumerate() {
		editor
			.execute(EditCommand::EffectInsert {
				host,
				index,
				type_id: format!("{ID}.{kind}"),
			})
			.unwrap();
	}
	let code = p
		.effect_chain(host)
		.into_iter()
		.find(|&n| p.node_type_id(n).unwrap_or_default().ends_with(".code"))
		.unwrap();
	let key = |frame: i64, value| {
		editor
			.execute(EditCommand::UpsertNodeKeyframe {
				node: code,
				input_id: "gain".into(),
				element: -1,
				time: Rational::new(frame * 1001, 24000),
				value: NodeValue::float(value),
				interpolation: KeyframeInterpolation::Linear,
				bezier_in: (0., 0.),
				bezier_out: (0., 0.),
			})
			.unwrap()
	};
	key(6, 0.);
	key(7, 0.125);
	key(8, 0.);
	let snapshot = |revision| {
		if worker {
			assert!(render::manager_set_graph_snapshot(&p, revision))
		} else {
			assert!(render::manager_set_inline_project(&p))
		}
	};
	snapshot(1);
	let read = |f: i64| {
		let renderops::RenderedFrame::Sdk(frame) = renderops::render_sequence_frame(
			&p,
			seq,
			f,
			(1001, 24000),
			64,
			36,
			Some(PixelFormat::F32),
		)
		.unwrap();
		let rgba = frame.f32_samples();
		let center = (18 * 64 + 32) * 4;
		<[f32; 4]>::try_from(&rgba[center..center + 4]).unwrap()
	};
	for gain in [0.125, 0.375] {
		if gain > 0.2 {
			key(7, gain as f64);
			snapshot(2);
		}
		for (index, f) in order().enumerate() {
			let submit = |at| {
				renderops::submit_playback_video_frame(
					&p,
					seq,
					at,
					(1001, 24000),
					64,
					36,
					Some(PixelFormat::F32),
					f,
					if gain > 0.2 { 2 } else { 1 },
				)
				.unwrap()
			};
			let got = if index < 10 {
				read(f)
			} else {
				if index == 20 {
					let stale = submit(0);
					stale.cancel();
					let _ = stale.wait();
				}
				let task = submit(f);
				assert!(task.wait(), "{}", task.error());
				let frame = task.take_video().unwrap();
				let samples = frame.f32_samples();
				let center = (18 * 64 + 32) * 4;
				samples[center..center + 4].try_into().unwrap()
			};
			let level = |frame| frame as f32 / 32. + if frame == 7 { gain } else { 0. };
			let expected = [level(f + 2), level(f + 3), level(f + 4), 1.];
			assert!(
				got.iter().zip(expected).all(|(a, b)| (a - b).abs() < 1e-4),
				"frame {f}, worker {worker}, got {got:?} wanted {expected:?}"
			);
		}
		if !worker {
			check_export(&p, seq, gain);
		}
	}
	if let Some(source) = reference {
		editor
			.execute(EditCommand::EffectRemove { host, effect: code })
			.unwrap();
		snapshot(3);
		assert!(source.windows(2).any(|p| (p[1] - p[0]).abs() > 0.00001));
		for i in [4, 2, 7, 3, 1] {
			let rgba = read(i);
			let expected = &source[i as usize - 1..=i as usize + 1];
			assert!(
				rgba.iter()
					.zip(expected)
					.all(|(a, b)| (a - b).abs() < 0.001),
				"media {i}: {rgba:?}, {expected:?}, {source:?}"
			);
		}
		let xml = String::from_utf8(p.to_xml_bytes().unwrap())
			.unwrap()
			.replace("<reversed>0</reversed>", "<reversed>1</reversed>");
		let rev = quercus_engine_rs::node::Project::from_xml_bytes(xml.as_bytes())
			.unwrap()
			.0
			.unwrap();
		assert!(rev.node_ids().iter().any(|n| rev.block_reversed(*n)));
		let sequence = rev
			.node_ids()
			.into_iter()
			.find(|n| rev.node_kind(*n) == Some(quercus_engine_rs::node::NodeKind::Sequence))
			.unwrap();
		assert!(render::manager_set_inline_project(&rev));
		for f in [3, 6, 4, 8] {
			let renderops::RenderedFrame::Sdk(frame) = renderops::render_sequence_frame(
				&rev,
				sequence,
				f,
				(1001, 24000),
				64,
				36,
				Some(PixelFormat::F32),
			)
			.unwrap();
			let rgba = frame.f32_samples();
			let probe = &rgba[(18 * 64 + 32) * 4..][..3];
			let i = 10 - f as usize;
			assert!(
				probe
					.iter()
					.zip(&source[i - 1..=i + 1])
					.all(|(a, b)| (a - b).abs() < 0.001),
				"reversed {f}: {probe:?}, {source:?}"
			);
		}
	}
	render::manager_clear_graph_snapshot();
}

fn check_export(p: &quercus_engine_rs::node::Project, seq: NodeId, gain: f32) {
	export_ids(p, seq, &gain.to_string(), |f| {
		[f + 2, f + 3, f + 4].map(|n| if n == 7 { n + (gain * 32.) as i64 } else { n })
	});
}
pub(super) fn export_ids(
	p: &quercus_engine_rs::node::Project,
	seq: NodeId,
	name: &str,
	expected: impl Fn(i64) -> [i64; 3],
) {
	use quercus_engine_rs::codec::{Codec, Format};
	let path = Path::new(&std::env::var_os("OAK_TEST_PROJECT").unwrap())
		.with_extension(format!("{name}.mp4"));
	let file = path.to_str().unwrap();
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
	let job = task::export(p, seq, file, &params).unwrap();
	assert!(job.wait(), "{}", job.error());
	drop(job);
	check_ids(file, order(), expected);
}
pub(super) fn check_ids(
	file: &str,
	frames: impl Iterator<Item = i64>,
	expected: impl Fn(i64) -> [i64; 3],
) {
	use quercus_engine_rs::codec::{DecoderSession, RetrieveParams};
	let decoder = DecoderSession::open(None, file, 0).unwrap();
	for f in frames {
		let mut frame = decoder
			.retrieve_video_frame(
				&RetrieveParams::new()
					.stream(file, 0)
					.time(Rational::new(f * 1001, 24000))
					.mode(true),
			)
			.unwrap();
		let fmt = frame.format();
		let channels = frame.channel_count() as usize;
		let row = frame.linesize_bytes() as usize;
		let buf = frame.data().unwrap();
		assert_eq!(fmt, PixelFormat::F32);
		let mut ids = [0; 3];
		for bit in 0..18 {
			let x = (2 * bit + 1) * 640 / 36;
			let at = 90 * row + x * channels * 4;
			let value = f32::from_ne_bytes(buf[at..at + 4].try_into().unwrap());
			assert!(value < 0.1 || value > 0.9, "decoded {f} bit {bit}: {value}");
			ids[bit / 6] |= i64::from(value > 0.5) << (bit % 6);
		}
		assert_eq!(ids, expected(f), "decoded frame {f}");
	}
}

fn order() -> impl Iterator<Item = i64> {
	(0..10)
		.chain((0..10).rev())
		.chain([7, 4, 2, 0, 9, 3, 6, 1, 5, 8])
}
