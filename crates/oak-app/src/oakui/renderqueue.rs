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

//! The batch render queue model: job states, FIFO scheduling and the
//! continuation policy, with no engine, FFmpeg or UI dependency.
//!
//! The queue owns every submitted job for its whole lifetime: finishing a
//! job records its result but never removes it, so a batch panel can show
//! the history. At most one job is [`RenderJobState::Running`] at a time.
//!
//! # Continuation policy
//!
//! A terminal job (succeeded, failed or cancelled) never blocks the queue.
//! The driver calls [`RenderQueue::start_next`], runs the returned job,
//! reports its outcome with [`RenderQueue::succeed`], [`RenderQueue::fail`]
//! or [`RenderQueue::cancel`], then calls `start_next` again: the next
//! Pending job in submission order runs. In particular a failed job is kept
//! with its error and the remaining jobs stay queued instead of being
//! discarded.

use std::fmt;

/// Identifier of a submitted job, stable for the lifetime of its queue.
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash, PartialOrd, Ord)]
pub struct RenderJobId(u64);

impl RenderJobId {
	/// The raw numeric id.
	pub fn get(self) -> u64 {
		self.0
	}
}

impl fmt::Display for RenderJobId {
	fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
		write!(f, "#{}", self.0)
	}
}

/// Lifecycle state of one queued render job.
///
/// The legal transitions are:
///
/// ```text
/// Pending -> Running -> Succeeded
///    |         |    \-> Failed
///    |         \------> Cancelled
///    \----------------> Cancelled
/// ```
#[derive(Debug, Clone, Copy, PartialEq, Eq, Hash)]
pub enum RenderJobState {
	/// Submitted and waiting for its turn; never started.
	Pending,
	/// Started; the queue has at most one job in this state.
	Running,
	/// Finished successfully.
	Succeeded,
	/// Finished with an error.
	Failed,
	/// Cancelled before or while running.
	Cancelled,
}

impl RenderJobState {
	/// Whether the job reached a terminal state.
	pub fn is_terminal(self) -> bool {
		matches!(self, Self::Succeeded | Self::Failed | Self::Cancelled)
	}
}

/// The recorded outcome of a finished job.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum RenderJobResult {
	/// The render completed.
	Succeeded,
	/// The render failed with this message.
	Failed(String),
	/// The job was cancelled; no output is trusted.
	Cancelled,
}

/// One job in the queue: its state plus progress and final result.
#[derive(Debug, Clone, PartialEq)]
pub struct RenderJob {
	id: RenderJobId,
	name: String,
	state: RenderJobState,
	progress: f32,
	result: Option<RenderJobResult>,
}

impl RenderJob {
	/// The job's stable identifier.
	pub fn id(&self) -> RenderJobId {
		self.id
	}

	/// The display name given at submission.
	pub fn name(&self) -> &str {
		&self.name
	}

	/// The current lifecycle state.
	pub fn state(&self) -> RenderJobState {
		self.state
	}

	/// Completion in `0.0..=1.0`; `1.0` once succeeded.
	pub fn progress(&self) -> f32 {
		self.progress
	}

	/// The outcome, set once the job is terminal.
	pub fn result(&self) -> Option<&RenderJobResult> {
		self.result.as_ref()
	}
}

/// Why a queue operation was rejected.
///
/// A rejected operation never changes the queue.
#[derive(Debug, Clone, PartialEq)]
pub enum RenderQueueError {
	/// No job with this id was submitted to the queue.
	UnknownJob(RenderJobId),
	/// The job is not in a state that allows the requested operation.
	InvalidTransition {
		/// The job the operation targeted.
		id: RenderJobId,
		/// The state the job was in.
		from: RenderJobState,
		/// The rejected operation.
		action: &'static str,
	},
	/// Progress must be a finite number.
	InvalidProgress(f32),
}

impl fmt::Display for RenderQueueError {
	fn fmt(&self, f: &mut fmt::Formatter<'_>) -> fmt::Result {
		match self {
			Self::UnknownJob(id) => write!(f, "unknown render job {id}"),
			Self::InvalidTransition { id, from, action } => {
				write!(f, "cannot {action} render job {id} while it is {from:?}")
			}
			Self::InvalidProgress(progress) => {
				write!(f, "invalid render progress {progress}")
			}
		}
	}
}

