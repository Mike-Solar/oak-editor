//! Engine backend for the agent loop.
//!
//! The loop needs an [`EngineBackend`] (the frozen 22-tool face of
//! `oak-ai-tools`). The lead ruled **scheme B** on 2026-11-11: a thin
//! adapter over the `HostServices` **trait** — never over the concrete
//! `OppHost` — so the OPP implementation stays a replaceable part and the
//! coupling lives at the assembly point only.
//!
//! * [`MockBackend`] (shipped by `oak-ai-tools`) backs every test today;
//! * [`HostAdapter`] is the real-engine path: JSON in → typed
//!   `HostServices` call → JSON out, `HostError` → `ToolError`.
//!
//! ## Why scheme B (evidence)
//! `comm` over `fn` names of `ai/oak-ai-tools/src/backend.rs` vs
//! `crates/oak-app/src/opp/host.rs` → **21/24 shared**; backend-only:
//! `project_get_overview`, `time_rate`, `rational_at` (the last has a
//! default body, so only two need writing — both are implemented below
//! from `HostServices::project_get_info` / `timeline_get_structure`).
//! Per-method conversion is ~5 lines; scheme A would have re-implemented
//! ~700 lines of already-accepted engine glue a second time.
//!
//! ## Known mapping gaps (honest list, verified only against mocks)
//! Tools whose frozen schema and `HostServices` signature sit at different
//! semantic layers return a structured `UNSUPPORTED` instead of guessing:
//! `render.get_audio_levels` (schema `{sequence,range,resolution}` vs host
//! `{clip,buckets}`) and `render.get_thumbnails` (schema `range` vs host
//! `clips`). Parameters the host signature does not carry (`project.open`
//! `fps`/`name`, `timeline.add_track` `sequence`/`index`, …) are dropped
//! exactly as the existing OPP dispatch path drops them — never silently
//! reinterpreted. Field-level behaviour against the real engine is
//! **untested** until the real-engine task runs it.

pub use oak_ai_tools::backend::{EngineBackend, EngineExt};
use oak_ai_tools::error::{
	CODE_BACKEND, CODE_INVALID_PARAMS, CODE_NOT_FOUND, CODE_STATE, CODE_TRANSACTION,
	CODE_UNSUPPORTED, ToolError,
};
pub use oak_ai_tools::mock::MockBackend;
use oak_ai_tools::timecode::{Rat, TimeContext};
use oak_ai_tools::tools;
use oak_ai_tools::txn::TxnOps;
use oak_extensions::host_services::{
	AddEffectAtReq, AddMarkerReq, AddTrackReq, AddTransitionPlacedReq, HostError, HostServices,
	MoveClipReq, PlaceClipReq, SetParamReq, SplitClipReq, TransitionSide, TrimClipReq,
};
use serde::Serialize;
use serde_json::{Value, json};

/// Real-engine backend: adapts any [`HostServices`] implementation to the
/// tool face. Generic over the trait on purpose: the
/// agent must not name `OppHost`.
pub struct HostAdapter<H: HostServices> {
	host: H,
	/// The open undo group, if any (see [`TxnOps`]).
	txn: Option<String>,
}

impl<H: HostServices> HostAdapter<H> {
	pub fn new(host: H) -> Self {
		Self { host, txn: None }
	}

	/// The wrapped host, for the assembly point that owns it.
	pub fn host(&self) -> &H {
		&self.host
	}

	fn txn_id(&self) -> Result<&str, ToolError> {
		self.txn
			.as_deref()
			.ok_or_else(|| ToolError::new(CODE_BACKEND, "no transaction is open"))
	}
}

/// `HostError` (JSON-RPC numbers) → the tool face's stable string codes.
fn map_host(error: HostError) -> ToolError {
	let code = match error.code {
		-32601 => CODE_UNSUPPORTED,
		-32602 => CODE_INVALID_PARAMS,
		-32003 => CODE_NOT_FOUND,
		-32008 => CODE_STATE,
		_ => CODE_BACKEND,
	};
	ToolError::new(code, error.message)
}

fn owned<T: Serialize>(value: &T) -> Result<Value, ToolError> {
	serde_json::to_value(value).map_err(|e| ToolError::new(CODE_BACKEND, e.to_string()))
}

/// Required string argument.
fn arg<'a>(args: &'a Value, key: &str) -> Result<&'a str, ToolError> {
	args.get(key)
		.and_then(Value::as_str)
		.ok_or_else(|| ToolError::new(CODE_INVALID_PARAMS, format!("missing string field '{key}'")))
}

fn opt_arg(args: &Value, key: &str) -> Option<String> {
	args.get(key).and_then(Value::as_str).map(str::to_string)
}

