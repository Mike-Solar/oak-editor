//! Frame data, PNG transport and the golden-frame assertion helpers.
//!
//! The execution layer moves pixels as tight F32 RGBA buffers (the shape
//! `oak-engine-rust-sdk::render::render_frame_f32` returns) and as PNG
//! bytes for the model-facing `render.get_frame` result. Assertions are
//! tolerance-configurable so a golden frame can be compared either
//! bit-exactly (tolerance `0.0`) or statistically.

use fnv::FnvHasher;
use std::io::Cursor;

use serde_json::{Value, json};

use crate::error::ToolError;
use std::hash::Hasher as _;

use base64::Engine as _;

/// A decoded/constructed frame: `width * height` pixels of RGBA F32 in
/// `[0, 1]`.
#[derive(Debug, Clone, PartialEq)]
pub struct Frame {
	/// Width in pixels.
	pub width: u32,
	/// Height in pixels.
	pub height: u32,
	/// Tightly packed RGBA, `width * height * 4` values.
	pub rgba: Vec<f32>,
}

/// Summary statistics of a frame (pixel statistics for assertions and
/// for the compact `render.get_thumbnails` result).
#[derive(Debug, Clone, PartialEq)]
pub struct FrameStats {
	/// Mean of the R/G/B channels (A excluded).
	pub mean: [f64; 3],
	/// Per-channel minimum.
	pub min: [f64; 3],
	/// Per-channel maximum.
	pub max: [f64; 3],
	/// Fraction of pixels that are not exactly black.
	pub non_black_ratio: f64,
	/// FNV-1a over the quantised RGBA bytes (stable across runs).
	pub fnv64: u64,
}

impl Frame {
	/// An all-black frame.
	pub fn black(width: u32, height: u32) -> Frame {
		Frame {
			width,
			height,
			rgba: vec![0.0; (width as usize) * (height as usize) * 4],
		}
	}

	/// Wraps raw RGBA data, checking the length.
	pub fn from_rgba(width: u32, height: u32, rgba: Vec<f32>) -> Result<Frame, ToolError> {
		let expected = (width as usize) * (height as usize) * 4;
		if rgba.len() != expected {
			return Err(ToolError::backend(format!(
				"frame buffer length {} != {expected} for {width}x{height}",
				rgba.len()
			)));
		}
		Ok(Frame {
			width,
			height,
			rgba,
		})
	}

	/// Pixel `(x, y)` as `[r, g, b, a]`.
	pub fn pixel(&self, x: u32, y: u32) -> [f32; 4] {
		let base = ((y as usize * self.width as usize) + x as usize) * 4;
		[
			self.rgba[base],
			self.rgba[base + 1],
			self.rgba[base + 2],
			self.rgba[base + 3],
		]
	}

	/// Sets pixel `(x, y)`.
	pub fn set_pixel(&mut self, x: u32, y: u32, rgba: [f32; 4]) {
		let base = ((y as usize * self.width as usize) + x as usize) * 4;
		self.rgba[base..base + 4].copy_from_slice(&rgba);
	}

	fn quantised(&self) -> Vec<u8> {
		let mut out = Vec::with_capacity(self.rgba.len());
		for &value in &self.rgba {
			let clamped = value.clamp(0.0, 1.0);
			out.push((clamped * 255.0).round() as u8);
		}
		out
	}

	/// Encodes as an 8-bit RGBA PNG.
	pub fn to_png(&self) -> Result<Vec<u8>, ToolError> {
		let bytes = self.quantised();
		let mut buffer = Vec::new();
		let mut encoder = png::Encoder::new(&mut buffer, self.width, self.height);
		encoder.set_color(png::ColorType::Rgba);
		encoder.set_depth(png::BitDepth::Eight);
		let mut writer = encoder
			.write_header()
			.map_err(|err| ToolError::backend(format!("PNG header write failed: {err}")))?;
		writer
			.write_image_data(&bytes)
			.map_err(|err| ToolError::backend(format!("PNG data write failed: {err}")))?;
		drop(writer);
		Ok(buffer)
	}