impl std::error::Error for RenderQueueError {}

/// A FIFO queue of render jobs with at most one running job.
///
/// Jobs keep their submission order forever; [`Self::start_next`] always
/// picks the earliest Pending one. Finished jobs stay in [`Self::jobs`] so
/// their results remain inspectable.
#[derive(Debug, Default)]
pub struct RenderQueue {
	jobs: Vec<RenderJob>,
	next_id: u64,
}

impl RenderQueue {
	/// An empty queue.
	pub fn new() -> Self {
		Self::default()
	}

	/// Appends a job at the tail of the queue and returns its id.
	pub fn submit(&mut self, name: impl Into<String>) -> RenderJobId {
		let id = RenderJobId(self.next_id);
		self.next_id += 1;
		self.jobs.push(RenderJob {
			id,
			name: name.into(),
			state: RenderJobState::Pending,
			progress: 0.0,
			result: None,
		});
		id
	}

	/// All jobs in submission order, including finished ones.
	pub fn jobs(&self) -> &[RenderJob] {
		&self.jobs
	}

	/// Number of submitted jobs, including finished ones.
	pub fn len(&self) -> usize {
		self.jobs.len()
	}

	/// Whether no job was ever submitted.
	pub fn is_empty(&self) -> bool {
		self.jobs.is_empty()
	}

	/// The job with `id`, if it was submitted.
	pub fn job(&self, id: RenderJobId) -> Option<&RenderJob> {
		self.jobs.iter().find(|job| job.id == id)
	}

	/// The job currently running, if any.
	pub fn running(&self) -> Option<&RenderJob> {
		self.jobs
			.iter()
			.find(|job| job.state == RenderJobState::Running)
	}

	/// The first job still waiting to start, in submission order.
	pub fn next_pending(&self) -> Option<&RenderJob> {
		self.jobs
			.iter()
			.find(|job| job.state == RenderJobState::Pending)
	}

	/// Starts the next Pending job in submission order.
	///
	/// Returns `None`, leaving the queue unchanged, when a job is already
	/// Running or nothing is Pending.
	pub fn start_next(&mut self) -> Option<RenderJobId> {
		if self.running().is_some() {
			return None;
		}
		let job = self
			.jobs
			.iter_mut()
			.find(|job| job.state == RenderJobState::Pending)?;
		job.state = RenderJobState::Running;
		job.progress = 0.0;
		Some(job.id)
	}

	/// Records progress for the Running job `id`.
	///
	/// The value is clamped to `0.0..=1.0`; a non-finite value is rejected.
	pub fn set_progress(&mut self, id: RenderJobId, progress: f32) -> Result<(), RenderQueueError> {
		let job = self.running_job_mut(id, "set progress")?;
		if !progress.is_finite() {
			return Err(RenderQueueError::InvalidProgress(progress));
		}
		job.progress = progress.clamp(0.0, 1.0);
		Ok(())
	}

	/// Marks the Running job `id` as Succeeded.
	pub fn succeed(&mut self, id: RenderJobId) -> Result<(), RenderQueueError> {
		self.finish(id, RenderJobResult::Succeeded, "succeed")
	}

	/// Marks the Running job `id` as Failed with `message`.
	pub fn fail(
		&mut self,
		id: RenderJobId,
		message: impl Into<String>,
	) -> Result<(), RenderQueueError> {
		self.finish(id, RenderJobResult::Failed(message.into()), "fail")
	}

	/// Cancels `id`.
	///
	/// A Pending job is marked Cancelled and can never start; a Running job
	/// is marked Cancelled, which frees the queue to advance to the next
	/// Pending job. Terminal jobs are rejected.
	pub fn cancel(&mut self, id: RenderJobId) -> Result<(), RenderQueueError> {
		let job = self
			.jobs
			.iter_mut()
			.find(|job| job.id == id)
			.ok_or(RenderQueueError::UnknownJob(id))?;
		match job.state {
			RenderJobState::Pending | RenderJobState::Running => {
				job.state = RenderJobState::Cancelled;
				job.result = Some(RenderJobResult::Cancelled);
				Ok(())
			}
			from => Err(RenderQueueError::InvalidTransition {
				id,
				from,
				action: "cancel",
			}),
		}
	}