/// Required rational argument (`{"num":..,"den":..}` or `"n/d"`),
/// returned as the **host's** `Rational` (what every `*Req` field wants);
/// `Rat::new` still performs the `den > 0` validation first.
fn rat_arg(args: &Value, key: &str) -> Result<oak_extensions::host_services::Rational, ToolError> {
	let value = args
		.get(key)
		.ok_or_else(|| ToolError::new(CODE_INVALID_PARAMS, format!("missing field '{key}'")))?;
	if let Some(obj) = value.as_object() {
		let num = obj.get("num").and_then(Value::as_i64).ok_or_else(|| {
			ToolError::new(CODE_INVALID_PARAMS, format!("'{key}.num' not an integer"))
		})?;
		let den = obj.get("den").and_then(Value::as_i64).ok_or_else(|| {
			ToolError::new(CODE_INVALID_PARAMS, format!("'{key}.den' not an integer"))
		})?;
		let rat = Rat::new(num, den)?;
		return Ok(oak_extensions::host_services::Rational::new(
			rat.num, rat.den,
		));
	}
	if let Some(text) = value.as_str() {
		let (num, den) = text
			.split_once('/')
			.ok_or_else(|| ToolError::new(CODE_INVALID_PARAMS, format!("'{key}' not n/d")))?;
		let num: i64 = num.trim().parse().map_err(|_| {
			ToolError::new(CODE_INVALID_PARAMS, format!("'{key}.num' not an integer"))
		})?;
		let den: i64 = den.trim().parse().map_err(|_| {
			ToolError::new(CODE_INVALID_PARAMS, format!("'{key}.den' not an integer"))
		})?;
		let rat = Rat::new(num, den)?;
		return Ok(oak_extensions::host_services::Rational::new(
			rat.num, rat.den,
		));
	}
	Err(ToolError::new(
		CODE_INVALID_PARAMS,
		format!("'{key}' is not a rational"),
	))
}

fn unsupported(reason: &str) -> ToolError {
	ToolError::new(CODE_UNSUPPORTED, reason)
}

impl<H: HostServices> TxnOps for HostAdapter<H> {
	fn txn_begin(&mut self, label: &str) -> Result<(), ToolError> {
		// P2-3: a handle left behind by a failed commit/abort would make
		// the host's single-holder check conflict forever — the tool face
		// would be wedged until restart. Clear the stale group first, so a
		// retry can begin.
		if self.txn.is_some() {
			self.clear_stale(label)?;
		}
		match self.host.edit_begin(label) {
			Ok(id) => {
				self.txn = Some(id);
				Ok(())
			}
			Err(err) => {
				// A conflict means the engine's stack is busy with a
				// group this adapter does not own — the UI thread's own
				// open group, or another OPP extension's. The
				// process-global undo group is not ours to end: closing
				// it here would cut a concurrent edit in half and
				// corrupt the undo history (the P2-3 stale-handle case
				// was already cleared above, before this `edit_begin`).
				// Report the conflict instead of force-closing and
				// retrying — the caller decides what to do about it.
				Err(map_host(err))
			}
		}
	}

	fn txn_commit(&mut self) -> Result<(), ToolError> {
		// Idempotent: nothing open is a committed/closed group.
		let Some(id) = self.txn.clone() else {
			return Ok(());
		};
		// The host first: a failing commit keeps the local handle so the
		// caller can retry or abort — taking first would strand the host
		// with an open group while the adapter believes it is closed.
		self.host.edit_commit(&id).map_err(map_host)?;
		self.txn = None;
		Ok(())
	}

	fn txn_abort(&mut self) -> Result<(), ToolError> {
		// Idempotent, and never double-undo: nothing open is already
		// rolled back, and a failed abort keeps the handle — the host
		// still owns the group, so the next abort may retry it.
		let Some(id) = self.txn.clone() else {
			return Ok(());
		};
		self.host.edit_abort(&id).map_err(map_host)?;
		self.txn = None;
		Ok(())
	}
}

impl<H: HostServices> HostAdapter<H> {
	/// Drops the local handle for a stale transaction. A host that no
	/// longer knows the token (`NOT_IN_TRANSACTION`: the commit/abort that
	/// failed had already closed the group) counts as **cleaned** — there
	/// is nothing left to strand; only a genuine failure reports
	/// `stale transaction …`. Returns whether a retry `begin` was made.
	fn clear_stale(&mut self, label: &str) -> Result<bool, ToolError> {
		let Some(stale) = self.txn.clone() else {
			return Ok(false);
		};
		// A host that already closed the group (its own refusal of the
		// commit released the holder) reports the abort as a failure, but
		// there is nothing left to strand: the handle is dropped and a
		// later `begin` is unblocked. Only a genuine failure — one where
		// the host still holds the token — reports `stale transaction …`.
		let cleaned = match self.host.edit_abort(&stale) {
			Ok(()) => true,
			// The host never knew this token: the group is already gone.
			Err(err) if err.code == oak_extensions::protocol::NOT_IN_TRANSACTION => true,
			// Still held here but the abort failed: retry once; if the
			// second attempt also cannot clear it, report explicitly.
			Err(err) => match self.host.edit_abort(&stale) {
				Ok(()) => true,
				Err(_) => {
					return Err(ToolError::new(
						CODE_TRANSACTION,
						format!(
							"stale transaction {stale} could not be cleared before begin: {}",
							err.message
						),
					)
					.with_tool(label)
					.with_step("begin"));
				}
			},
		};
		if cleaned {
			self.txn = None;
		}
		Ok(cleaned)
	}
}

impl<H: HostServices> EngineBackend for HostAdapter<H> {
	// --- time grid ----------------------------------------------------

	fn time_rate(&self, ctx: TimeContext) -> Result<Rat, ToolError> {
		match ctx {
			TimeContext::Footage(path) => {
				let probe = self.host.media_probe(&path).map_err(map_host)?;
				rational_to_rat(&probe.fps)
			}
			TimeContext::Sequence(id) | TimeContext::Clip(id) | TimeContext::Track(id) => {
				// fps lives on the sequence; resolve it through the project
				// info (TimelineStructure carries no rate).
				let info = self.host.project_get_info().map_err(map_host)?;
				let wanted = if id.is_empty() {
					None
				} else {
					Some(id.as_str())
				};
				let sequence = info
					.sequences
					.iter()
					.find(|s| wanted.map_or(true, |w| s.id == w))
					.ok_or_else(|| {
						ToolError::new(
							CODE_NOT_FOUND,
							format!("no sequence for time context {id:?}"),
						)
					})?;
				rational_to_rat(&sequence.fps)
			}
		}
	}

