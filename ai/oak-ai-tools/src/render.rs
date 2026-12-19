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
use crate::timecode::Rat;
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
		for pixel in bytes.as_chunks::<4>().0 {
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
		for (a, b) in self
			.rgba
			.as_chunks::<4>()
			.0
			.iter()
			.zip(other.rgba.as_chunks::<4>().0)
		{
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
/// Maximum duration rendered in a single engine audio task chunk (seconds).
///
/// At 48 kHz stereo F32, 10 seconds is `480_000 * 2 * 4 = 3.84 MB` per buffer,
/// keeping peak RAM bounded even for multi-hour queries at `resolution = 1`.
pub const AUDIO_LEVEL_CHUNK_SECONDS: i64 = 10;
/// Hard upper bound on a single `render.get_audio_levels` query span (24 hours)
/// to guard against pathological ranges such as `[0, 10^9)` seconds while
/// allowing full feature-length and multi-hour timelines.
pub const MAX_AUDIO_LEVEL_RANGE_SECONDS: i64 = 24 * 3_600;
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

/// Converts a mean-square signal power across all channels to integrated LUFS
/// matching `quercus-audio::levelmeter::power_to_lufs` (`-0.691 + 10*log10(ms)`),
/// clamped to [`AUDIO_DECIBEL_FLOOR`] (`-200.0`) for silence or non-finite inputs.
pub fn mean_square_to_lufs(mean_square: f64) -> f64 {
	if !mean_square.is_finite() || mean_square <= 0.0 {
		return AUDIO_DECIBEL_FLOOR;
	}
	let lufs = -0.691 + 10.0 * mean_square.log10();
	if lufs.is_finite() {
		lufs.max(AUDIO_DECIBEL_FLOOR)
	} else {
		AUDIO_DECIBEL_FLOOR
	}
}

/// Returns `true` iff `out_r - in_r > max_seconds`, using exact overflow-free
/// arithmetic for all valid `i64` rationals.
pub fn range_exceeds_seconds(in_r: Rat, out_r: Rat, max_seconds: i64) -> bool {
	if out_r <= in_r {
		return false;
	}
	let q_in = in_r.num.div_euclid(in_r.den);
	let r_in = in_r.num.rem_euclid(in_r.den);
	let q_out = out_r.num.div_euclid(out_r.den);
	let r_out = out_r.num.rem_euclid(out_r.den);

	let dq = i128::from(q_out) - i128::from(q_in);
	let limit = i128::from(max_seconds);
	if dq > limit {
		return true;
	}
	if dq < limit {
		return false;
	}
	i128::from(r_out) * i128::from(in_r.den) > i128::from(r_in) * i128::from(out_r.den)
}

/// Predicts the exact sample-frame count that `quercus-render::eval::audio_layout`
/// produces for `[in_r, out_r)` at `sample_rate` Hz:
/// `round(out_r * rate) - round(in_r * rate)`.
///
/// Because the formula telescopes across contiguous chunk boundaries
/// `[t_0, t_1), [t_1, t_2), ..., [t_{k-1}, t_k)`, the sum of chunk frame counts
/// equals this value identically.
pub fn expected_audio_frame_count(in_r: Rat, out_r: Rat, sample_rate: i32) -> u64 {
	if sample_rate <= 0 || out_r <= in_r {
		return 0;
	}
	let rate = f64::from(sample_rate);
	let start = (in_r.to_f64() * rate).round();
	let end = (out_r.to_f64() * rate).round();
	(end - start).max(0.0) as u64
}

/// Zero-allocation iterator partitioning `[in_r, out_r)` into contiguous
/// sub-ranges of length at most `max_chunk_seconds`.
///
/// Ranges with span `<= max_chunk_seconds` yield a single chunk `(in_r, out_r)`.
/// Longer ranges place all intermediate split points at exact integer seconds
/// (`den == 1`), so intermediate boundaries land on exact integer sample frames
/// for every integer sample rate and never grow rational denominators.
#[derive(Debug, Clone)]
pub struct AudioChunkIter {
	cursor: Rat,
	end: Rat,
	max_chunk_seconds: i64,
}

impl Iterator for AudioChunkIter {
	type Item = (Rat, Rat);

	fn next(&mut self) -> Option<Self::Item> {
		if self.cursor >= self.end {
			return None;
		}
		let chunk_start = self.cursor;
		let chunk_end = if !range_exceeds_seconds(chunk_start, self.end, self.max_chunk_seconds) {
			self.end
		} else {
			let floor_sec = chunk_start.num.div_euclid(chunk_start.den);
			match floor_sec.checked_add(self.max_chunk_seconds) {
				Some(cut_sec) => {
					let cut = Rat::from_int(cut_sec);
					if cut < self.end { cut } else { self.end }
				}
				None => self.end,
			}
		};
		self.cursor = chunk_end;
		Some((chunk_start, chunk_end))
	}
}

/// Partitions `[in_r, out_r)` into contiguous chunks of at most
/// `max_chunk_seconds` (clamped to `>= 1`).
pub fn iter_audio_chunks(in_r: Rat, out_r: Rat, max_chunk_seconds: i64) -> AudioChunkIter {
	AudioChunkIter {
		cursor: in_r,
		end: out_r,
		max_chunk_seconds: max_chunk_seconds.max(1),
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

/// Per-channel aggregate audio statistics matching `quercus-audio::levelmeter`.
#[derive(Debug, Clone, Copy, PartialEq)]
pub struct ChannelLevelSummary {
	/// Peak amplitude, linear scale (`0.0` when silent).
	pub peak_linear: f64,
	/// Peak amplitude, dBFS ([`AUDIO_DECIBEL_FLOOR`] when silent).
	pub peak_db: f64,
	/// Root-mean-square level, linear scale (`0.0` when silent).
	pub rms_linear: f64,
	/// Root-mean-square level, dBFS ([`AUDIO_DECIBEL_FLOOR`] when silent).
	pub rms_db: f64,
}

/// Bucketed and aggregate audio level analysis over an interleaved F32 stream.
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
	/// Integrated loudness in LUFS (`-0.691 + 10*log10(mean_square)`),
	/// matching `quercus-audio::levelmeter` ([`AUDIO_DECIBEL_FLOOR`] for silence).
	pub integrated_lufs: f64,
	/// Whether the entire buffer is below [`AUDIO_SILENCE_THRESHOLD`].
	pub silence: bool,
	/// Per-channel aggregate peak/RMS statistics (`len == channels`).
	pub channel_stats: Vec<ChannelLevelSummary>,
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

/// Computes the global half-open frame interval `[start, end)` belonging to
/// `bucket` out of `resolution` buckets over `total_frames` frames (`total_frames >= 1`).
#[inline]
fn bucket_frame_range(bucket: usize, total_frames: u64, resolution: usize) -> (u64, u64) {
	let frames_u128 = u128::from(total_frames);
	let res_u128 = resolution as u128;
	let start = ((bucket as u128 * frames_u128) / res_u128) as u64;
	let end = (((bucket as u128 + 1) * frames_u128) / res_u128) as u64;
	if end > start {
		(start, end)
	} else {
		let idx = start.min(total_frames - 1);
		(idx, idx + 1)
	}
}

/// Streaming bounded-memory accumulator for [`AudioLevelsSummary`].
///
/// Consumes interleaved F32 chunks in timeline order without retaining sample
/// buffers in memory. Memory usage is `O(channels * resolution)` regardless of
/// total audio duration, and produces results mathematically identical to
/// single-shot analysis when the total frames pushed match `expected_frames`.
#[derive(Debug, Clone)]
pub struct AudioLevelsAccumulator {
	channels: usize,
	resolution: usize,
	expected_frames: u64,
	frames_seen: u64,
	overall_peak: f64,
	channel_peaks_overall: Vec<f64>,
	channel_sq_sums: Vec<f64>,
	bucket_peaks: Vec<f64>,
	bucket_sq_sums: Vec<f64>,
	bucket_sample_counts: Vec<u64>,
	bucket_channel_peaks: Vec<f32>,
	next_bucket: usize,
}

impl AudioLevelsAccumulator {
	/// Creates an accumulator for `channels` interleaved channels mapped onto
	/// `resolution` time buckets spanning `expected_frames` total frames.
	pub fn new(channels: usize, resolution: usize, expected_frames: u64) -> Self {
		Self {
			channels,
			resolution,
			expected_frames,
			frames_seen: 0,
			overall_peak: 0.0,
			channel_peaks_overall: vec![0.0; channels],
			channel_sq_sums: vec![0.0; channels],
			bucket_peaks: vec![0.0; resolution],
			bucket_sq_sums: vec![0.0; resolution],
			bucket_sample_counts: vec![0; resolution],
			bucket_channel_peaks: vec![0.0; channels.saturating_mul(resolution)],
			next_bucket: 0,
		}
	}

	/// Number of complete sample frames accumulated so far.
	pub fn frames_seen(&self) -> u64 {
		self.frames_seen
	}

	/// Folds one contiguous chunk of interleaved F32 samples into the summary.
	///
	/// * Non-finite samples (`NaN` / `±inf`) are treated as `0.0`.
	/// * Incomplete trailing frames (`samples.len() % channels != 0`) are ignored.
	pub fn push_interleaved(&mut self, samples: &[f32]) {
		if self.channels == 0 || self.resolution == 0 {
			return;
		}
		let chunk_frames = (samples.len() / self.channels) as u64;
		if chunk_frames == 0 {
			return;
		}

		let chunk_start = self.frames_seen;
		let chunk_end = chunk_start.saturating_add(chunk_frames);
		self.frames_seen = chunk_end;

		let channels = self.channels;
		let resolution = self.resolution;
		let grid_frames = self.expected_frames;

		// When `grid_frames >= resolution`, buckets form an exact disjoint
		// partition of `0..grid_frames`, so a single pass updates overall,
		// per-channel, and bucket statistics simultaneously.
		let single_pass = grid_frames >= resolution as u64;
		if !single_pass {
			for frame in samples.chunks_exact(channels) {
				for (ch, &raw) in frame.iter().enumerate() {
					let s = f64::from(sanitize_audio_sample(raw));
					let abs = s.abs();
					if abs > self.overall_peak {
						self.overall_peak = abs;
					}
					if abs > self.channel_peaks_overall[ch] {
						self.channel_peaks_overall[ch] = abs;
					}
					self.channel_sq_sums[ch] += s * s;
				}
			}
		}

		if grid_frames > 0 {
			while self.next_bucket < resolution {
				let (_b_start, b_end) =
					bucket_frame_range(self.next_bucket, grid_frames, resolution);
				if b_end <= chunk_start {
					self.next_bucket += 1;
				} else {
					break;
				}
			}

			let mut bucket = self.next_bucket;
			while bucket < resolution {
				let (b_start, b_end) = bucket_frame_range(bucket, grid_frames, resolution);
				if b_start >= chunk_end {
					break;
				}
				let ov_start = b_start.max(chunk_start);
				let ov_end = b_end.min(chunk_end);
				if ov_end > ov_start {
					let local_start = (ov_start - chunk_start) as usize;
					let local_end = (ov_end - chunk_start) as usize;
					let mut b_peak = self.bucket_peaks[bucket];
					let mut b_sq_sum = self.bucket_sq_sums[bucket];

					for local_frame in local_start..local_end {
						let base = local_frame * channels;
						for ch in 0..channels {
							let sample = sanitize_audio_sample(samples[base + ch]);
							let abs = sample.abs();
							let slot = &mut self.bucket_channel_peaks[ch * resolution + bucket];
							if abs > *slot {
								*slot = abs;
							}
							let abs_f64 = f64::from(abs);
							if abs_f64 > b_peak {
								b_peak = abs_f64;
							}
							let s_f64 = f64::from(sample);
							let sq = s_f64 * s_f64;
							b_sq_sum += sq;
							if single_pass {
								if abs_f64 > self.overall_peak {
									self.overall_peak = abs_f64;
								}
								if abs_f64 > self.channel_peaks_overall[ch] {
									self.channel_peaks_overall[ch] = abs_f64;
								}
								self.channel_sq_sums[ch] += sq;
							}
						}
					}

					self.bucket_peaks[bucket] = b_peak;
					self.bucket_sq_sums[bucket] = b_sq_sum;
					self.bucket_sample_counts[bucket] += (ov_end - ov_start) * channels as u64;
				}
				if b_end <= chunk_end {
					self.next_bucket = bucket + 1;
				}
				bucket += 1;
			}
		}

		// Defensive fallback: if a caller/engine ever pushes frames beyond
		// `expected_frames`, fold them into the final bucket so no samples are
		// dropped.
		if chunk_end > grid_frames {
			let tail_start = grid_frames.max(chunk_start);
			let local_start = (tail_start - chunk_start) as usize;
			let local_end = (chunk_end - chunk_start) as usize;
			let last_bucket = resolution - 1;
			let mut b_peak = self.bucket_peaks[last_bucket];
			let mut b_sq_sum = self.bucket_sq_sums[last_bucket];

			for local_frame in local_start..local_end {
				let base = local_frame * channels;
				for ch in 0..channels {
					let sample = sanitize_audio_sample(samples[base + ch]);
					let abs = sample.abs();
					let slot = &mut self.bucket_channel_peaks[ch * resolution + last_bucket];
					if abs > *slot {
						*slot = abs;
					}
					let abs_f64 = f64::from(abs);
					if abs_f64 > b_peak {
						b_peak = abs_f64;
					}
					let s_f64 = f64::from(sample);
					let sq = s_f64 * s_f64;
					b_sq_sum += sq;
					if single_pass {
						if abs_f64 > self.overall_peak {
							self.overall_peak = abs_f64;
						}
						if abs_f64 > self.channel_peaks_overall[ch] {
							self.channel_peaks_overall[ch] = abs_f64;
						}
						self.channel_sq_sums[ch] += sq;
					}
				}
			}

			self.bucket_peaks[last_bucket] = b_peak;
			self.bucket_sq_sums[last_bucket] = b_sq_sum;
			self.bucket_sample_counts[last_bucket] += (chunk_end - tail_start) * channels as u64;
		}
	}

	/// Finalizes all bucketed and aggregate statistics.
	pub fn finish(self) -> AudioLevelsSummary {
		let channels = self.channels;
		let resolution = self.resolution;
		if channels == 0 || resolution == 0 || self.frames_seen == 0 {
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
				integrated_lufs: AUDIO_DECIBEL_FLOOR,
				silence: true,
				channel_stats: vec![
					ChannelLevelSummary {
						peak_linear: 0.0,
						peak_db: AUDIO_DECIBEL_FLOOR,
						rms_linear: 0.0,
						rms_db: AUDIO_DECIBEL_FLOOR,
					};
					channels
				],
			};
		}

		let frames_f64 = self.frames_seen as f64;
		let total_samples_f64 = frames_f64 * channels as f64;
		let total_sq_sum: f64 = self.channel_sq_sums.iter().sum();
		let mean_square = total_sq_sum / total_samples_f64;
		let rms_linear = mean_square.sqrt();

		let rms: Vec<f64> = self
			.bucket_sq_sums
			.iter()
			.zip(&self.bucket_sample_counts)
			.map(|(&sq_sum, &count)| {
				if count > 0 {
					(sq_sum / count as f64).sqrt()
				} else {
					0.0
				}
			})
			.collect();

		let channel_stats: Vec<ChannelLevelSummary> = self
			.channel_peaks_overall
			.iter()
			.zip(&self.channel_sq_sums)
			.map(|(&peak, &sq_sum)| {
				let ch_rms = (sq_sum / frames_f64).sqrt();
				ChannelLevelSummary {
					peak_linear: peak,
					peak_db: linear_to_db(peak),
					rms_linear: ch_rms,
					rms_db: linear_to_db(ch_rms),
				}
			})
			.collect();

		AudioLevelsSummary {
			channels,
			resolution,
			frame_count: usize::try_from(self.frames_seen).unwrap_or(usize::MAX),
			levels: self.bucket_peaks,
			rms,
			channel_peaks: self.bucket_channel_peaks,
			peak_linear: self.overall_peak,
			peak_db: linear_to_db(self.overall_peak),
			rms_linear,
			rms_db: linear_to_db(rms_linear),
			integrated_lufs: mean_square_to_lufs(mean_square),
			silence: self.overall_peak < AUDIO_SILENCE_THRESHOLD,
			channel_stats,
		}
	}
}

/// Aggregates interleaved F32 audio samples into `resolution` time buckets
/// plus overall peak/RMS/LUFS/silence and per-channel metrics.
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
	let frame_count = if channels == 0 {
		0
	} else {
		(samples.len() / channels) as u64
	};
	let mut acc = AudioLevelsAccumulator::new(channels, resolution, frame_count);
	acc.push_interleaved(samples);
	acc.finish()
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

	#[test]
	fn range_exceeds_seconds_handles_exact_boundaries_and_huge_denominators() {
		let r = |n, d| Rat::new(n, d).unwrap();
		assert!(!range_exceeds_seconds(r(0, 1), r(10, 1), 10));
		assert!(range_exceeds_seconds(r(0, 1), r(10001, 1000), 10));
		// 10 + 1/3 - 1/2 = 9 + 5/6 <= 10
		assert!(!range_exceeds_seconds(r(1, 2), r(31, 3), 10));
		// 10 + 1/2 - 1/3 = 10 + 1/6 > 10
		assert!(range_exceeds_seconds(r(1, 3), r(21, 2), 10));
		// Huge coprime denominators that would overflow naive i128 cross-multiplication.
		let big_a = Rat::new(1, i64::MAX - 2).unwrap();
		let big_b = Rat::new(i64::MAX - 3, i64::MAX - 4).unwrap();
		assert!(!range_exceeds_seconds(big_a, big_b, 10));
		let far_b = Rat::from_int(MAX_AUDIO_LEVEL_RANGE_SECONDS + 1);
		assert!(range_exceeds_seconds(
			big_a,
			far_b,
			MAX_AUDIO_LEVEL_RANGE_SECONDS
		));
	}

	#[test]
	fn audio_chunks_partition_ranges_with_exact_telescoping_frame_counts() {
		let r = |n, d| Rat::new(n, d).unwrap();
		let cases = [
			(r(0, 1), r(2, 1), 10, 1usize),
			(r(0, 1), r(10, 1), 10, 1),
			(r(0, 1), r(25, 1), 10, 3),
			(r(1, 3), r(25, 2), 10, 2),
			(r(9, 10), r(11, 1), 10, 2),
			(r(1, 7), r(3_600, 1), 10, 360),
		];
		for (in_r, out_r, chunk_secs, expected_count) in cases {
			let chunks: Vec<(Rat, Rat)> = iter_audio_chunks(in_r, out_r, chunk_secs).collect();
			assert_eq!(chunks.len(), expected_count, "range [{in_r}, {out_r})");
			assert_eq!(chunks.first().unwrap().0, in_r);
			assert_eq!(chunks.last().unwrap().1, out_r);

			let mut summed_frames = 0u64;
			for (idx, &(c_in, c_out)) in chunks.iter().enumerate() {
				assert!(c_out > c_in, "chunk {idx} empty/inverted");
				assert!(
					!range_exceeds_seconds(c_in, c_out, chunk_secs),
					"chunk {idx} [{c_in}, {c_out}) exceeded {chunk_secs}s"
				);
				if idx + 1 < chunks.len() {
					assert_eq!(c_out, chunks[idx + 1].0, "chunks not contiguous at {idx}");
					assert_eq!(
						c_out.den, 1,
						"intermediate split point must be an exact integer second"
					);
				}
				summed_frames += expected_audio_frame_count(c_in, c_out, 48_000);
			}
			assert_eq!(
				summed_frames,
				expected_audio_frame_count(in_r, out_r, 48_000),
				"chunk frame counts must telescope exactly for [{in_r}, {out_r})"
			);
		}
	}

	#[test]
	fn chunked_accumulator_matches_single_shot_across_arbitrary_splits() {
		let channels = 2;
		let total_frames = 1_003usize;
		let mut samples = Vec::with_capacity(total_frames * channels);
		for i in 0..total_frames {
			if (200..350).contains(&i) {
				samples.extend_from_slice(&[0.0, 0.0]);
			} else if i == 501 {
				samples.extend_from_slice(&[f32::NAN, f32::INFINITY]);
			} else {
				let l = ((i as f32 * 0.13).sin() * 0.75) + if i == 777 { 0.2 } else { 0.0 };
				let r = (i as f32 * 0.29).cos() * 0.35;
				samples.extend_from_slice(&[l, r]);
			}
		}

		for resolution in [1usize, 2, 7, 13, 100, total_frames, 2_500] {
			let single = analyze_interleaved_audio_levels(&samples, channels, resolution);

			for pattern in [
				vec![1usize],
				vec![7],
				vec![333],
				vec![1, 0, 5, 2, 19, 3, 128, 11],
			] {
				let mut acc =
					AudioLevelsAccumulator::new(channels, resolution, total_frames as u64);
				let mut cursor = 0usize;
				let mut pat_idx = 0usize;
				while cursor < total_frames {
					let take = pattern[pat_idx % pattern.len()].min(total_frames - cursor);
					pat_idx += 1;
					let slice = &samples[cursor * channels..(cursor + take) * channels];
					acc.push_interleaved(slice);
					cursor += take;
				}
				let chunked = acc.finish();

				assert_eq!(chunked.frame_count, single.frame_count);
				assert_eq!(chunked.channels, single.channels);
				assert_eq!(chunked.resolution, single.resolution);
				assert_eq!(chunked.silence, single.silence);
				assert_eq!(chunked.levels, single.levels, "levels res={resolution}");
				assert_eq!(
					chunked.channel_peaks, single.channel_peaks,
					"channel_peaks res={resolution}"
				);
				assert_eq!(chunked.peaks_base64(), single.peaks_base64());
				assert_eq!(chunked.peak_linear, single.peak_linear);
				assert_eq!(chunked.peak_db, single.peak_db);
				assert!((chunked.rms_linear - single.rms_linear).abs() < 1e-12);
				assert!((chunked.rms_db - single.rms_db).abs() < 1e-12);
				assert!((chunked.integrated_lufs - single.integrated_lufs).abs() < 1e-12);
				for (a, b) in chunked.rms.iter().zip(&single.rms) {
					assert!((a - b).abs() < 1e-12, "bucket rms mismatch: {a} vs {b}");
				}
				for (a, b) in chunked.channel_stats.iter().zip(&single.channel_stats) {
					assert_eq!(a.peak_linear, b.peak_linear);
					assert_eq!(a.peak_db, b.peak_db);
					assert!((a.rms_linear - b.rms_linear).abs() < 1e-12);
					assert!((a.rms_db - b.rms_db).abs() < 1e-12);
				}
			}
		}
	}

	#[test]
	fn chunked_streaming_handles_oversized_range_at_low_resolution_within_bounded_buffer() {
		// Oversized 1-hour stereo query at 48 kHz (172,800,000 frames; a single
		// contiguous F32 buffer would require ~1.38 GB per copy) processed in
		// bounded 10-second chunks with resolution = 1, reusing one small chunk
		// buffer and asserting peak per-chunk allocation stays <= 3.84 MB.
		let sample_rate = 48_000i32;
		let channels = 2usize;
		let in_r = Rat::from_int(0);
		let out_r = Rat::from_int(3_600);
		let expected_frames = expected_audio_frame_count(in_r, out_r, sample_rate);
		assert_eq!(expected_frames, 172_800_000);

		let max_chunk_frames = (AUDIO_LEVEL_CHUNK_SECONDS as usize) * (sample_rate as usize);
		let max_chunk_samples = max_chunk_frames * channels;
		let mut chunk_buf = vec![0.0f32; max_chunk_samples];
		let mut max_seen_samples = 0usize;
		let mut chunk_count = 0usize;

		let mut acc = AudioLevelsAccumulator::new(channels, 1, expected_frames);
		// Place a single 1-second active pulse inside chunk 120 ([1200, 1201)):
		// L = 0.8, R = -0.25 constant across 48,000 frames, silent elsewhere.
		let active_start_frame = 1_200u64 * sample_rate as u64;
		let active_end_frame = active_start_frame + sample_rate as u64;
		let mut global_frame = 0u64;

		for (c_in, c_out) in iter_audio_chunks(in_r, out_r, AUDIO_LEVEL_CHUNK_SECONDS) {
			chunk_count += 1;
			let frames = expected_audio_frame_count(c_in, c_out, sample_rate) as usize;
			let samples_len = frames * channels;
			assert!(
				samples_len <= max_chunk_samples,
				"chunk exceeded bounded sample budget: {samples_len} > {max_chunk_samples}"
			);
			max_seen_samples = max_seen_samples.max(samples_len);

			let slice = &mut chunk_buf[..samples_len];
			let chunk_end_frame = global_frame + frames as u64;
			if chunk_end_frame > active_start_frame && global_frame < active_end_frame {
				slice.fill(0.0);
				let ov_start = (active_start_frame.max(global_frame) - global_frame) as usize;
				let ov_end = (active_end_frame.min(chunk_end_frame) - global_frame) as usize;
				for f in ov_start..ov_end {
					slice[f * channels] = 0.8;
					slice[f * channels + 1] = -0.25;
				}
				acc.push_interleaved(slice);
				slice[ov_start * channels..ov_end * channels].fill(0.0);
			} else {
				acc.push_interleaved(slice);
			}
			global_frame = chunk_end_frame;
		}

		assert_eq!(chunk_count, 360);
		assert_eq!(max_seen_samples, max_chunk_samples);

		let summary = acc.finish();
		assert_eq!(summary.frame_count, expected_frames as usize);
		assert_eq!(summary.resolution, 1);
		assert!(!summary.silence);
		assert!((summary.peak_linear - 0.8).abs() < 1e-6);
		assert!((summary.peak_db - linear_to_db(0.8)).abs() < 1e-6);
		assert!((summary.levels[0] - 0.8).abs() < 1e-6);
		assert!((summary.channel_peaks[0] - 0.8).abs() < 1e-6);
		assert!((summary.channel_peaks[1] - 0.25).abs() < 1e-6);

		// 1 s of (L=0.8, R=-0.25) across 3,600 s total:
		// mean_square = (0.8^2 + 0.25^2) / (2 * 3600).
		let expected_ms = (0.8f64 * 0.8 + 0.25 * 0.25) / (2.0 * 3_600.0);
		let expected_rms = expected_ms.sqrt();
		assert!((summary.rms_linear - expected_rms).abs() < 1e-9);
		assert!((summary.rms[0] - expected_rms).abs() < 1e-9);
		assert!((summary.rms_db - linear_to_db(expected_rms)).abs() < 1e-6);
		assert!((summary.integrated_lufs - mean_square_to_lufs(expected_ms)).abs() < 1e-6);
		assert!((summary.channel_stats[0].rms_linear - (0.8 / 60.0)).abs() < 1e-9);
		assert!((summary.channel_stats[1].rms_linear - (0.25 / 60.0)).abs() < 1e-9);
	}

	#[test]
	fn chunked_accumulator_handles_underrun_and_overrun_safely() {
		// Under-run: expected 10 frames across 5 buckets, only 4 pushed -> trailing buckets stay 0 (no NaN).
		let mut under = AudioLevelsAccumulator::new(1, 5, 10);
		under.push_interleaved(&[0.5, 0.5, 0.25, 0.25]);
		let s = under.finish();
		assert_eq!(s.frame_count, 4);
		assert!((s.levels[0] - 0.5).abs() < 1e-6);
		assert!((s.levels[1] - 0.25).abs() < 1e-6);
		assert_eq!(s.levels[2..], [0.0, 0.0, 0.0]);
		assert_eq!(s.rms[2..], [0.0, 0.0, 0.0]);
		assert!(s.rms.iter().all(|v| v.is_finite()));

		// Over-run: expected 2 frames across 2 buckets, 4 pushed -> extra frames fold into last bucket.
		let mut over = AudioLevelsAccumulator::new(1, 2, 2);
		over.push_interleaved(&[0.2, 0.3, 0.9, 0.4]);
		let s = over.finish();
		assert_eq!(s.frame_count, 4);
		assert!((s.levels[0] - 0.2).abs() < 1e-6);
		assert!((s.levels[1] - 0.9).abs() < 1e-6);
		assert!((s.peak_linear - 0.9).abs() < 1e-6);
	}
}
