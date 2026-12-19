use super::*;
use quercus_engine_rs::captions::{Captions, Cue, LegacyText};
pub(crate) struct Transfer {
	pub seq: u64,
	warnings: String,
	pub doc: Captions,
	pub items: Vec<LegacyText>,
	pub error: String,
	cues: Result<Vec<Cue>, String>,
	frame: Option<i64>,
	target: Entity<ComboBox>,
	language: Entity<TextValue>,
	offset: Entity<CheckBox>,
}
impl Transfer {
	pub fn new(
		warnings: String,
		seq: u64,
		doc: Captions,
		items: Vec<LegacyText>,
		cues: Result<Vec<Cue>, String>,
		frame: Option<i64>,
		window: &mut Window,
		cx: &mut Context<Self>,
	) -> Self {
		let mut options = vec![ComboBoxOption::new(0, i18n::tr("captions.new"))];
		options.extend(doc.tracks.iter().enumerate().map(|(i, t)| {
			ComboBoxOption::new(i + 1, format!("S{} · {} ({})", i + 1, t.name, t.language))
		}));
		let target = cx.new(|cx| ComboBox::new(181, options, window, cx));
		target.update(cx, |t, cx| t.set_selected(Some(0), cx));
		cx.subscribe(&target, |this, _, _: &ComboBoxEvent, cx| {
			this.error.clear();
			cx.notify()
		})
		.detach();
		let language = text_field("und".into(), window, cx);
		cx.observe(&language, |_, _, cx| cx.notify()).detach();
		let offset = cx.new(|cx| {
			CheckBox::new(182, CheckState::Unchecked, window, cx)
				.with_label(i18n::tr("captions.playhead"))
		});
		subscribe_checkbox(&offset, cx);
		cx.observe(&offset, |_, _, cx| cx.notify()).detach();
		Self {
			warnings,
			seq,
			doc,
			items,
			cues,
			frame,
			target,
			language,
			offset,
			error: String::new(),
		}
	}
	fn destination(&self, cx: &App) -> Option<usize> {
		self.target.read(cx).selected()?.checked_sub(1)
	}
	pub fn plan(&self, cx: &App) -> Result<Captions, String> {
		let mut cues = self.cues.clone()?;
		if self.offset.read(cx).state() == CheckState::Checked {
			let delta = self.frame.unwrap_or(0);
			for c in &mut cues {
				c.start = c.start.saturating_add(delta);
				c.end = c.end.saturating_add(delta);
			}
		}
		let target = self.destination(cx).map(|i| self.doc.tracks[i].id);
		self.doc.imported(
			cues,
			target,
			self.destination(cx)
				.map(|i| self.doc.tracks[i].language.clone())
				.unwrap_or_else(|| self.language.read(cx).value(cx).trim().to_string())
				.as_str(),
		)
	}
}
impl Render for Transfer {
	fn render(&mut self, _: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
		let mut form = div()
			.flex()
			.flex_col()
			.gap_2()
			.w_full()
			.child(self.target.clone())
			.when(self.destination(cx).is_none(), |d| {
				d.child(form_row(
					cx.default_colors(),
					i18n::tr("captions.language").into(),
					self.language.clone(),
				))
			});
		if self.frame.is_some() {
			form = form.child(self.offset.clone()).child(self.warnings.clone())
		} else {
			form = form.child(i18n::tr("captions.loss"))
		}
		match self.plan(cx) {
			Ok(doc) => {
				let extra = doc.tracks.len()
					- self.doc.tracks.len()
					- usize::from(self.destination(cx).is_none());
				let cues = self.cues.as_ref().unwrap();
				form = form.child(format!(
					"{} × {} · {} +{}",
					cues.len(),
					i18n::tr("captions.cue"),
					i18n::tr("captions.spill"),
					extra
				));
				let mut preview = div()
					.id("caption-preview")
					.max_h(px(180.))
					.overflow_y_scroll();
				let index = doc
					.tracks
					.iter()
					.enumerate()
					.flat_map(|(i, t)| t.cues.iter().map(move |c| (c.id, (i, c))))
					.collect::<std::collections::HashMap<_, _>>();
				for (j, c) in cues.iter().enumerate() {
					let (i, next) = index[&c.id];
					let source = self.items.get(j).map_or_else(
						|| format!("#{}", j + 1),
						|item| format!("Text #{}  {}", item.clip, item.discarded_inputs.join(", ")),
					);
					preview = preview.child(div().child(format!(
						"{} → S{} [{}–{}) {}",
						source,
						i + 1,
						next.start,
						next.end,
						c.text
					)));
				}
				form = form.child(preview);
			}
			Err(e) => form = form.child(div().text_color(gpui_kit::rgb(0xe5484d)).child(e)),
		}
		form.child(self.error.clone())
	}
}