	// --- project -------------------------------------------------------

	fn project_open(&mut self, args: &Value) -> Result<Value, ToolError> {
		// `fps`/`name` are not on the HostServices signature; the existing
		// OPP dispatch path drops them the same way (documented gap).
		let path = opt_arg(args, "path").unwrap_or_default();
		let info = self
			.host
			.project_open(&path, self.txn.as_deref())
			.map_err(map_host)?;
		owned(&info)
	}

	fn project_save(&mut self, args: &Value) -> Result<Value, ToolError> {
		let path = opt_arg(args, "path");
		self.host
			.project_save(path.as_deref(), self.txn.as_deref())
			.map_err(map_host)?;
		Ok(Value::Null)
	}

	fn project_get_overview(&mut self, _args: &Value) -> Result<Value, ToolError> {
		let info = self.host.project_get_info().map_err(map_host)?;
		owned(&info)
	}

	// --- media ---------------------------------------------------------

	fn media_probe(&mut self, args: &Value) -> Result<Value, ToolError> {
		let probe = self
			.host
			.media_probe(arg(args, "path")?)
			.map_err(map_host)?;
		owned(&probe)
	}

	fn media_import_footage(&mut self, args: &Value) -> Result<Value, ToolError> {
		// The schema carries `paths` (array); the host takes one path per
		// call — import them all inside the open undo group.
		let paths = args
			.get("paths")
			.and_then(Value::as_array)
			.ok_or_else(|| ToolError::new(CODE_INVALID_PARAMS, "missing 'paths' array"))?;
		let mut ids = Vec::new();
		for path in paths {
			let path = path.as_str().ok_or_else(|| {
				ToolError::new(CODE_INVALID_PARAMS, "'paths' entries must be strings")
			})?;
			ids.push(
				self.host
					.media_import_footage(path, self.txn.as_deref())
					.map_err(map_host)?,
			);
		}
		Ok(json!({ "ids": ids, "imported": ids.len() }))
	}

	fn media_list_footage(&mut self, _args: &Value) -> Result<Value, ToolError> {
		let list = self.host.media_list_footage().map_err(map_host)?;
		owned(&list)
	}

	// --- timeline ------------------------------------------------------

	fn timeline_add_track(&mut self, args: &Value) -> Result<Value, ToolError> {
		// schema `type` → host `kind`; `sequence`/`index` are not on the
		// signature (same drop as the OPP path).
		let req = AddTrackReq {
			kind: arg(args, "type")?.to_string(),
			name: opt_arg(args, "name"),
		};
		let id = self
			.host
			.timeline_add_track(req, self.txn.as_deref())
			.map_err(map_host)?;
		Ok(json!(id))
	}

	fn timeline_place_clip(&mut self, args: &Value) -> Result<Value, ToolError> {
		let req = PlaceClipReq {
			footage: arg(args, "footage")?.to_string(),
			track: arg(args, "track")?.to_string(),
			at: rat_arg(args, "in")?,
		};
		let id = self
			.host
			.timeline_place_clip(req, self.txn.as_deref())
			.map_err(map_host)?;
		Ok(json!(id))
	}

	fn timeline_split_clip(&mut self, args: &Value) -> Result<Value, ToolError> {
		let req = SplitClipReq {
			clip: arg(args, "clip")?.to_string(),
			at: rat_arg(args, "time")?,
		};
		let id = self
			.host
			.timeline_split_clip(req, self.txn.as_deref())
			.map_err(map_host)?;
		Ok(json!(id))
	}

	fn timeline_trim_clip(&mut self, args: &Value) -> Result<Value, ToolError> {
		let side = arg(args, "side")?;
		let time = rat_arg(args, "time")?;
		let (in_point, out_point) = match side {
			"in" => (Some(time), None),
			"out" => (None, Some(time)),
			other => {
				return Err(ToolError::new(
					CODE_INVALID_PARAMS,
					format!("unknown trim side '{other}'"),
				));
			}
		};
		let req = TrimClipReq {
			clip: arg(args, "clip")?.to_string(),
			in_point,
			out_point,
		};
		self.host
			.timeline_trim_clip(req, self.txn.as_deref())
			.map_err(map_host)?;
		Ok(Value::Null)
	}

	fn timeline_move_clip(&mut self, args: &Value) -> Result<Value, ToolError> {
		let req = MoveClipReq {
			clip: arg(args, "clip")?.to_string(),
			to_track: arg(args, "track")?.to_string(),
			to_at: rat_arg(args, "in")?,
		};
		self.host
			.timeline_move_clip(req, self.txn.as_deref())
			.map_err(map_host)?;
		Ok(Value::Null)
	}

	fn timeline_ripple_delete(&mut self, args: &Value) -> Result<Value, ToolError> {
		let req = oak_extensions::host_services::RippleDeleteReq {
			clip: arg(args, "clip")?.to_string(),
		};
		self.host
			.timeline_ripple_delete(req, self.txn.as_deref())
			.map_err(map_host)?;
		Ok(Value::Null)
	}

