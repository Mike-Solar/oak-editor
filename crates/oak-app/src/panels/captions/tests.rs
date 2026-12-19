use super::*;
#[test]
fn native_captions_follow_benchmark() {
	use quercus_engine_rs::captions::{Cue, Track};
	let mut doc = Captions::default();
	for lang in ["zh", "ar"] {
		let mut t = Track::new(lang, lang);
		t.visible = lang == "zh";
		for n in 0..5000 {
			t.cues.push(Cue::new(n * 5, n * 5 + 4, "👩‍💻你好\nسلام"))
		}
		doc.tracks.push(t)
	}
	let list = Index::build(&doc, "", "你好");
	assert_eq!(list.rows.len(), 10000);
	let handle = UniformListScrollHandle::new();
	let start = std::time::Instant::now();
	for frame in 0..25000 {
		handle.scroll_to_item(list.follow(frame).unwrap(), ScrollStrategy::Center);
		assert_eq!(list.follow(frame), Some((frame / 5 * 2) as usize))
	}
	eprintln!("25k playback lookups over 10k cues {:?}", start.elapsed());
	assert_eq!(Index::build(&doc, "ar", "سلام").rows.len(), 5000);
}
#[gpui_kit::test]
async fn native_captions_panel_workflow(cx: &mut gpui_kit::TestAppContext) {
	use crate::oakui::{EngineGateway, RealEngine};
	use quercus_engine_rs::captions::Cue;
	let _guard = crate::oakui::graphops::test_lock();
	cx.update(|cx| {
		gpui_kit::init(cx);
		cx.init_colors();
	});
	let window = cx.open_window(gpui_kit::size(px(520.), px(760.)), |w, cx| {
		let engine = cx.new(RealEngine::create);
		engine.update(cx, |e, cx| {
			e.new_project(cx);
			let old = e.captions().unwrap();
			let mut d = old
				.imported(
					vec![Cue::new(2, 32, "你好👋"), Cue::new(2, 32, "Hi")],
					None,
					"zh",
				)
				.unwrap();
			d.tracks[1].language = "en".into();
			e.replace_captions(e.current_sequence_id().unwrap(), &old, &d, cx)
				.unwrap();
		});
		CaptionsPanel::new(engine, w, cx)
	});
	cx.run_until_parked();
	let panel = window.root(cx).unwrap();
	cx.update_window(window.into(), |_, w, app| {
		panel.update(app, |p, cx| {
			p.refresh(w, cx);
			p.choose(0, false, w, cx);
			p.choose(1, true, w, cx);
			p.set(6, "4".into(), w, cx);
			p.action("offset", w, cx).unwrap();
			assert_eq!(p.engine.read(cx).captions().unwrap().end(), 36);
			p.engine.update(cx, |e, cx| {
				e.undo(cx);
				assert_eq!(e.captions().unwrap().end(), 32);
				e.redo(cx);
				assert_eq!(e.captions().unwrap().end(), 36);
				e.undo(cx);
			});
			p.refresh(w, cx);
			p.choose(0, false, w, cx);
			p.text.update(cx, |t, cx| {
				use gpui_kit::EntityInputHandler;
				t.replace_and_mark_text_in_range(Some(0..4), "zhong", None, w, cx);
				t.replace_text_in_range(None, "中文🙂\n第二行", w, cx)
			});
			p.action("apply", w, cx).unwrap();
			assert_eq!(
				p.engine.read(cx).captions().unwrap().tracks[0].cues[0].text,
				"中文🙂\n第二行"
			);
			let path =
				std::env::temp_dir().join(format!("caption-panel-{}.ove", std::process::id()));
			p.engine
				.update(cx, |e, cx| e.export_project_path(path.clone(), cx))
				.unwrap();
			let saved =
				quercus_engine_rs::editor::EditorSession::open(path.to_str().unwrap()).unwrap();
			assert_eq!(
				saved.captions(saved.snapshot().sequences[0].id).unwrap(),
				p.engine.read(cx).captions().unwrap()
			);
			std::fs::remove_file(path).unwrap();
			p.refresh(w, cx);
			p.choose(0, false, w, cx);
			p.action("audit", w, cx).unwrap();
			assert_eq!(p.tools.tab, "audit");
			p.tools.put("columns", "2", w, cx);
			p.action("inspect", w, cx).unwrap();
			assert!(
				p.tools
					.report
					.as_ref()
					.unwrap()
					.iter()
					.any(|r| r.code == "columns")
			);
			p.action("reflow", w, cx).unwrap();
			assert_ne!(p.pending.as_ref(), Some(&p.doc));
			p.action("reset", w, cx).unwrap();
			p.tools.put("spacing", "0.2", w, cx);
			p.action("track", w, cx).unwrap();
			p.refresh(w, cx);
			assert!(p.tools.report.is_none());
			p.action("audit", w, cx).unwrap();
			p.choose(0, false, w, cx);
			p.tools.put("name", "Dialogue", w, cx);
			p.action("save", w, cx).unwrap();
			p.refresh(w, cx);
			assert_eq!(p.doc.tracks[0].link.as_deref(), Some("Dialogue"));
			p.action("detach", w, cx).unwrap();
			p.refresh(w, cx);
			assert!(p.doc.tracks[0].link.is_none());
			p.tools.put("name", "Dialogue", w, cx);
			p.action("link", w, cx).unwrap();
			p.refresh(w, cx);
			assert_eq!(p.doc.tracks[0].link.as_deref(), Some("Dialogue"));
			p.action("translate", w, cx).unwrap();
			assert_eq!(p.tools.tab, "translate");
			p.tools.put("lang", "fr", w, cx);
			p.action("duplicate", w, cx).unwrap();
			p.refresh(w, cx);
			assert!(p.doc.tracks.last().unwrap().cues[0].source.is_some());
			p.engine.update(cx, |e, cx| e.undo(cx));
			p.refresh(w, cx);
			p.engine
				.update(cx, |e, cx| e.set_workarea_preview(Frame(4), Frame(48), cx));
			p.action("speech", w, cx).unwrap();
			assert_eq!(p.tools.tab, "speech");
			p.studio.speech.update(cx, |s, cx| {
				s.set_value("5 12 | | one\n14 20 | | two", w, cx)
			});
			p.tools.put("columns", "32", w, cx);
			p.action("generate", w, cx).unwrap();
			p.refresh(w, cx);
			assert_eq!(p.doc.tracks.last().unwrap().cues[0].words.len(), 2);
			p.engine.update(cx, |e, cx| e.undo(cx));
			p.refresh(w, cx);
			assert!(p.action("generate", w, cx).is_err());
			p.action("speech", w, cx).unwrap();
			let mut large = p.doc.clone();
			for t in &mut large.tracks {
				t.cues = (0..5000)
					.map(|i| Cue::new(i * 5, i * 5 + 4, "字幕"))
					.collect();
			}
			p.commit(large, cx).unwrap();
			p.refresh(w, cx);
			let ptr = p.index.rows.as_ptr();
			for _ in 0..100 {
				p.refresh(w, cx);
				assert_eq!(ptr, p.index.rows.as_ptr())
			}
		})
	})
	.unwrap();

	let start = std::time::Instant::now();
	let engine = cx.update(|app| panel.read(app).engine.clone());
	let ptr = cx.update(|app| panel.read(app).index.rows.as_ptr());
	for i in [0, 123, 2345, 4999, 50] {
		cx.update_window(window.into(), |_, w, app| {
			engine.update(app, |e, cx| {
				e.request_frame(Monitor::Program, Frame(i * 5), cx)
			});
			panel.update(app, |_, cx| cx.notify());
			w.draw(app).clear(app);
			let p = panel.read(app);
			assert_eq!(p.last, Some(2 * i as usize));
			assert_eq!(ptr, p.index.rows.as_ptr());
		})
		.unwrap();
	}
	eprintln!("10k mounted subtitle rows: {:?}", start.elapsed());
}