	/// Decodes an 8-bit RGBA PNG (the round trip used by the pixel
	/// assertions).
	pub fn from_png(bytes: &[u8]) -> Result<Frame, ToolError> {
		let decoder = png::Decoder::new(Cursor::new(bytes));
		let mut reader = decoder
			.read_info()
			.map_err(|err| ToolError::backend(format!("PNG header read failed: {err}")))?;
		let mut buffer = vec![0u8; reader.output_buffer_size()];
		let info = reader
			.next_frame(&mut buffer)
			.map_err(|err| ToolError::backend(format!("PNG frame read failed: {err}")))?;
		if info.color_type != png::ColorType::Rgba || info.bit_depth != png::BitDepth::Eight {
			return Err(ToolError::backend(format!(
				"expected 8-bit RGBA PNG, got {:?}/{:?}",
				info.color_type, info.bit_depth
			)));
		}
		let rgba = buffer[..info.buffer_size()]
			.iter()
			.map(|&b| f32::from(b) / 255.0)
			.collect();
		Frame::from_rgba(info.width, info.height, rgba)
	}

	/// BGRA8 bytes (`render.get_frame`'s non-PNG format).
	pub fn to_bgra8(&self) -> Vec<u8> {
		let bytes = self.quantised();
		let mut out = Vec::with_capacity(bytes.len());
		for pixel in bytes.chunks_exact(4) {
			out.push(pixel[2]);
			out.push(pixel[1]);
			out.push(pixel[0]);
			out.push(pixel[3]);
		}
		out
	}

	/// Pixel statistics (mean / min / max / non-black ratio / hash).
	pub fn stats(&self) -> FrameStats {
		let pixels = (self.width as usize) * (self.height as usize);
		let mut sum = [0.0f64; 3];
		let mut min = [f64::INFINITY; 3];
		let mut max = [f64::NEG_INFINITY; 3];
		let mut non_black = 0usize;
		for index in 0..pixels {
			let base = index * 4;
			let rgb = [
				f64::from(self.rgba[base]),
				f64::from(self.rgba[base + 1]),
				f64::from(self.rgba[base + 2]),
			];
			if rgb.iter().any(|&c| c > 0.0) {
				non_black += 1;
			}
			for channel in 0..3 {
				sum[channel] += rgb[channel];
				min[channel] = min[channel].min(rgb[channel]);
				max[channel] = max[channel].max(rgb[channel]);
			}
		}
		let denom = pixels.max(1) as f64;
		FrameStats {
			mean: [sum[0] / denom, sum[1] / denom, sum[2] / denom],
			min,
			max,
			non_black_ratio: non_black as f64 / denom,
			fnv64: {
				let mut hasher = FnvHasher::default();
				hasher.write(&self.quantised());
				hasher.finish()
			},
		}
	}

	/// Largest per-channel absolute difference against `other`.
	///
	/// `Err` when the geometries differ.
	pub fn max_abs_diff(&self, other: &Frame) -> Result<f32, String> {
		if self.width != other.width || self.height != other.height {
			return Err(format!(
				"geometry mismatch: {}x{} vs {}x{}",
				self.width, self.height, other.width, other.height
			));
		}
		let mut worst = 0.0f32;
		for (a, b) in self.rgba.iter().zip(&other.rgba) {
			worst = worst.max((a - b).abs());
		}
		Ok(worst)
	}

	/// Number of pixels whose any channel differs by more than
	/// `tolerance`.
	pub fn differing_pixels(&self, other: &Frame, tolerance: f32) -> Result<usize, String> {
		if self.width != other.width || self.height != other.height {
			return Err(format!(
				"geometry mismatch: {}x{} vs {}x{}",
				self.width, self.height, other.width, other.height
			));
		}
		let mut count = 0usize;
		for (a, b) in self.rgba.chunks_exact(4).zip(other.rgba.chunks_exact(4)) {
			let diff = a
				.iter()
				.zip(b)
				.map(|(x, y)| (x - y).abs())
				.fold(0.0f32, f32::max);
			if diff > tolerance {
				count += 1;
			}
		}
		Ok(count)
	}
}

