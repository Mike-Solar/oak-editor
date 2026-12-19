//! Explicit, cancellable caption providers. Speech runs on local PCM only.
use quercus_engine_rs::{
	captions::{self, Id},
	task::{Task, TaskState},
};
use std::{
	collections::HashMap,
	io::Write,
	process::{Command, Stdio},
	sync::{
		Arc,
		atomic::{AtomicBool, AtomicUsize, Ordering},
	},
	time::Duration,
};
pub type Replies = HashMap<Id, String>;
#[derive(Default, Clone)]
pub struct Control {
	pub cancelled: Arc<AtomicBool>,
	pub progress: Arc<AtomicUsize>,
}
impl Control {
	pub fn cancel(&self) {
		self.cancelled.store(true, Ordering::Release)
	}
	pub fn check(&self) -> Result<(), String> {
		if self.cancelled.load(Ordering::Acquire) {
			Err("Cancelled".into())
		} else {
			Ok(())
		}
	}
	fn progress(&self, n: usize) {
		self.progress.store(n, Ordering::Relaxed)
	}
}
pub fn recognize(
	job: Task,
	range: (i64, i64),
	tb: (i64, i64),
	model: String,
	lang: String,
	ctl: Control,
) -> Result<String, String> {
	while matches!(job.state(), TaskState::Running) {
		if ctl.check().is_err() {
			job.cancel();
			return Err("Cancelled".into());
		}
		ctl.progress((job.progress() * 40.) as usize);
		std::thread::sleep(Duration::from_millis(50))
	}
	if !job.wait() {
		return Err(format!("Mix failed {}", job.error()));
	}
	let audio = job.take_audio().ok_or("No audio mix")?;
	let info = audio.info();
	if info.sample_rate != 16000 || info.channel_count != 1 {
		return Err("Expected mono at 16 kHz".into());
	}
	speech(&audio.samples(), range, tb, &model, &lang, ctl)
}
fn speech(
	data: &[f32],
	range: (i64, i64),
	tb: (i64, i64),
	model: &str,
	lang: &str,
	ctl: Control,
) -> Result<String, String> {
	ctl.check()?;
	if !data.iter().any(|x| x.abs() > 0.0001) {
		return Err("Silent mix".into());
	}
	let dir = tempfile::tempdir().map_err(|e| e.to_string())?;
	let path = dir.path().join("speech.wav");
	let size = u32::try_from(data.len() * 2 + 36).map_err(|_| "Range too long")?;
	let mut header = Vec::from(*b"RIFF");
	header.extend(size.to_le_bytes());
	header.extend(*b"WAVEfmt ");
	for n in [16u32, 65537, 16000, 32000, 1048578] {
		header.extend(n.to_le_bytes())
	}
	header.extend(*b"data");
	header.extend((size - 36).to_le_bytes());
	let mut file =
		std::io::BufWriter::new(std::fs::File::create(&path).map_err(|e| e.to_string())?);
	file.write_all(&header).map_err(|e| e.to_string())?;
	for chunk in data.chunks(16000) {
		ctl.check()?;
		for x in chunk {
			file.write_all(&((x.clamp(-1., 1.) * 32767.) as i16).to_le_bytes())
				.map_err(|e| e.to_string())?
		}
	}
	file.flush().map_err(|e| e.to_string())?;
	drop(file);
	ctl.progress(45);
	let out = dir.path().join("review");
	let mut child = Command::new("whisper-cli")
		.args(["-m", model, "-l", lang, "-oj", "-ml", "1", "-sow", "-of"])
		.arg(&out)
		.arg("-f")
		.arg(&path)
		.stdin(Stdio::null())
		.stdout(Stdio::null())
		.stderr(Stdio::null())
		.spawn()
		.map_err(|e| format!("whisper-cli {e}"))?;
	loop {
		if ctl.check().is_err() {
			let _ = child.kill();
			let _ = child.wait();
			return Err("Cancelled".into());
		}
		if let Some(status) = child.try_wait().map_err(|e| e.to_string())? {
			if !status.success() {
				return Err(format!("whisper-cli {status}"));
			}
			break;
		}
		std::thread::sleep(Duration::from_millis(80));
	}
	ctl.check()?;
	ctl.progress(100);
	captions::transcript(
		&std::fs::read(out.with_extension("json")).map_err(|e| e.to_string())?,
		range,
		tb,
	)
}
/// Only plain text runs are sent. Speaker prefixes and tags are copied verbatim.
fn translate_line(
	line: &str,
	mut translate: impl FnMut(&str) -> Result<String, String>,
) -> Result<String, String> {
	let mut result = String::new();
	let mut rest = line;
	if let Some((p, s)) = line.split_once(':') {
		if p.len() <= 48 {
			result.push_str(p);
			result.push(':');
			rest = s
		}
	}
	while !rest.is_empty() {
		if rest.starts_with(['<', '[', '{']) {
			let end = match rest.as_bytes()[0] {
				b'<' => '>',
				b'[' => ']',
				_ => '}',
			};
			let n = rest.find(end).ok_or("Incomplete markup")? + 1;
			result.push_str(&rest[..n]);
			rest = &rest[n..];
			continue;
		}
		let n = rest.find(['<', '[', '{']).unwrap_or(rest.len());
		let run = &rest[..n];
		let trimmed = run.trim();
		if trimmed.is_empty() {
			result.push_str(run)
		} else {
			let value = translate(trimmed)?;
			if value.trim().is_empty() {
				return Err("Empty translation".into());
			}
			result.push_str(&run.replacen(trimmed, value.trim(), 1))
		}
		rest = &rest[n..];
	}
	Ok(result)
}
pub fn translate(
	rows: Vec<(Id, String)>,
	endpoint: String,
	source: String,
	target: String,
	ctl: Control,
) -> Result<Replies, String> {
	if !endpoint.starts_with("https://") && !endpoint.starts_with("http://127.0.0.1:") {
		return Err("Use HTTPS or local LibreTranslate".into());
	}
	let agent: ureq::Agent = ureq::Agent::config_builder()
		.max_redirects(0)
		.timeout_global(Some(Duration::from_secs(12)))
		.build()
		.into();
	let mut replies = Replies::new();
	let mut failure = None;
	let total = rows.len();
	for (i, (id, text)) in rows.into_iter().enumerate() {
		ctl.check()?;
		let result =
			text.split('\n')
				.map(|s| {
					translate_line(s, |q| {
						ctl.check()?;
						let body = serde_json::json!({"q":q,"source":source,"target":target,"format":"text"});
						let mut reply = agent
							.post(&endpoint)
							.header("Content-Type", "application/json")
							.send(body.to_string())
							.map_err(|e| e.to_string())?;
						let bytes = reply
							.body_mut()
							.with_config()
							.limit(1024 * 1024)
							.read_to_vec()
							.map_err(|e| e.to_string())?;
						let obj: serde_json::Value =
							serde_json::from_slice(&bytes).map_err(|e| e.to_string())?;
						obj["translatedText"]
							.as_str()
							.map(str::to_owned)
							.ok_or("No translated text".into())
					})
				})
				.collect::<Result<Vec<_>, String>>();
		if let Err(e) = &result {
			failure = Some(e.clone())
		}
		if let Ok(values) = result {
			replies.insert(id, values.join("\n"));
		}
		ctl.progress((i + 1) * 100 / total);
	}
	ctl.check()?;
	if replies.is_empty() {
		return Err(failure.unwrap_or_else(|| "No untranslated rows".into()));
	}
	Ok(replies)
}
#[test]
fn native_captions_provider() {
	assert_eq!(
		translate_line("Ada: [music] <b>Hello</b>", |_| Ok("你好".into())).unwrap(),
		"Ada: [music] <b>你好</b>"
	);
	let c = Control::default();
	c.cancel();
	assert!(
		translate(
			vec![],
			"https://example.invalid".into(),
			"en".into(),
			"zh".into(),
			c
		)
		.is_err()
	);
	assert!(speech(&[0.; 16], (0, 24), (1, 24), "", "en", Control::default()).is_err());
	if let (Ok(path), Ok(model)) = (
		std::env::var("OAK_TEST_WAV"),
		std::env::var("OAK_TEST_MODEL"),
	) {
		use quercus_engine_rs::{
			edit::EditCommand,
			editor::{EditorSession, TrackKind},
			render, task,
			types::{Rational, TimeRange},
		};
		let _guard = crate::oakui::graphops::test_lock();
		render::manager_init(render::RenderBackend::Threads);
		let session = EditorSession::new().unwrap();
		let seq = session.create_sequence("Voice").unwrap();
		let p = session.project();
		assert!(p.sequence_set_video_params(seq, 320, 180, 25, 1));
		let footage = p.import_footage(&path).unwrap();
		session
			.execute(EditCommand::PlaceFootageClip {
				footage,
				kind: TrackKind::Audio,
				track_index: 0,
				in_ts: 25,
				out_ts: 123,
				media_in_ts: 1,
			})
			.unwrap();
		let task = task::render_audio(
			&p,
			seq,
			TimeRange::new(Rational::new(1, 1), Rational::new(123, 25)),
			16000,
			4,
		)
		.unwrap();
		let result = recognize(
			task,
			(25, 123),
			(1, 25),
			model,
			"en".into(),
			Control::default(),
		)
		.unwrap();
		assert!(result.to_lowercase().contains("test"), "{result}");
	}
}