	fn finish(
		&mut self,
		id: RenderJobId,
		result: RenderJobResult,
		action: &'static str,
	) -> Result<(), RenderQueueError> {
		let job = self.running_job_mut(id, action)?;
		job.state = match result {
			RenderJobResult::Succeeded => RenderJobState::Succeeded,
			RenderJobResult::Failed(_) => RenderJobState::Failed,
			RenderJobResult::Cancelled => RenderJobState::Cancelled,
		};
		if result == RenderJobResult::Succeeded {
			job.progress = 1.0;
		}
		job.result = Some(result);
		Ok(())
	}

	fn running_job_mut(
		&mut self,
		id: RenderJobId,
		action: &'static str,
	) -> Result<&mut RenderJob, RenderQueueError> {
		let job = self
			.jobs
			.iter_mut()
			.find(|job| job.id == id)
			.ok_or(RenderQueueError::UnknownJob(id))?;
		if job.state != RenderJobState::Running {
			return Err(RenderQueueError::InvalidTransition {
				id,
				from: job.state,
				action,
			});
		}
		Ok(job)
	}
}

#[cfg(test)]
mod tests {
	use super::*;

	fn queued(names: &[&str]) -> (RenderQueue, Vec<RenderJobId>) {
		let mut queue = RenderQueue::new();
		let ids = names.iter().map(|name| queue.submit(*name)).collect();
		(queue, ids)
	}

	#[test]
	fn three_jobs_start_in_submission_order() {
		let (mut queue, ids) = queued(&["a", "b", "c"]);
		for id in &ids {
			assert_eq!(queue.start_next(), Some(*id));
			assert_eq!(queue.job(*id).unwrap().state(), RenderJobState::Running);
			queue.succeed(*id).unwrap();
		}
		assert_eq!(queue.start_next(), None);
		let states: Vec<_> = queue.jobs().iter().map(|job| job.state()).collect();
		assert_eq!(states, [RenderJobState::Succeeded; 3]);
	}

	#[test]
	fn cancelled_pending_job_never_starts() {
		let (mut queue, ids) = queued(&["a", "b"]);
		queue.cancel(ids[0]).unwrap();
		assert_eq!(queue.start_next(), Some(ids[1]));
		assert_eq!(
			queue.job(ids[0]).unwrap().state(),
			RenderJobState::Cancelled
		);
		queue.succeed(ids[1]).unwrap();
		assert_eq!(queue.start_next(), None);
		assert_eq!(
			queue.job(ids[0]).unwrap().state(),
			RenderJobState::Cancelled
		);
		assert_eq!(
			queue.job(ids[0]).unwrap().result(),
			Some(&RenderJobResult::Cancelled)
		);
	}

	#[test]
	fn cancelling_the_running_job_advances_to_the_next() {
		let (mut queue, ids) = queued(&["a", "b"]);
		assert_eq!(queue.start_next(), Some(ids[0]));
		queue.cancel(ids[0]).unwrap();
		assert_eq!(queue.running(), None);
		assert_eq!(
			queue.job(ids[0]).unwrap().result(),
			Some(&RenderJobResult::Cancelled)
		);
		assert_eq!(queue.start_next(), Some(ids[1]));
		assert_eq!(queue.running().unwrap().id(), ids[1]);
	}

	#[test]
	fn failed_job_keeps_the_rest_of_the_queue() {
		let (mut queue, ids) = queued(&["a", "b", "c"]);
		assert_eq!(queue.start_next(), Some(ids[0]));
		queue.fail(ids[0], "encoder exploded").unwrap();
		assert_eq!(queue.job(ids[0]).unwrap().state(), RenderJobState::Failed);
		assert_eq!(
			queue.job(ids[0]).unwrap().result(),
			Some(&RenderJobResult::Failed("encoder exploded".into()))
		);
		assert_eq!(queue.start_next(), Some(ids[1]));
		queue.succeed(ids[1]).unwrap();
		assert_eq!(queue.start_next(), Some(ids[2]));
		queue.succeed(ids[2]).unwrap();
		assert_eq!(queue.len(), 3);
		assert_eq!(queue.start_next(), None);
	}