/// Golden-frame assertion: every pixel of `actual` must be within
/// `tolerance` of `expected`.
///
/// Returns a structured description on mismatch (tests turn it into the
/// assertion message), so callers can also log `FrameStats`.
pub fn assert_frames_close(
	actual: &Frame,
	expected: &Frame,
	tolerance: f32,
) -> Result<FrameStats, String> {
	let diff = actual.max_abs_diff(expected)?;
	if diff > tolerance {
		let differing = actual.differing_pixels(expected, tolerance)?;
		return Err(format!(
			"frame differs: max |Δ| = {diff:.6} > tolerance {tolerance:.6} \
			 ({differing} pixels differ); actual stats {:?}, expected stats {:?}",
			actual.stats(),
			expected.stats()
		));
	}
	Ok(actual.stats())
}

/// Compact JSON view of a frame for tool results.
pub fn frame_summary(frame: &Frame, format: &str) -> Value {
	let stats = frame.stats();
	let mut out = json!({
		"format": format,
		"width": frame.width,
		"height": frame.height,
		"fnv64": format!("{:016x}", stats.fnv64),
		"mean_rgb": [
			(stats.mean[0] * 1000.0).round() / 1000.0,
			(stats.mean[1] * 1000.0).round() / 1000.0,
			(stats.mean[2] * 1000.0).round() / 1000.0,
		],
	});
	match format {
		"png" => {
			let png = frame.to_png().expect("PNG encoding");
			out["png_base64"] = json!(base64::engine::general_purpose::STANDARD.encode(&png));
			out["png_bytes"] = json!(png.len());
		}
		"bgra8" => {
			out["bgra8"] = json!(frame.to_bgra8());
		}
		other => {
			out["error"] = json!(format!("unknown frame format '{other}'"));
		}
	}
	out
}

/// Default bucket resolution for `render.get_audio_levels` (OPP/1 section 8.6).
pub const DEFAULT_AUDIO_LEVEL_RESOLUTION: u64 = 100;
/// Upper bound on `render.get_audio_levels` bucket resolution to prevent
/// unbounded allocations from malformed requests.
pub const MAX_AUDIO_LEVEL_RESOLUTION: u64 = 16_384;
/// Decibel floor reported for silence, matching `quercus-audio::levelmeter`.
pub const AUDIO_DECIBEL_FLOOR: f64 = -200.0;
/// Linear amplitude noise gate matching `quercus-audio::levelmeter` (`1e-12`).
pub const AUDIO_SILENCE_THRESHOLD: f64 = 1e-12;

/// Replaces non-finite (`NaN` / `±inf`) audio samples with silence (`0.0`).
#[inline]
pub fn sanitize_audio_sample(sample: f32) -> f32 {
	if sample.is_finite() { sample } else { 0.0 }
}

/// Converts a linear amplitude (`>= 0.0`) to dBFS, clamped to
/// [`AUDIO_DECIBEL_FLOOR`] (`-200.0`) for silence or non-finite inputs.
pub fn linear_to_db(linear: f64) -> f64 {
	if !linear.is_finite() || linear <= 0.0 {
		return AUDIO_DECIBEL_FLOOR;
	}
	let db = 20.0 * linear.log10();
	if db.is_finite() {
		db.max(AUDIO_DECIBEL_FLOOR)
	} else {
		AUDIO_DECIBEL_FLOOR
	}
}

/// De-interleaves an F32 audio buffer into `channels` planar lanes of equal
/// length (`samples.len() / channels`), replacing non-finite samples with
/// `0.0`. Trailing samples from an incomplete final frame are ignored.
pub fn deinterleave_sanitized(samples: &[f32], channels: usize) -> Vec<Vec<f32>> {
	if channels == 0 {
		return Vec::new();
	}
	let frame_count = samples.len() / channels;
	let mut planar = vec![Vec::with_capacity(frame_count); channels];
	for frame in samples.chunks_exact(channels) {
		for (ch, &sample) in frame.iter().enumerate() {
			planar[ch].push(sanitize_audio_sample(sample));
		}
	}
	planar
}

