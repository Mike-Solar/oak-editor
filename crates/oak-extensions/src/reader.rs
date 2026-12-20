//! Private stdio connection to the NativeAOT editor. The existing OPP host
//! retains manifest validation, process lifecycle, framing and heartbeats.
use oak_extensions::protocol::{
	FramedReader, INVALID_STATE, Message, Request, Response, encode_line,
};
use oak_extensions::{LifecycleConfig, Manifest, PluginHost, PluginState};
use std::io::{self, Write};
use std::path::PathBuf;
use std::sync::Arc;
use std::sync::mpsc::{self, Sender};
use std::thread;
use std::time::Duration;

fn main() -> Result<(), Box<dyn std::error::Error>> {
	let path =
		PathBuf::from(std::env::args_os().nth(1).ok_or("expected plugin.toml")?).canonicalize()?;
	let mut manifest = Manifest::load(&path)?;
	let edits = std::env::args_os()
		.nth(2)
		.is_some_and(|s| s == "--allow-timeline");
	// A write session cannot survive a plugin restart. EOF aborts its open group.
	if edits {
		manifest.restart.max = 0;
	}
	let timeout = if edits { 65 } else { 4 };
	manifest
		.process
		.env_passthrough
		.retain(|s| matches!(s.as_str(), "HOME" | "PATH"));
	if !manifest.panels.is_empty() {
		return Err("panel extensions unavailable in the read-only host".into());
	}

	let (done, closed) = mpsc::channel();
	let (tx, answers) = mpsc::sync_channel(0);
	let eof = done.clone();
	thread::spawn(move || {
		let mut reader = FramedReader::new(io::stdin());
		while let Ok(Some(Message::Response(answer))) = reader.read_message() {
			if tx.send(answer).is_err() {
				break;
			}
		}
		let _ = eof.send(());
	});
	let (calls, pending) = mpsc::sync_channel::<(Request, Sender<Response>)>(1);
	thread::spawn(move || {
		let mut writer = io::stdout().lock();
		while let Ok((request, reply)) = pending.recv() {
			let Ok(frame) = encode_line(&request) else {
				break;
			};
			if writer
				.write_all(&frame)
				.and_then(|_| writer.flush())
				.is_err()
			{
				break;
			}
			let Ok(response) = answers.recv_timeout(Duration::from_secs(timeout)) else {
				break;
			};
			if response.id != request.id || reply.send(response).is_err() {
				break;
			}
		}
		let _ = done.send(());
	});
	let read = Arc::new(move |request: &Request| {
		let (tx, rx) = mpsc::channel();
		calls
			.try_send((request.clone(), tx))
			.ok()
			.and_then(|_| rx.recv_timeout(Duration::from_secs(timeout + 1)).ok())
			.unwrap_or_else(|| {
				Response::failure(request.id.clone(), INVALID_STATE, "editor unavailable")
			})
	});
	let host = PluginHost::start_with_editor(
		manifest,
		path.parent().ok_or("manifest directory")?,
		LifecycleConfig::default(),
		Some(read),
		edits,
	)?;
	while !host.state().is_terminal() {
		if closed.recv_timeout(Duration::from_millis(100)).is_ok() {
			host.shutdown("app_quit");
			host.wait_terminal(Duration::from_secs(5));
			break;
		}
	}
	if host.state() == PluginState::Failed {
		return Err(format!("{:?}", host.failure()).into());
	}
	Ok(())
}