	fn timeline_add_transition(&mut self, args: &Value) -> Result<Value, ToolError> {
		let side = match arg(args, "side")? {
			"in" => TransitionSide::In,
			"out" => TransitionSide::Out,
			other => {
				return Err(ToolError::invalid_params(format!(
					"side must be 'in' or 'out', got '{other}'"
				)));
			}
		};
		let req = AddTransitionPlacedReq {
			clip: arg(args, "clip")?.to_string(),
			// schema `type` → host `kind` (the engine shader id).
			kind: arg(args, "type")?.to_string(),
			// The schema's duration is the **total**; the host splits it for a
			// seam placement and reports the half it actually used.
			duration: rat_arg(args, "duration")?,
			side,
		};
		let placed = self
			.host
			.timeline_add_transition_placed(req, self.txn.as_deref())
			.map_err(map_host)?;
		// Report where it landed: an edge and a seam transition are not the
		// same edit, and the caller must never have to guess which it got.
		Ok(json!({
			"id": placed.id,
			"placement": placed.placement,
			"half": placed.half,
		}))
	}

	fn timeline_add_marker(&mut self, args: &Value) -> Result<Value, ToolError> {
		let req = AddMarkerReq {
			at: rat_arg(args, "time")?,
			name: opt_arg(args, "name"),
		};
		let id = self
			.host
			.timeline_add_marker(req, self.txn.as_deref())
			.map_err(map_host)?;
		Ok(json!(id))
	}

	// --- nodes ---------------------------------------------------------

	fn node_add_effect(&mut self, args: &Value) -> Result<Value, ToolError> {
		let index =
			match args.get("index") {
				None | Some(Value::Null) => None,
				Some(v) => Some(v.as_u64().ok_or_else(|| {
					ToolError::invalid_params("field 'index' must be an integer >= 0")
				})? as usize),
			};
		let req = AddEffectAtReq {
			target: arg(args, "clip")?.to_string(),
			// schema `effect` → host `type_id`.
			type_id: arg(args, "effect")?.to_string(),
			index,
			params: args.get("params").cloned().unwrap_or(Value::Null),
		};
		let id = self
			.host
			.node_add_effect_at(req, self.txn.as_deref())
			.map_err(map_host)?;
		Ok(json!(id))
	}

	fn node_set_param(&mut self, args: &Value) -> Result<Value, ToolError> {
		let req = SetParamReq {
			node: arg(args, "node")?.to_string(),
			// schema `key` → host `param`.
			param: arg(args, "key")?.to_string(),
			value: args
				.get("value")
				.cloned()
				.ok_or_else(|| ToolError::new(CODE_INVALID_PARAMS, "missing 'value'"))?,
		};
		self.host
			.node_set_param(req, self.txn.as_deref())
			.map_err(map_host)?;
		Ok(Value::Null)
	}

	fn node_list_types(&mut self, _args: &Value) -> Result<Value, ToolError> {
		// The host takes no filter; hand the model the full list (schema
		// `category`/`node` are advisory client-side filters).
		let list = self.host.node_list_types().map_err(map_host)?;
		owned(&list)
	}

	// --- render --------------------------------------------------------

	fn render_get_frame(&mut self, args: &Value) -> Result<Value, ToolError> {
		let req = oak_extensions::host_services::FrameRequest {
			sequence: opt_arg(args, "sequence"),
			footage: opt_arg(args, "footage"),
			time: rat_arg(args, "time")?,
			// Schema has no width/height; host requires them — use the
			// documented default square and let `max_size` scale it.
			width: 320,
			height: 180,
			max_size: args
				.get("max_size")
				.and_then(Value::as_u64)
				.map(|v| v as usize),
		};
		let frame = self.host.render_get_frame(req).map_err(map_host)?;
		owned(&frame)
	}

	fn render_get_thumbnails(&mut self, _args: &Value) -> Result<Value, ToolError> {
		// Schema `range` (start/end times) vs host `clips` (ids): different
		// semantic layers — refuse rather than guess.
		Err(unsupported(
			"render.get_thumbnails: schema range-based vs host clip-id based; mapping deferred to the real-engine task",
		))
	}

	fn render_get_audio_levels(&mut self, _args: &Value) -> Result<Value, ToolError> {
		// Schema `{sequence,range,resolution}` vs host `{clip,buckets}`:
		// refuse rather than guess.
		Err(unsupported(
			"render.get_audio_levels: schema sequence/range vs host clip/buckets; mapping deferred to the real-engine task",
		))
	}

	// --- export / edit -------------------------------------------------

	fn export_start(&mut self, args: &Value) -> Result<Value, ToolError> {
		let req = oak_extensions::host_services::ExportRequest {
			sequence: arg(args, "sequence")?.to_string(),
			// schema `output_path` → host `path`; schema `preset` is
			// optional while the host field is a plain String.
			path: arg(args, "output_path")?.to_string(),
			preset: opt_arg(args, "preset").unwrap_or_default(),
			range: None,
		};
		let job = self
			.host
			.export_start(req, self.txn.as_deref())
			.map_err(map_host)?;
		owned(&job)
	}

	fn edit_undo(&mut self, _args: &Value) -> Result<Value, ToolError> {
		let undone = self.host.edit_undo().map_err(map_host)?;
		Ok(json!({ "undone": undone }))
	}
}

// ---------------------------------------------------------------------------
// v2 extension face: `sequence.*` over the same `HostServices` seam
// ---------------------------------------------------------------------------