/// Bucketed and aggregate audio level analysis over an interleaved F32 buffer.
#[derive(Debug, Clone, PartialEq)]
pub struct AudioLevelsSummary {
	/// Number of interleaved channels.
	pub channels: usize,
	/// Number of time buckets requested.
	pub resolution: usize,
	/// Complete audio sample frames per channel.
	pub frame_count: usize,
	/// Per-bucket aggregate linear peak across all channels (`len == resolution`).
	pub levels: Vec<f64>,
	/// Per-bucket aggregate RMS linear level across all channels (`len == resolution`).
	pub rms: Vec<f64>,
	/// Channel-major per-bucket linear peaks (`channels * resolution` values:
	/// `[ch0_b0..ch0_b{R-1}, ch1_b0..ch1_b{R-1}, ...]`) for OPP/1 section 8.6.
	pub channel_peaks: Vec<f32>,
	/// Overall maximum linear peak across all channels and frames.
	pub peak_linear: f64,
	/// Overall maximum peak in dBFS ([`AUDIO_DECIBEL_FLOOR`] for silence).
	pub peak_db: f64,
	/// Overall RMS across all channels and frames, linear scale.
	pub rms_linear: f64,
	/// Overall RMS in dBFS ([`AUDIO_DECIBEL_FLOOR`] for silence).
	pub rms_db: f64,
	/// Whether the entire buffer is below [`AUDIO_SILENCE_THRESHOLD`].
	pub silence: bool,
}

impl AudioLevelsSummary {
	/// Encodes [`Self::channel_peaks`] as standard base64 of little-endian
	/// `f32` values (`channels * resolution * 4` bytes), matching OPP/1 §8.6.
	pub fn peaks_base64(&self) -> String {
		let mut bytes = Vec::with_capacity(self.channel_peaks.len() * std::mem::size_of::<f32>());
		for &peak in &self.channel_peaks {
			bytes.extend_from_slice(&peak.to_le_bytes());
		}
		base64::engine::general_purpose::STANDARD.encode(&bytes)
	}
}

/// Aggregates interleaved F32 audio samples into `resolution` time buckets
/// plus overall peak/RMS/silence metrics.
///
/// * Non-finite samples (`NaN` / `±inf`) are treated as `0.0`.
/// * Incomplete trailing frames (`samples.len() % channels != 0`) are ignored.
/// * When `0 < frame_count < resolution`, buckets map onto the nearest
///   enclosing frame so short non-silent ranges never produce artificial zero
///   gaps between populated buckets.
pub fn analyze_interleaved_audio_levels(
	samples: &[f32],
	channels: usize,
	resolution: usize,
) -> AudioLevelsSummary {
	if channels == 0 || resolution == 0 {
		return AudioLevelsSummary {
			channels,
			resolution,
			frame_count: 0,
			levels: vec![0.0; resolution],
			rms: vec![0.0; resolution],
			channel_peaks: vec![0.0; channels.saturating_mul(resolution)],
			peak_linear: 0.0,
			peak_db: AUDIO_DECIBEL_FLOOR,
			rms_linear: 0.0,
			rms_db: AUDIO_DECIBEL_FLOOR,
			silence: true,
		};
	}

	let frame_count = samples.len() / channels;
	let mut levels = vec![0.0f64; resolution];
	let mut rms = vec![0.0f64; resolution];
	let mut channel_peaks = vec![0.0f32; channels * resolution];

	if frame_count == 0 {
		return AudioLevelsSummary {
			channels,
			resolution,
			frame_count: 0,
			levels,
			rms,
			channel_peaks,
			peak_linear: 0.0,
			peak_db: AUDIO_DECIBEL_FLOOR,
			rms_linear: 0.0,
			rms_db: AUDIO_DECIBEL_FLOOR,
			silence: true,
		};
	}

	let mut overall_peak = 0.0f64;
	let mut overall_sq_sum = 0.0f64;
	for frame in samples.chunks_exact(channels) {
		for &raw in frame {
			let s = f64::from(sanitize_audio_sample(raw));
			let abs = s.abs();
			if abs > overall_peak {
				overall_peak = abs;
			}
			overall_sq_sum += s * s;
		}
	}
	let total_samples = (frame_count * channels) as f64;
	let rms_linear = (overall_sq_sum / total_samples).sqrt();

	let frames_u128 = frame_count as u128;
	let res_u128 = resolution as u128;
	for bucket in 0..resolution {
		let start = ((bucket as u128 * frames_u128) / res_u128) as usize;
		let end = (((bucket as u128 + 1) * frames_u128) / res_u128) as usize;
		let (start, end) = if end > start {
			(start, end)
		} else {
			let idx = start.min(frame_count - 1);
			(idx, idx + 1)
		};

		let mut bucket_peak = 0.0f64;
		let mut bucket_sq_sum = 0.0f64;
		for frame_idx in start..end {
			let base = frame_idx * channels;
			for ch in 0..channels {
				let sample = sanitize_audio_sample(samples[base + ch]);
				let abs = sample.abs();
				let slot = &mut channel_peaks[ch * resolution + bucket];
				if abs > *slot {
					*slot = abs;
				}
				let abs_f64 = f64::from(abs);
				if abs_f64 > bucket_peak {
					bucket_peak = abs_f64;
				}
				let s_f64 = f64::from(sample);
				bucket_sq_sum += s_f64 * s_f64;
			}
		}
		let bucket_samples = ((end - start) * channels) as f64;
		levels[bucket] = bucket_peak;
		rms[bucket] = (bucket_sq_sum / bucket_samples).sqrt();
	}

	AudioLevelsSummary {
		channels,
		resolution,
		frame_count,
		levels,
		rms,
		channel_peaks,
		peak_linear: overall_peak,
		peak_db: linear_to_db(overall_peak),
		rms_linear,
		rms_db: linear_to_db(rms_linear),
		silence: overall_peak < AUDIO_SILENCE_THRESHOLD,
	}
}

