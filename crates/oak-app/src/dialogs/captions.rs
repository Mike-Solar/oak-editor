use super::*;
use crate::oakui::engine::caption_key;
use quercus_engine_rs::captions::{Captions, Cue, Edit, Track};

pub(crate) struct Editor {
	seq: u64,
	doc: Captions,
	cue: Option<Cue>,
	action: Entity<ComboBox>,
	target: Entity<ComboBox>,
	name: Entity<TextValue>,
	language: Entity<TextValue>,
	text: Entity<TextValue>,
	start: Entity<TextValue>,
	end: Entity<TextValue>,
	confirm: Entity<CheckBox>,
	pub error: String,
	pub unavailable: bool,
}
impl Editor {
	pub fn new(
		seq: u64,
		doc: Captions,
		selection: Option<u64>,
		target: Option<usize>,
		frame: i64,
		window: &mut Window,
		cx: &mut Context<Self>,
	) -> Self {
		let selected = doc.tracks.iter().enumerate().find_map(|(i, t)| {
			t.cues
				.iter()
				.find(|c| Some(caption_key(c.id)) == selection)
				.map(|c| (i, c.clone()))
		});
		let index = selected.as_ref().map(|s| s.0).or(target).unwrap_or(0);
		let cue = selected.map(|s| s.1);
		let lane = doc.tracks.get(index);
		let keys = [
			"add",
			"rename",
			"duplicate",
			"up",
			"down",
			"isolate",
			"remove",
			"insert",
			"edit",
			"copy",
		];
		let action = cx.new(|cx| {
			ComboBox::new(
				171,
				keys.iter()
					.enumerate()
					.map(|(i, k)| ComboBoxOption::new(i, i18n::tr_or(&format!("captions.{k}"), k)))
					.collect(),
				window,
				cx,
			)
		});
		action.update(cx, |a, cx| {
			a.set_selected(
				Some(if cue.is_some() {
					8
				} else if lane.is_some() {
					7
				} else {
					0
				}),
				cx,
			)
		});
		cx.subscribe_in(
			&action,
			window,
			move |this, _, event: &ComboBoxEvent, window, cx| {
				let ComboBoxEvent::Selected { value } = *event;
				if !this.unavailable {
					this.error.clear();
				}
				this.confirm
					.update(cx, |c, cx| c.set_state(CheckState::Unchecked, cx));
				if value == 0 {
					this.name.update(cx, |v, cx| {
						v.set_value(format!("S{}", this.doc.tracks.len() + 1), window, cx)
					});
					this.language
						.update(cx, |v, cx| v.set_value("und", window, cx));
				}
				if value == 1 {
					this.refresh_name(window, cx)
				}
				if value >= 7 {
					let cue = this.cue.as_ref().filter(|_| value != 7);
					let start = cue.map_or(frame, |c| c.start);
					let end = cue.map_or(frame + 48, |c| c.end);
					this.start
						.update(cx, |v, cx| v.set_value(start.to_string(), window, cx));
					this.end
						.update(cx, |v, cx| v.set_value(end.to_string(), window, cx));
					this.text.update(cx, |v, cx| {
						v.set_value(cue.map_or_else(String::new, |c| c.text.clone()), window, cx)
					});
				}
				cx.notify()
			},
		)
		.detach();
		let target = cx.new(|cx| {
			ComboBox::new(
				172,
				doc.tracks
					.iter()
					.enumerate()
					.map(|(i, t)| {
						ComboBoxOption::new(i, format!("S{} · {} ({})", i + 1, t.name, t.language))
					})
					.collect(),
				window,
				cx,
			)
		});
		target.update(cx, |t, cx| t.set_selected(lane.map(|_| index), cx));
		cx.subscribe_in(&target, window, |this, _, _: &ComboBoxEvent, window, cx| {
			this.refresh_name(window, cx);
			this.confirm
				.update(cx, |c, cx| c.set_state(CheckState::Unchecked, cx));
			if !this.unavailable {
				this.error.clear();
			}
			cx.notify();
		})
		.detach();
		let confirm = cx.new(|cx| {
			CheckBox::new(173, CheckState::Unchecked, window, cx)
				.with_label(i18n::tr("captions.confirm"))
		});
		subscribe_checkbox(&confirm, cx);
		let name = text_field(
			lane.map(|t| t.name.clone()).unwrap_or_else(|| "S1".into()),
			window,
			cx,
		);
		let language = text_field(
			lane.map(|t| t.language.clone())
				.unwrap_or_else(|| "und".into()),
			window,
			cx,
		);
		let text = text_field(
			cue.as_ref().map(|c| c.text.clone()).unwrap_or_default(),
			window,
			cx,
		);
		let start = text_field(
			cue.as_ref().map_or(frame, |c| c.start).to_string(),
			window,
			cx,
		);
		let end = text_field(
			cue.as_ref().map_or(frame + 48, |c| c.end).to_string(),
			window,
			cx,
		);
		Self {
			seq,
			doc,
			cue,
			action,
			target,
			confirm,
			name,
			language,
			text,
			start,
			end,
			error: String::new(),
			unavailable: false,
		}
	}
	fn refresh_name(&self, window: &mut Window, cx: &mut Context<Self>) {
		if let Some(t) = self
			.target
			.read(cx)
			.selected()
			.and_then(|i| self.doc.tracks.get(i))
		{
			self.name
				.update(cx, |v, cx| v.set_value(t.name.clone(), window, cx));
			self.language
				.update(cx, |v, cx| v.set_value(t.language.clone(), window, cx));
		}
	}
	pub fn edit(&self, cx: &App) -> Result<(u64, Captions, Captions), String> {
		if self.unavailable {
			return Err(self.error.clone());
		}
		let value = |f: &Entity<TextValue>| f.read(cx).value(cx).to_string();
		let name = value(&self.name);
		let lang = value(&self.language);
		let action = self.action.read(cx).selected().unwrap_or(0);
		let op = if action == 0 {
			Edit::Add(Track::new(name, lang))
		} else {
			let i = self.target.read(cx).selected().ok_or("Choose a track")?;
			let id = self.doc.tracks.get(i).ok_or("Choose a track")?.id;
			match action {
				1 => Edit::Rename(id, name, lang),
				2 => Edit::Duplicate(id),
				3 => Edit::Reorder(id, i + 1),
				4 => Edit::Reorder(id, i.checked_sub(1).ok_or("Already at bottom")?),
				5 => Edit::Isolate(id),
				6 => Edit::Remove(id, self.confirm.read(cx).state() == CheckState::Checked),
				_ => {
					let start = value(&self.start)
						.parse()
						.map_err(|_| "Invalid start frame")?;
					let end = value(&self.end).parse().map_err(|_| "Invalid end frame")?;
					let text = value(&self.text);
					if text.trim().is_empty() {
						return Err("Enter subtitle text".into());
					}
					if action == 7 {
						Edit::Insert(id, Cue::new(start, end, text))
					} else {
						let mut c = self
							.cue
							.clone()
							.ok_or("Select a subtitle on the timeline")?;
						c.start = start;
						c.end = end;
						c.text = text;
						if action == 9 {
							if self
								.doc
								.tracks
								.iter()
								.any(|t| t.locked && t.cues.iter().any(|old| old.id == c.id))
							{
								return Err("Unlock the source track first".into());
							}
							c.id = quercus_engine_rs::captions::Id::new_v4();
							Edit::Insert(id, c)
						} else {
							Edit::Replace(id, c)
						}
					}
				}
			}
		};
		Ok((self.seq, self.doc.clone(), self.doc.edited(op)?))
	}
}
impl Render for Editor {
	fn render(&mut self, _window: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
		let colors = cx.default_colors().clone();
		let action = self.action.read(cx).selected().unwrap_or(0);
		let mut form = div()
			.flex()
			.flex_col()
			.gap_2()
			.w_full()
			.child(self.action.clone());
		if action != 0 {
			form = form.child(self.target.clone())
		}
		if action <= 1 {
			form = form
				.child(form_row(
					&colors,
					i18n::tr("captions.name").into(),
					self.name.clone(),
				))
				.child(form_row(
					&colors,
					i18n::tr("captions.language").into(),
					self.language.clone(),
				))
		}
		if action == 6 {
			form = form.child(self.confirm.clone())
		}
		if action >= 7 {
			form = form
				.child(form_row(
					&colors,
					i18n::tr("captions.text").into(),
					self.text.clone(),
				))
				.child(form_row(
					&colors,
					i18n::tr("captions.start").into(),
					self.start.clone(),
				))
				.child(form_row(
					&colors,
					i18n::tr("captions.end").into(),
					self.end.clone(),
				))
		}
		form.child(
			div()
				.text_color(gpui_kit::rgb(0xe5484d))
				.child(self.error.clone()),
		)
	}
}