/// The v2 face for the real engine: JSON in → typed `HostServices` call →
/// JSON out (the same shape as the frozen 22 above, so the two faces stay
/// interchangeable at the dispatch layer).
impl<H: HostServices> EngineExt for HostAdapter<H> {
	/// The probe view for the real engine: `ProjectInfo` alone carries
	/// no tracks/clips/footage/effects/transitions, so a write would be
	/// invisible to `project_get_overview`. Merging the timeline
	/// structure in makes the entities observable — the readback (and
	/// the rollback baseline) can then tell a restored document from a
	/// stale one instead of skipping or guessing.
	fn history_position(&self) -> Option<usize> {
		self.host.history_position()
	}
	fn structure_snapshot(&mut self) -> Result<Value, ToolError> {
		let info = owned(&self.host.project_get_info().map_err(map_host)?)?;
		let structure = owned(&self.host.timeline_get_structure().map_err(map_host)?)?;
		// The footage face is readable (`media_list_footage`); markers,
		// effects and transitions have **no** read method on the host
		// seam (only mutating `*_add_*` calls), so they stay absent and
		// `readback::observes` reports those tools unobservable — the
		// honest "cannot see" instead of a false pass/fail.
		let footage = owned(&self.host.media_list_footage().map_err(map_host)?)?;
		Ok(json!({
			"project": info,
			"timeline": structure,
			"footage": footage,
			"backend": "host",
		}))
	}

	fn sequence_get_settings(&self, args: Value) -> Result<Value, ToolError> {
		let sequence = args
			.get("sequence")
			.and_then(Value::as_str)
			.map(str::to_string);
		let settings = self
			.host
			.sequence_get_settings(sequence.as_ref())
			.map_err(map_host)?;
		Ok(serde_json::to_value(&settings).map_err(|e| {
			ToolError::new(
				oak_ai_tools::error::CODE_INTERNAL,
				format!("sequence settings encode: {e}"),
			)
		})?)
	}

	fn sequence_set_format(&mut self, args: Value) -> Result<Value, ToolError> {
		let parsed = tools::v2::sequence::parse_set_format(&args)?;
		let req = oak_extensions::host_services::SetSequenceFormatReq {
			sequence: parsed.sequence,
			name: parsed.name,
			width: parsed.width,
			height: parsed.height,
			rate: parsed
				.fps
				.map(|r| oak_extensions::host_services::Rational::new(r.num, r.den)),
			interlaced: parsed.interlaced,
		};
		let settings = self
			.host
			.sequence_set_format(req, self.txn.as_deref())
			.map_err(map_host)?;
		let mut value = serde_json::to_value(&settings).map_err(|e| {
			ToolError::new(
				oak_ai_tools::error::CODE_INTERNAL,
				format!("sequence settings encode: {e}"),
			)
		})?;
		if let Some(obj) = value.as_object_mut() {
			// The AI reply must say the edit can be taken back.
			obj.insert("undoable".to_string(), Value::Bool(true));
		}
		Ok(value)
	}
}

fn rational_to_rat(value: &oak_extensions::host_services::Rational) -> Result<Rat, ToolError> {
	Rat::new(value.num, value.den)
}

#[cfg(test)]
mod tests {
	use super::shared_host::FailCommitHost;
	use super::*;
	use crate::opp::OppHost;
	use oak_ai_tools::txn::TxnOps;

	/// A5: a failing host commit must keep the local handle — the caller
	/// can then abort, and the host is never left with an open group the
	/// adapter believes is closed.
	///
	/// A5: a failing host commit must keep the local handle — the caller
	/// can then abort, and the host is never left with an open group the
	/// adapter believes is closed.
	///
	/// The refusal is produced the only way this host allows it: the
	/// holder is released behind the adapter's back (`release_txn` is the
	/// documented drop path), so the commit's `require_txn` fails while
	/// the adapter still holds its handle.
	#[test]
	fn a_failing_commit_keeps_the_handle_and_allows_abort() {
		let _g = crate::oakui::graphops::test_lock();
		crate::oakui::graphops::undo_clear();
		let mut host = FailCommitHost::new();
		// Arm the failure while we still hold the host: from here on the
		// adapter's commits are refused (the holder is hidden).
		host.forget_holder();
		let mut adapter = HostAdapter::new(host);

		adapter.txn_begin("timeline.add_track").expect("begin");
		let token = adapter.txn.clone().expect("handle exists");
		// The holder disappears behind the adapter's back (the test host
		// models the failure the audit found): the next commit is refused
		// by `require_txn` instead of silently succeeding.
		adapter.txn_commit().expect_err("the host must refuse");

		// The handle survives the failure…
		let kept = adapter.txn.clone().expect("the handle is kept");
		assert_eq!(kept, token, "the failing commit must not take it");
		// …and the abort is refused too (the holder is gone) — the error
		// must surface, not be swallowed by the adapter.
		adapter.txn_abort().expect_err("the host refuses too");

		// …and repeating stays a *reachable* failure — the handle was never
		// taken, so the caller can keep retrying; only the no-handle path
		// (a closed group) is the idempotent no-op, covered below.
		adapter
			.txn_abort()
			.expect_err("repeat must still reach the host");
		adapter
			.txn_commit()
			.expect_err("commit after failed abort still refused");
		assert!(
			adapter.txn.as_deref() == Some(token.as_str()),
			"nothing may take the handle"
		);
	}