#[cfg(test)]
mod tests {
	use super::*;

	fn gradient(width: u32, height: u32, shift: f32) -> Frame {
		let mut frame = Frame::black(width, height);
		for y in 0..height {
			for x in 0..width {
				let t = x as f32 / width.max(1) as f32;
				frame.set_pixel(
					x,
					y,
					[
						(t + shift).clamp(0.0, 1.0),
						0.5,
						y as f32 / height.max(1) as f32,
						1.0,
					],
				);
			}
		}
		frame
	}

	#[test]
	fn png_round_trip_is_lossless_after_quantisation() {
		let frame = gradient(17, 9, 0.0);
		let png = frame.to_png().unwrap();
		let back = Frame::from_png(&png).unwrap();
		assert_eq!(back.width, 17);
		assert_eq!(back.height, 9);
		let diff = frame.max_abs_diff(&back).unwrap();
		assert!(diff <= 1.0 / 255.0 + 1e-6, "diff {diff}");
	}

	#[test]
	fn golden_assertion_respects_tolerance() {
		let a = gradient(8, 8, 0.0);
		let mut b = a.clone();
		b.rgba[0] += 0.01;
		assert!(assert_frames_close(&a, &a, 0.0).is_ok());
		assert!(assert_frames_close(&a, &b, 0.5).is_ok());
		let err = assert_frames_close(&a, &b, 0.0).unwrap_err();
		assert!(err.contains("max |Δ|"), "{err}");
	}

	#[test]
	fn geometry_mismatch_is_an_error_not_a_panic() {
		let a = gradient(4, 4, 0.0);
		let b = gradient(5, 4, 0.0);
		assert!(a.max_abs_diff(&b).is_err());
		assert!(assert_frames_close(&a, &b, 1.0).is_err());
	}

	#[test]
	fn stats_track_the_pixels() {
		let frame = gradient(10, 10, 0.0);
		let stats = frame.stats();
		assert!(stats.non_black_ratio > 0.9);
		assert!(stats.max[1] == 0.5);
		assert_ne!(stats.fnv64, gradient(10, 10, 0.1).stats().fnv64);
	}

	#[test]
	fn bgra_layout_swaps_channels() {
		let mut frame = Frame::black(1, 1);
		frame.set_pixel(0, 0, [1.0, 0.0, 0.0, 1.0]);
		assert_eq!(frame.to_bgra8(), vec![0, 0, 255, 255]);
	}

	#[test]
	fn audio_levels_handles_empty_and_silence() {
		let empty = analyze_interleaved_audio_levels(&[], 2, 10);
		assert_eq!(empty.frame_count, 0);
		assert_eq!(empty.levels, vec![0.0; 10]);
		assert_eq!(empty.rms, vec![0.0; 10]);
		assert_eq!(empty.channel_peaks, vec![0.0f32; 20]);
		assert_eq!(empty.peak_linear, 0.0);
		assert_eq!(empty.peak_db, AUDIO_DECIBEL_FLOOR);
		assert_eq!(empty.rms_linear, 0.0);
		assert_eq!(empty.rms_db, AUDIO_DECIBEL_FLOOR);
		assert!(empty.silence);

		let silent = analyze_interleaved_audio_levels(&vec![0.0f32; 400], 2, 8);
		assert_eq!(silent.frame_count, 200);
		assert!(silent.silence);
		assert!(silent.levels.iter().all(|&v| v == 0.0));
		assert!(silent.rms.iter().all(|&v| v == 0.0));
		assert_eq!(silent.peak_db, AUDIO_DECIBEL_FLOOR);
	}