	#[test]
	fn invalid_transitions_are_rejected_without_changing_the_queue() {
		let (mut queue, ids) = queued(&["a", "b"]);
		let before_pending = queue.jobs().to_vec();
		assert!(matches!(
			queue.succeed(ids[0]),
			Err(RenderQueueError::InvalidTransition { .. })
		));
		assert!(matches!(
			queue.fail(ids[0], "no"),
			Err(RenderQueueError::InvalidTransition { .. })
		));
		assert!(matches!(
			queue.set_progress(ids[0], 0.5),
			Err(RenderQueueError::InvalidTransition { .. })
		));
		let unknown = RenderJobId(99);
		assert_eq!(
			queue.succeed(unknown),
			Err(RenderQueueError::UnknownJob(unknown))
		);
		assert_eq!(
			queue.fail(unknown, "nope"),
			Err(RenderQueueError::UnknownJob(unknown))
		);
		assert_eq!(
			queue.cancel(unknown),
			Err(RenderQueueError::UnknownJob(unknown))
		);
		assert_eq!(
			queue.set_progress(unknown, 0.5),
			Err(RenderQueueError::UnknownJob(unknown))
		);
		assert_eq!(queue.jobs(), before_pending.as_slice());

		assert_eq!(queue.start_next(), Some(ids[0]));
		assert_eq!(queue.start_next(), None);
		assert_eq!(queue.running().unwrap().id(), ids[0]);
		queue.succeed(ids[0]).unwrap();
		let before_succeeded = queue.jobs().to_vec();
		assert!(matches!(
			queue.cancel(ids[0]),
			Err(RenderQueueError::InvalidTransition { .. })
		));
		assert!(matches!(
			queue.succeed(ids[0]),
			Err(RenderQueueError::InvalidTransition { .. })
		));
		assert!(matches!(
			queue.fail(ids[0], "late"),
			Err(RenderQueueError::InvalidTransition { .. })
		));
		assert!(matches!(
			queue.set_progress(ids[0], 0.2),
			Err(RenderQueueError::InvalidTransition { .. })
		));
		assert_eq!(queue.jobs(), before_succeeded.as_slice());
	}

	#[test]
	fn progress_and_results_are_stored_per_job() {
		let (mut queue, ids) = queued(&["a", "b"]);
		queue.start_next();
		queue.set_progress(ids[0], 0.25).unwrap();
		assert_eq!(queue.job(ids[0]).unwrap().progress(), 0.25);
		queue.set_progress(ids[0], 4.0).unwrap();
		assert_eq!(queue.job(ids[0]).unwrap().progress(), 1.0);
		queue.set_progress(ids[0], -1.0).unwrap();
		assert_eq!(queue.job(ids[0]).unwrap().progress(), 0.0);
		assert!(matches!(
			queue.set_progress(ids[0], f32::NAN),
			Err(RenderQueueError::InvalidProgress(_))
		));
		assert!(matches!(
			queue.set_progress(ids[1], 0.5),
			Err(RenderQueueError::InvalidTransition { .. })
		));
		queue.fail(ids[0], "boom").unwrap();
		assert_eq!(
			queue.job(ids[0]).unwrap().result(),
			Some(&RenderJobResult::Failed("boom".into()))
		);
		assert_eq!(queue.job(ids[1]).unwrap().progress(), 0.0);
		assert_eq!(queue.job(ids[1]).unwrap().result(), None);
	}

	#[test]
	fn success_records_full_progress_and_result() {
		let (mut queue, ids) = queued(&["a"]);
		queue.start_next();
		queue.set_progress(ids[0], 0.5).unwrap();
		queue.succeed(ids[0]).unwrap();
		let job = queue.job(ids[0]).unwrap();
		assert_eq!(job.state(), RenderJobState::Succeeded);
		assert_eq!(job.progress(), 1.0);
		assert_eq!(job.result(), Some(&RenderJobResult::Succeeded));
	}