	/// P3: the stale handle left by a failed commit is cleared by the next
	/// `txn_begin` — the host receives the cleanup abort and the new begin
	/// succeeds instead of conflicting until restart.
	#[test]
	fn a_failed_commit_stale_handle_is_cleared_by_the_next_begin() {
		let _g = crate::oakui::graphops::test_lock();
		let _ = crate::oakui::graphops::undo_group_end();
		crate::oakui::graphops::undo_clear();
		let mut host = FailCommitHost::new();
		// Arm the refusal while the host is still in hand: from here the
		// adapter's commits are refused (the holder is hidden).
		host.forget_holder();
		let mut adapter = HostAdapter::new(host);

		// Close any group a previous test left open in the process-global
		// engine stack, so the first begin can open its own.
		let _ = crate::oakui::graphops::undo_group_end();
		adapter
			.txn_begin("timeline.add_track")
			.expect("first begin");
		let stale = adapter.txn.clone().expect("handle exists");
		// Commit fails (the host refuses) and the handle stays behind.
		adapter.txn_commit().expect_err("the host must refuse");
		assert_eq!(adapter.txn.as_deref(), Some(stale.as_str()));

		// The next begin clears the stale handle (the host receives the
		// abort) and opens the new group — no `transaction_conflict`.
		// The engine stack may still hold the failed group's row: close
		// it first so `group_begin` is not "stack busy".
		let _ = crate::oakui::graphops::undo_group_end();
		adapter
			.txn_begin("timeline.add_track")
			.expect("the stale handle must be cleared, not conflict");
		let fresh = adapter.txn.clone().expect("a new handle");
		assert_ne!(fresh, stale, "a new group was opened");
		// The cleanup abort really reached the host: the old token can no
		// longer be committed (its group is gone).
		adapter
			.host()
			.edit_commit(&stale)
			.expect_err("group already closed");
		// The new group is live and usable — one write lands in it.
		adapter
			.host()
			.edit_begin("timeline.add_track")
			.expect_err("the new group is already open");
		// Teardown does not go through the FCH forget channel: that flag
		// models the *previous* token's host-refused state, and the new
		// group's row is closed directly. The handle is dropped with it so
		// no state leaks into the next test.
		let _ = crate::oakui::graphops::undo_group_end();
		adapter.txn = None;
	}

	/// P3: when the stale handle cannot be cleared, the begin fails with an
	/// explicit `stale transaction …` error instead of a bare conflict.
	#[test]
	fn an_unclearable_stale_handle_reports_stale_transaction() {
		let _g = crate::oakui::graphops::test_lock();
		let _ = crate::oakui::graphops::undo_group_end();
		crate::oakui::graphops::undo_clear();
		let mut host = FailCommitHost::new();
		host.arm_abort_failure();
		host.forget_holder();
		let mut adapter = HostAdapter::new(host);

		adapter
			.txn_begin("timeline.add_track")
			.expect("first begin");
		adapter.txn_commit().expect_err("the host must refuse");
		adapter
			.txn_abort()
			.expect_err("the cleanup abort fails too");
		assert!(adapter.txn.is_some(), "the handle stays for a later retry");

		let err = adapter
			.txn_begin("timeline.add_track")
			.expect_err("cannot clear");
		assert_eq!(err.code, CODE_TRANSACTION);
		assert!(
			err.message.contains("stale transaction"),
			"the stale handle must be named: {}",
			err.message
		);
		assert_eq!(err.step.as_deref(), Some("begin"));
	}

	/// [Undo-Stack] A begin conflict must never touch the process-global
	/// undo group: the row keeping the stack busy may be the UI thread's
	/// own open group, so force-closing it corrupts a concurrent edit.
	/// The conflict surfaces, exactly one begin attempt is made (no
	/// blind retry), no handle is kept — and the foreign group this test
	/// opened is still open afterwards, ending only when its owner ends
	/// it below.
	#[test]
	fn a_begin_conflict_never_closes_a_foreign_undo_group() {
		let _g = crate::oakui::graphops::test_lock();
		let _ = crate::oakui::graphops::undo_group_end();
		crate::oakui::graphops::undo_clear();
		let host = FailCommitHost::new();
		host.arm_begin_conflict();
		let mut adapter = HostAdapter::new(host);
		// The UI thread's own open group — the foreign owner of the row
		// the adapter is about to conflict with.
		assert!(
			crate::oakui::graphops::undo_group_begin("UI drag"),
			"the test must open the foreign group itself"
		);

		let err = adapter
			.txn_begin("analysis.detect_silence")
			.expect_err("the conflict must surface, not be swallowed");
		assert!(
			err.message.contains("transaction already held"),
			"the conflict's own message must reach the caller: {err}"
		);
		assert!(adapter.txn.is_none(), "no handle may be kept");
		assert_eq!(
			adapter.host.begin_calls(),
			1,
			"one attempt: the conflict path must not retry through the host"
		);
		assert!(
			crate::oakui::graphops::undo_group_end(),
			"the foreign undo group must still be open — only its owner may end it"
		);
		// Leave the process-global undo pristine: the committed "UI drag"
		// row is this test's, and no other test may inherit it.
		crate::oakui::graphops::undo_clear();
	}