#[gpui_kit::test]
async fn native_captions_dialog(cx: &mut gpui_kit::TestAppContext) {
	let (window, content) = super::tests::windowed_content(cx, |w, cx| {
		Editor::new(7, Captions::default(), None, None, 15, w, cx)
	});
	super::tests::update_content(cx, window, &content, |editor, _, cx| {
		let (seq, _, doc) = editor.edit(cx).unwrap();
		assert_eq!(seq, 7);
		assert_eq!(doc.tracks[0].name, "S1");
	});
	let doc = Captions {
		tracks: vec![Track::new("English", "en"), Track::new("中文", "zh")],
	};
	let (w, c) =
		super::tests::windowed_content(cx, |w, cx| Editor::new(8, doc, None, Some(1), 15, w, cx));
	super::tests::update_content(cx, w, &c, |editor, w, cx| {
		editor.text.update(cx, |v, cx| v.set_value("台词", w, cx));
		let (_, _, doc) = editor.edit(cx).unwrap();
		assert!(doc.tracks[0].cues.is_empty());
		assert_eq!(doc.tracks[1].active(15).unwrap().text, "台词");
		editor
			.confirm
			.update(cx, |c, cx| c.set_state(CheckState::Checked, cx));
		editor.target.update(cx, |t, cx| {
			t.set_selected(Some(0), cx);
			cx.emit(ComboBoxEvent::Selected { value: 0 })
		});
	});
	cx.run_until_parked();
	super::tests::update_content(cx, w, &c, |editor, _, cx| {
		assert_eq!(editor.language.read(cx).value(cx).as_ref(), "en");
		assert_eq!(editor.confirm.read(cx).state(), CheckState::Unchecked);
	});
}
