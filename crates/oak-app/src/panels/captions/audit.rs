use super::*;
const KEYS: [&str; 7] = [
	"columns", "lines", "minimum", "maximum", "minGap", "safe", "cps",
];
impl<E: AppEngine> CaptionsPanel<E> {
	pub(super) fn refresh_report(&mut self, cx: &App) {
		let r = self.engine.read(cx).workarea().map(|(a, b)| (a.0, b.0));
		if r != self.tools.range
			|| self.tools.report.is_some()
				&& KEYS
					.iter()
					.zip(&self.tools.rules)
					.any(|(k, v)| self.tools.get(k, cx) != *v)
		{
			self.tools.report = None
		}
		self.tools.range = r;
	}
	pub(super) fn inspect(&mut self, k: &str, cx: &mut Context<Self>) -> Result<(), String> {
		let v = |k| {
			self.tools
				.get(k, cx)
				.parse::<i64>()
				.map_err(|_| format!("Invalid {k}"))
		};
		let columns = usize::try_from(v("columns")?).map_err(|_| "Invalid width")?;
		if k == "reflow" {
			let id = self.current.ok_or("Select a cue")?;
			let (i, j) = self.doc.locate(id).ok_or("Missing cue")?;
			let d = self.doc.reflow(id, columns)?;
			self.message = format!(
				"{} → {}",
				self.doc.tracks[i].cues[j].text, d.tracks[i].cues[j].text
			);
			self.pending = Some(d);
			return Ok(());
		}
		let rules = quercus_engine_rs::captions::Rules {
			columns,
			lines: v("lines")?.try_into().map_err(|_| "Invalid lines")?,
			minimum: v("minimum")?,
			maximum: v("maximum")?,
			gap: v("minGap")?,
			safe: v("safe")? as f64 / 100.,
			speed: self
				.tools
				.get("cps", cx)
				.parse()
				.map_err(|_| "Invalid CPS")?,
		};
		let e = self.engine.read(cx);
		self.tools.rules = KEYS.iter().map(|k| self.tools.get(k, cx)).collect();
		self.tools.page = 0;
		self.tools.report = Some(self.doc.audit(
			e.sequence_time_base(),
			self.tools.range,
			rules,
			|i, t| e.caption_metrics(i, t),
		)?);
		Ok(())
	}
	pub(super) fn report_view(&self, mut d: gpui_kit::Div, cx: &Context<Self>) -> gpui_kit::Div {
		for k in KEYS {
			d = d.child(self.tool_field(k, cx))
		}
		d = d
			.child(self.button("inspect", false, cx))
			.child(self.button("reflow", false, cx))
			.child(self.tool_field("issueFilter", cx));
		let Some(rows) = &self.tools.report else {
			return d;
		};
		let f = self.tools.get("issueFilter", cx).to_lowercase();
		let visible = self
			.index
			.rows
			.iter()
			.map(|&(i, j)| self.doc.tracks[i].cues[j].id)
			.collect::<HashSet<_>>();
		let filtered = rows
			.iter()
			.enumerate()
			.filter(|(_, r)| visible.contains(&r.id))
			.filter(|(_, r)| {
				f.is_empty()
					|| format!(
						"{} {} {}",
						r.track,
						r.code,
						crate::i18n::tr_or(&format!("captions.{}", r.code), r.code)
					)
					.to_lowercase()
					.contains(&f)
			})
			.collect::<Vec<_>>();
		let pages = filtered.len().div_ceil(100).max(1);
		let page = self.tools.page.min(pages - 1);
		d = d.child(
			div()
				.flex()
				.child(self.button("⏮", false, cx))
				.child(format!("⚠ {}  {}/{}", filtered.len(), page + 1, pages))
				.child(self.button("⏭", false, cx)),
		);
		for (n, r) in filtered.into_iter().skip(page * 100).take(100) {
			let id = r.id;
			let name = format!(
				"{} {} · {} {:.2} / {:.2}",
				if r.invalid { "⛔" } else { "⚠" },
				r.track,
				crate::i18n::tr_or(&format!("captions.{}", r.code), r.code),
				r.value,
				r.limit
			);
			d = d.child(
				div()
					.id(("diagnostic", n))
					.cursor_pointer()
					.child(name)
					.on_click(cx.listener(move |this, _: &gpui_kit::ClickEvent, w, cx| {
						if let Some(row) = this
							.index
							.rows
							.iter()
							.position(|&(i, j)| this.doc.tracks[i].cues[j].id == id)
						{
							this.choose(row, false, w, cx)
						}
					})),
			);
		}
		d
	}
}