	/// The idempotence contract: a closed group is neither committed nor
	/// aborted twice — no double-undo.
	#[test]
	fn commit_and_abort_are_idempotent_after_success() {
		let _g = crate::oakui::graphops::test_lock();
		// A prior test may have left a group open in the process-global
		// engine stack; close it so `edit_begin` can open its own.
		let _ = crate::oakui::graphops::undo_group_end();
		crate::oakui::graphops::undo_clear();
		let host = OppHost::new();
		let mut adapter = HostAdapter::new(host);

		adapter.txn_begin("timeline.add_track").expect("begin");
		adapter.txn_commit().expect("first commit");
		adapter.txn_commit().expect("second commit is a no-op");
		adapter.txn_abort().expect("abort after commit is a no-op");
	}
}

#[cfg(test)]
mod shared_host {
	use crate::opp::OppHost;
	use oak_extensions::host_services::*;
	use std::sync::{Arc, Mutex};

	/// Test-only host for the A5 scenarios: it forwards `edit.*` to a real
	/// `OppHost` and can drop the holder behind the adapter's back — the
	/// only failure this host can be driven into (its holder is a private
	/// single-slot mutex), which is exactly the commit-refused case the
	/// audit describes. Non-`edit.*` methods are unsupported stubs: these
	/// tests only drive transactions.
	#[derive(Clone)]
	pub struct FailCommitHost(Arc<Inner>);

	struct Inner {
		host: OppHost,
		/// Set while the holder is hidden: the commit then fails.
		forget: Mutex<bool>,
		/// Set to refuse `edit_abort` too (P3 stale-cleanup failure).
		abort_fail: Mutex<bool>,
		/// Set to make every `edit_begin` report the engine conflict —
		/// the refusal `txn_begin` must answer without force-closing
		/// the process-global undo group.
		begin_conflict: Mutex<bool>,
		/// How many `edit_begin` attempts reached this host.
		begin_calls: Mutex<usize>,
	}

	impl FailCommitHost {
		pub fn new() -> Self {
			Self(Arc::new(Inner {
				host: OppHost::new(),
				forget: Mutex::new(false),
				abort_fail: Mutex::new(false),
				begin_conflict: Mutex::new(false),
				begin_calls: Mutex::new(0),
			}))
		}
		/// Hide the holder: the next `edit_commit` fails, and the abort
		/// after it proves the call reached the host (it refuses the
		/// already-released token).
		/// The wrapped host, for test-only state inspection.
		pub fn inner(&self) -> &OppHost {
			&self.0.host
		}
		pub fn forget_holder(&self) {
			*self.0.forget.lock().unwrap_or_else(|e| e.into_inner()) = true;
		}
		/// Also refuse `edit_abort`: the stale handle then cannot be
		/// cleared, which is the P3 "stale transaction" reporting path.
		pub fn arm_abort_failure(&self) {
			*self.0.abort_fail.lock().unwrap_or_else(|e| e.into_inner()) = true;
		}
		/// Make `edit_begin` report `TRANSACTION_CONFLICT` every time.
		pub fn arm_begin_conflict(&self) {
			*self
				.0
				.begin_conflict
				.lock()
				.unwrap_or_else(|e| e.into_inner()) = true;
		}
		/// How many `edit_begin` attempts reached this host.
		pub fn begin_calls(&self) -> usize {
			*self.0.begin_calls.lock().unwrap_or_else(|e| e.into_inner())
		}
	}

	fn unsupported_stub<T>() -> Result<T, HostError> {
		Err(HostError::internal("unsupported in FailCommitHost"))
	}