	#[test]
	fn audio_levels_buckets_multichannel_and_encodes_opp_peaks() {
		// 4 frames, 2 channels: first 2 frames silent, last 2 frames L=0.8, R=-0.25.
		let samples = [0.0f32, 0.0, 0.0, 0.0, 0.8, -0.25, -0.8, 0.25];
		let summary = analyze_interleaved_audio_levels(&samples, 2, 2);
		assert_eq!(summary.frame_count, 4);
		assert_eq!(summary.levels.len(), 2);
		assert_eq!(summary.rms.len(), 2);
		assert!(!summary.silence);
		assert_eq!(summary.levels[0], 0.0);
		assert_eq!(summary.rms[0], 0.0);
		assert!((summary.levels[1] - 0.8).abs() < 1e-6);
		let expected_rms = ((0.8f64 * 0.8 + 0.25 * 0.25) / 2.0).sqrt();
		assert!((summary.rms[1] - expected_rms).abs() < 1e-6);
		assert!((summary.peak_linear - 0.8).abs() < 1e-6);
		assert!((summary.peak_db - 20.0 * 0.8f64.log10()).abs() < 1e-6);

		// Channel-major OPP/1 peaks: [ch0_b0, ch0_b1, ch1_b0, ch1_b1]
		let decoded = base64::engine::general_purpose::STANDARD
			.decode(summary.peaks_base64())
			.expect("valid base64");
		assert_eq!(decoded.len(), 2 * 2 * 4);
		let peaks: Vec<f32> = decoded
			.chunks_exact(4)
			.map(|chunk| f32::from_le_bytes(chunk.try_into().unwrap()))
			.collect();
		assert_eq!(peaks[0], 0.0);
		assert!((peaks[1] - 0.8).abs() < 1e-6);
		assert_eq!(peaks[2], 0.0);
		assert!((peaks[3] - 0.25).abs() < 1e-6);
	}

	#[test]
	fn audio_levels_handles_resolution_one_and_resolution_exceeding_frames() {
		// 4 frames, mono: 2 silent frames then 2 frames at 0.5.
		let samples = [0.0f32, 0.0, 0.5, -0.5];
		let single = analyze_interleaved_audio_levels(&samples, 1, 1);
		assert_eq!(single.levels.len(), 1);
		assert!((single.levels[0] - 0.5).abs() < 1e-6);

		// resolution > frame_count: no artificial zero gaps inside the active half.
		let upsampled = analyze_interleaved_audio_levels(&samples, 1, 20);
		assert_eq!(upsampled.levels.len(), 20);
		assert!(upsampled.levels[..10].iter().all(|&v| v == 0.0));
		assert!(
			upsampled.levels[10..]
				.iter()
				.all(|&v| (v - 0.5).abs() < 1e-6)
		);
	}

	#[test]
	fn audio_levels_sanitizes_non_finite_samples_and_partial_frames() {
		let samples = [f32::NAN, f32::INFINITY, f32::NEG_INFINITY, 0.5, 0.99];
		let summary = analyze_interleaved_audio_levels(&samples, 2, 2);
		// Trailing 5th sample is ignored; 2 complete stereo frames remain.
		assert_eq!(summary.frame_count, 2);
		assert!(summary.peak_linear.is_finite());
		assert!(summary.peak_db.is_finite());
		assert!(summary.rms_linear.is_finite());
		assert!(summary.rms_db.is_finite());
		assert!((summary.peak_linear - 0.5).abs() < 1e-6);
		assert_eq!(summary.levels[0], 0.0);
		assert!((summary.levels[1] - 0.5).abs() < 1e-6);

		let planar = deinterleave_sanitized(&samples, 2);
		assert_eq!(planar, vec![vec![0.0, 0.0], vec![0.0, 0.5]]);
	}
}