#[test]
fn native_captions_batch_http() {
	use std::io::Read;
	let listener = std::net::TcpListener::bind(("127.0.0.1", 0)).unwrap();
	let address = format!("http://{}/translate", listener.local_addr().unwrap());
	let serve = std::thread::spawn(move || {
		for body in [r#"{"translatedText":"مرحبا 12"}"#, "{}"] {
			let (mut s, _) = listener.accept().unwrap();
			s.set_read_timeout(Some(Duration::from_secs(3))).unwrap();
			let mut buf = [0; 8192];
			let mut size = 0;
			while !String::from_utf8_lossy(&buf[..size]).contains("target") {
				let n = s.read(&mut buf[size..]).unwrap();
				assert!(n > 0);
				size += n;
			}
			assert!(!String::from_utf8_lossy(&buf[..size]).contains("Ada:"));
			write!(
				s,
				"HTTP/1.1 200 OK\r\nContent-Length: {}\r\nConnection: close\r\n\r\n{}",
				body.len(),
				body
			)
			.unwrap();
		}
	});
	let a = Id::new_v4();
	let b = Id::new_v4();
	let replies = translate(
		vec![(a, "Ada: <i>hello</i>".into()), (b, "missing".into())],
		address,
		"en".into(),
		"ar".into(),
		Control::default(),
	)
	.unwrap();
	serve.join().unwrap();
	assert_eq!(replies[&a], "Ada: <i>مرحبا 12</i>");
	assert!(!replies.contains_key(&b));
}