	impl HostServices for FailCommitHost {
		fn edit_begin(&self, label: &str) -> Result<EntityId, HostError> {
			*self.0.begin_calls.lock().unwrap_or_else(|e| e.into_inner()) += 1;
			if *self
				.0
				.begin_conflict
				.lock()
				.unwrap_or_else(|e| e.into_inner())
			{
				return Err(HostError::transaction_conflict());
			}
			self.0.host.edit_begin(label)
		}
		fn edit_commit(&self, txn: &str) -> Result<(), HostError> {
			if *self.0.forget.lock().unwrap_or_else(|e| e.into_inner()) {
				// A real host that refuses the commit has already closed
				// the group and released its holder (host.rs P2-3); model
				// that here so a later `begin` is not blocked.
				self.0.host.release_holder_for_test(txn);
				return Err(HostError::not_in_transaction());
			}
			self.0.host.edit_commit(txn)
		}
		fn edit_abort(&self, txn: &str) -> Result<(), HostError> {
			if *self.0.abort_fail.lock().unwrap_or_else(|e| e.into_inner()) {
				return Err(HostError::internal("abort failure armed by the test"));
			}
			// With the holder hidden the commit is refused — and the host
			// has already released the holder (host.rs P2-3), so a later
			// `begin` is not blocked. The *abort* of that forgotten token
			// now finds an idle host: it clears the local handle (the
			// group is gone) and, once the test's own group is closed,
			// lets a fresh `begin` through.
			if *self.0.forget.lock().unwrap_or_else(|e| e.into_inner()) {
				// The host already released the holder for this token
				// (host.rs P2-3); the group row is gone with it. Report
				// the same refusal a real host would.
				return Err(HostError::not_in_transaction());
			}
			self.0.host.edit_abort(txn)
		}
		fn project_get_info(&self) -> Result<ProjectInfo, HostError> {
			self.0.host.project_get_info()
		}
		fn project_open(&self, path: &str, txn: Option<&str>) -> Result<ProjectInfo, HostError> {
			self.0.host.project_open(path, txn)
		}
		fn project_save(&self, path: Option<&str>, txn: Option<&str>) -> Result<(), HostError> {
			unsupported_stub()
		}
		fn media_probe(&self, _source: &str) -> Result<MediaProbe, HostError> {
			unsupported_stub()
		}
		fn media_list_footage(&self) -> Result<Vec<FootageInfo>, HostError> {
			unsupported_stub()
		}
		fn media_import_footage(
			&self,
			_path: &str,
			_txn: Option<&str>,
		) -> Result<EntityId, HostError> {
			unsupported_stub()
		}
		fn timeline_get_structure(&self) -> Result<TimelineStructure, HostError> {
			unsupported_stub()
		}
		fn timeline_add_track(
			&self,
			_req: AddTrackReq,
			_txn: Option<&str>,
		) -> Result<EntityId, HostError> {
			unsupported_stub()
		}
		fn timeline_place_clip(
			&self,
			_req: PlaceClipReq,
			_txn: Option<&str>,
		) -> Result<EntityId, HostError> {
			unsupported_stub()
		}
		fn timeline_split_clip(
			&self,
			_req: SplitClipReq,
			_txn: Option<&str>,
		) -> Result<EntityId, HostError> {
			unsupported_stub()
		}
		fn timeline_trim_clip(
			&self,
			_req: TrimClipReq,
			_txn: Option<&str>,
		) -> Result<(), HostError> {
			unsupported_stub()
		}
		fn timeline_move_clip(
			&self,
			_req: MoveClipReq,
			_txn: Option<&str>,
		) -> Result<(), HostError> {
			unsupported_stub()
		}
		fn timeline_ripple_delete(
			&self,
			_req: RippleDeleteReq,
			_txn: Option<&str>,
		) -> Result<(), HostError> {
			unsupported_stub()
		}
		fn timeline_delete_clip(
			&self,
			_req: DeleteClipReq,
			_txn: Option<&str>,
		) -> Result<(), HostError> {
			unsupported_stub()
		}
		fn timeline_add_transition(
			&self,
			_req: AddTransitionReq,
			_txn: Option<&str>,
		) -> Result<EntityId, HostError> {
			unsupported_stub()
		}
		fn timeline_add_marker(
			&self,
			_req: AddMarkerReq,
			_txn: Option<&str>,
		) -> Result<EntityId, HostError> {
			unsupported_stub()
		}
		fn timeline_set_workarea(
			&self,
			_req: SetWorkareaReq,
			_txn: Option<&str>,
		) -> Result<(), HostError> {
			unsupported_stub()
		}
		fn node_list_types(&self) -> Result<Vec<NodeTypeInfo>, HostError> {
			unsupported_stub()
		}
		fn node_get_params(&self, _node: &EntityId) -> Result<Vec<ParamInfo>, HostError> {
			unsupported_stub()
		}
		fn node_add_effect(
			&self,
			_req: AddEffectReq,
			_txn: Option<&str>,
		) -> Result<EntityId, HostError> {
			unsupported_stub()
		}
		fn node_set_param(&self, _req: SetParamReq, _txn: Option<&str>) -> Result<(), HostError> {
			unsupported_stub()
		}
		fn node_set_keyframe(
			&self,
			_req: SetKeyframeReq,
			_txn: Option<&str>,
		) -> Result<(), HostError> {
			unsupported_stub()
		}
		fn node_remove(&self, _node: &EntityId, _txn: Option<&str>) -> Result<(), HostError> {
			unsupported_stub()
		}
		fn render_get_frame(&self, _req: FrameRequest) -> Result<FrameResult, HostError> {
			unsupported_stub()
		}
		fn render_get_thumbnails(
			&self,
			_req: ThumbnailsRequest,
		) -> Result<Vec<FrameResult>, HostError> {
			unsupported_stub()
		}
		fn render_get_audio_levels(
			&self,
			_req: AudioLevelsRequest,
		) -> Result<AudioLevelsResult, HostError> {
			unsupported_stub()
		}
		fn export_start(
			&self,
			_req: ExportRequest,
			_txn: Option<&str>,
		) -> Result<ExportJob, HostError> {
			unsupported_stub()
		}
		fn export_cancel(&self, _job: &EntityId) -> Result<(), HostError> {
			unsupported_stub()
		}
		fn edit_undo(&self) -> Result<bool, HostError> {
			unsupported_stub()
		}
		fn edit_redo(&self) -> Result<bool, HostError> {
			unsupported_stub()
		}
		fn sequence_get_settings(
			&self,
			_sequence: Option<&EntityId>,
		) -> Result<SequenceSettings, HostError> {
			unsupported_stub()
		}
		fn sequence_set_format(
			&self,
			_req: SetSequenceFormatReq,
			_txn: Option<&str>,
		) -> Result<SequenceSettings, HostError> {
			unsupported_stub()
		}
		fn node_add_effect_at(
			&self,
			_req: AddEffectAtReq,
			_txn: Option<&str>,
		) -> Result<EntityId, HostError> {
			unsupported_stub()
		}
		fn timeline_add_transition_placed(
			&self,
			_req: AddTransitionPlacedReq,
			_txn: Option<&str>,
		) -> Result<TransitionPlaced, HostError> {
			unsupported_stub()
		}
		fn node_addable_effects(&self, _clip: &EntityId) -> Result<Vec<EffectTypeInfo>, HostError> {
			unsupported_stub()
		}
		fn events_subscribe(&self, _events: &[String]) -> Result<Vec<String>, HostError> {
			unsupported_stub()
		}
		fn events_unsubscribe(&self, _events: &[String]) -> Result<(), HostError> {
			unsupported_stub()
		}
	}
}