	#[test]
	fn terminal_states_reject_all_mutations_and_preserve_snapshot() {
		let (mut queue, ids) = queued(&["ok", "bad", "stop"]);

		assert_eq!(queue.start_next(), Some(ids[0]));
		queue.succeed(ids[0]).unwrap();

		assert_eq!(queue.start_next(), Some(ids[1]));
		queue.set_progress(ids[1], 0.3).unwrap();
		queue.fail(ids[1], "io error").unwrap();

		assert_eq!(queue.start_next(), Some(ids[2]));
		queue.set_progress(ids[2], 0.7).unwrap();
		queue.cancel(ids[2]).unwrap();

		assert_eq!(queue.job(ids[1]).unwrap().progress(), 0.3);
		assert_eq!(queue.job(ids[2]).unwrap().progress(), 0.7);
		assert!(queue.jobs().iter().all(|job| job.state().is_terminal()));

		let before = queue.jobs().to_vec();
		for (id, expected_state) in [
			(ids[0], RenderJobState::Succeeded),
			(ids[1], RenderJobState::Failed),
			(ids[2], RenderJobState::Cancelled),
		] {
			assert!(matches!(
				queue.cancel(id),
				Err(RenderQueueError::InvalidTransition { id: err_id, from, .. })
					if err_id == id && from == expected_state
			));
			assert!(matches!(
				queue.succeed(id),
				Err(RenderQueueError::InvalidTransition { id: err_id, from, .. })
					if err_id == id && from == expected_state
			));
			assert!(matches!(
				queue.fail(id, "again"),
				Err(RenderQueueError::InvalidTransition { id: err_id, from, .. })
					if err_id == id && from == expected_state
			));
			assert!(matches!(
				queue.set_progress(id, 0.9),
				Err(RenderQueueError::InvalidTransition { id: err_id, from, .. })
					if err_id == id && from == expected_state
			));
		}
		assert_eq!(queue.jobs(), before.as_slice());
	}

	#[test]
	fn late_events_for_cancelled_job_do_not_affect_next_running_job() {
		let (mut queue, ids) = queued(&["first", "second"]);
		assert_eq!(queue.start_next(), Some(ids[0]));
		queue.set_progress(ids[0], 0.4).unwrap();
		queue.cancel(ids[0]).unwrap();

		assert_eq!(queue.start_next(), Some(ids[1]));
		queue.set_progress(ids[1], 0.6).unwrap();

		let before = queue.jobs().to_vec();
		assert!(matches!(
			queue.set_progress(ids[0], 0.9),
			Err(RenderQueueError::InvalidTransition {
				id,
				from: RenderJobState::Cancelled,
				..
			}) if id == ids[0]
		));
		assert!(matches!(
			queue.succeed(ids[0]),
			Err(RenderQueueError::InvalidTransition {
				id,
				from: RenderJobState::Cancelled,
				..
			}) if id == ids[0]
		));
		assert!(matches!(
			queue.fail(ids[0], "late failure"),
			Err(RenderQueueError::InvalidTransition {
				id,
				from: RenderJobState::Cancelled,
				..
			}) if id == ids[0]
		));
		assert!(matches!(
			queue.cancel(ids[0]),
			Err(RenderQueueError::InvalidTransition {
				id,
				from: RenderJobState::Cancelled,
				..
			}) if id == ids[0]
		));
		assert_eq!(queue.jobs(), before.as_slice());
		assert_eq!(queue.running().unwrap().id(), ids[1]);
		assert_eq!(queue.running().unwrap().progress(), 0.6);
	}

	#[test]
	fn non_finite_progress_is_rejected_without_changing_existing_progress() {
		let (mut queue, ids) = queued(&["a"]);
		queue.start_next();
		queue.set_progress(ids[0], 0.42).unwrap();
		let before = queue.jobs().to_vec();
		for invalid in [f32::NAN, f32::INFINITY, f32::NEG_INFINITY] {
			assert!(matches!(
				queue.set_progress(ids[0], invalid),
				Err(RenderQueueError::InvalidProgress(_))
			));
		}
		assert_eq!(queue.jobs(), before.as_slice());
	}
}
