use super::*;
use quercus_engine_rs::captions::{Cue, Motion, Span, Style, StyleEdit, Track, Unit};
use std::collections::BTreeMap;

pub(super) struct Tools {
	pub tab: &'static str,
	pub fields: BTreeMap<&'static str, Entity<InputState>>,
	pub style: Style,
	pub suppress: bool,
	pub mixed: bool,
	pub fallback: bool,
	pub page: usize,
	pub report: Option<Vec<quercus_engine_rs::captions::Diagnostic>>,
	pub range: Option<(i64, i64)>,
	pub rules: Vec<String>,
}
fn hex(c: [u8; 4]) -> String {
	format!("{:08X}", u32::from_be_bytes(c))
}
fn color(v: &str) -> Result<[u8; 4], String> {
	let mut v = v.trim().trim_start_matches('#').to_string();
	if v.len() == 6 {
		v.push_str("FF")
	}
	if v.len() != 8 {
		return Err("Use RRGGBBAA".into());
	}
	u32::from_str_radix(&v, 16)
		.map(u32::to_be_bytes)
		.map_err(|_| "Use RRGGBBAA".into())
}
impl Tools {
	pub fn new<E: AppEngine>(w: &mut Window, cx: &mut Context<CaptionsPanel<E>>) -> Self {
		let mut out = Self {
			tab: "",
			fields: Default::default(),
			style: Style::default(),
			suppress: true,
			mixed: false,
			fallback: false,
			page: 0,
			report: None,
			range: None,
			rules: vec![],
		};
		out.populate("", w, cx);
		for (k, v) in [
			("model", ""),
			("lang", "en"),
			("laneName", "Dialogue"),
			("endpoint", "http://127.0.0.1:5000/translate"),
			("pause", "12"),
			("wordTimes", ""),
			("columns", "42"),
			("lines", "2"),
			("minimum", "12"),
			("maximum", "180"),
			("minGap", "2"),
			("safe", "5"),
			("cps", "18"),
			("issueFilter", ""),
		] {
			out.put(k, v, w, cx)
		}
		out.put("V", "1", w, cx);
		out
	}
	pub fn put<E: AppEngine>(
		&mut self,
		k: &'static str,
		value: impl ToString,
		w: &mut Window,
		cx: &mut Context<CaptionsPanel<E>>,
	) {
		self.fields
			.entry(k)
			.or_insert_with(|| cx.new(|cx| InputState::new(w, cx)))
			.update(cx, |f, cx| f.set_value(value.to_string(), w, cx));
	}
	pub fn get(&self, k: &str, cx: &App) -> String {
		self.fields
			.get(k)
			.map(|f| f.read(cx).value().to_string())
			.unwrap_or_default()
	}
	fn populate<E: AppEngine>(
		&mut self,
		name: &str,
		w: &mut Window,
		cx: &mut Context<CaptionsPanel<E>>,
	) {
		let s = self.style.clone();
		let e = s.effects;
		let a = s.animation;
		self.fallback = !s.font.is_empty()
			&& !crate::oakui::textengine::font_families()
				.iter()
				.any(|f| f.eq_ignore_ascii_case(&s.font));
		for (k, v) in [
			("name", name.to_string()),
			("font", s.font),
			("size", (s.size * 100.).to_string()),
			("weight", s.weight.to_string()),
			("spacing", s.spacing.to_string()),
			("leading", s.leading.to_string()),
			("padding", s.padding.to_string()),
			("fill", hex(s.rgba)),
			("stroke", e.stroke.to_string()),
			("glow", e.glow.to_string()),
			("softness", e.softness.to_string()),
			("radius", e.radius.to_string()),
			("stroke#", hex(e.stroke_color)),
			("glow#", hex(e.glow_color)),
			("shadow", hex(e.shadow_color)),
			("X", e.shadow[0].to_string()),
			("Y", e.shadow[1].to_string()),
			("box", hex(e.background)),
			("duration", a.duration.to_string()),
			("ΔX", a.distance.to_string()),
			("A", a.first.to_string()),
			(
				"B",
				if a.last == usize::MAX {
					String::new()
				} else {
					a.last.to_string()
				},
			),
			("highlight#", hex(a.color)),
		] {
			self.put(k, v, w, cx)
		}
	}
	fn read(&self, cx: &App) -> Result<Style, String> {
		let mut s = self.style.clone();
		let f = |k: &str| {
			self.get(k, cx)
				.trim()
				.parse::<f64>()
				.map_err(|_| format!("Invalid {k}"))
		};
		let col = |k| color(&self.get(k, cx));
		s.font = self.get("font", cx);
		s.size = f("size")? / 100.;
		s.weight = self
			.get("weight", cx)
			.parse()
			.map_err(|_| "Weight 1–1000")?;
		s.rgba = col("fill")?;
		s.spacing = f("spacing")?;
		s.leading = f("leading")?;
		s.padding = f("padding")?;
		let e = &mut s.effects;
		e.stroke = f("stroke")?;
		e.glow = f("glow")?;
		e.shadow = [f("X")?, f("Y")?];
		e.softness = f("softness")?;
		e.radius = f("radius")?;
		e.stroke_color = col("stroke#")?;
		e.glow_color = col("glow#")?;
		e.shadow_color = col("shadow")?;
		e.background = col("box")?;
		let a = &mut s.animation;
		a.duration = self
			.get("duration", cx)
			.parse()
			.map_err(|_| "Invalid duration")?;
		a.distance = f("ΔX")?;
		a.color = col("highlight#")?;
		a.first = self.get("A", cx).parse().map_err(|_| "Invalid start")?;
		a.last = match self.get("B", cx).as_str() {
			"" => usize::MAX,
			v => v.parse().map_err(|_| "Invalid end")?,
		};
		Ok(s)
	}
}
impl<E: AppEngine> CaptionsPanel<E> {
	pub(super) fn tool_field(&self, k: &'static str, cx: &App) -> gpui_kit::Div {
		let label = crate::i18n::tr_or(&format!("captions.{}", k.trim_end_matches('#')), k);
		div()
			.flex()
			.gap_1()
			.items_center()
			.child(div().w(px(112.)).child(if k.ends_with('#') {
				format!("{label} #")
			} else {
				label
			}))
			.child(
				div().flex_1().child(
					text_input(
						(
							"tool",
							self.tools.fields.keys().position(|x| *x == k).unwrap(),
						),
						cx,
					)
					.state(self.tools.fields[k].downgrade())
					.appearance(true),
				),
			)
	}
	pub(super) fn tools_view(&self, cx: &Context<Self>) -> gpui_kit::Div {
		let b = |k, on| self.button(k, on, cx);
		let mut d = div().flex().flex_col().gap_1();
		let mut tabs = div().flex().flex_wrap().gap_1();
		for k in [
			"style",
			"effects",
			"motion",
			"graphic",
			"audit",
			"speech",
			"translate",
		] {
			tabs = tabs.child(b(k, self.tools.tab == k))
		}
		d = d.child(tabs);
		let s = &self.tools.style;
		let a = &s.animation;
		let row = || div().flex().flex_wrap().gap_1();
		let fields: &[&'static str] = match self.tools.tab {
			"speech" | "translate" => return self.studio_view(d, cx),
			"audit" => return self.report_view(d, cx),
			"style" => {
				d = d.child(
					row()
						.child(b("I", s.italic))
						.child(b("U", s.underline))
						.child(b("↩", s.wrap)),
				);
				&[
					"name", "font", "size", "weight", "fill", "spacing", "leading", "padding",
				]
			}
			"effects" => {
				d = d.child(
					row()
						.child(b("◉", !s.effects.bypass))
						.child(b("line", s.effects.per_line))
						.child(b("resetFx", false)),
				);
				&[
					"fill", "stroke", "stroke#", "glow", "glow#", "shadow", "X", "Y", "softness",
					"box", "padding", "radius",
				]
			}
			"motion" => {
				d = d
					.child(
						row()
							.child(b("∅", a.motion == Motion::Still))
							.child(b("fade", a.motion == Motion::Fade))
							.child(b("slide", a.motion == Motion::Slide))
							.child(b("reveal", a.motion == Motion::Reveal))
							.child(b("highlight", a.motion == Motion::Highlight)),
					)
					.child(
						row()
							.child(b("char", a.unit == Unit::Grapheme))
							.child(b("word", a.unit == Unit::Word))
							.child(b("line", a.unit == Unit::Line))
							.child(b("⇄", a.reverse))
							.child(b("∿", a.smooth)),
					);
				if self
					.current
					.and_then(|id| self.doc.locate(id))
					.is_none_or(|(i, j)| self.doc.tracks[i].cues[j].words.is_empty())
					|| a.unit != Unit::Word
				{
					d = d.child(tr("captions.automatic"))
				}
				d = d
					.child(self.tool_field("wordTimes", cx))
					.child(b("setWords", false));
				&["duration", "ΔX", "highlight#", "A", "B"]
			}
			"graphic" => {
				return d
					.child(self.tool_field("V", cx))
					.child(b("suppress", self.tools.suppress))
					.child(b("makeGraphic", false))
					.child(b("restore", false));
			}
			_ => return d,
		};
		if self.tools.mixed {
			d = d.child(tr("captions.mixed"))
		}
		if self.tools.fallback {
			d = d.child(tr("captions.fallback"))
		}
		for &k in fields {
			d = d.child(self.tool_field(k, cx))
		}
		if self.tools.tab == "style" {
			d = d.child(
				row()
					.child(b("save", false))
					.child(b("link", false))
					.child(b("detach", false))
					.child(b("span", false)),
			)
		}
		d.child(
			row()
				.child(b("track", false))
				.child(b("cue", false))
				.child(b("inherit", false)),
		)
		.child(
			row()
				.child(b("titleStyle", false))
				.child(b("restoreTitle", false)),
		)
	}
	pub(super) fn design(
		&mut self,
		k: &str,
		w: &mut Window,
		cx: &mut Context<Self>,
	) -> Result<(), String> {
		let ids = self.ids();
		let t = &mut self.tools;
		let a = &mut t.style.animation;
		match k {
			"style" | "motion" | "effects" | "graphic" | "audit" | "speech" | "translate" => {
				t.tab = if t.tab == k {
					""
				} else {
					match k {
						"style" => "style",
						"effects" => "effects",
						"motion" => "motion",
						"audit" => "audit",
						"speech" => "speech",
						"translate" => "translate",
						_ => "graphic",
					}
				};
			}
			"recognize" | "generate" | "duplicate" | "translateBatch" | "sendText"
			| "applyBatch" | "stopJob" => return self.studio_action(k, cx),
			"I" => t.style.italic ^= true,
			"U" => t.style.underline ^= true,
			"↩" => t.style.wrap ^= true,
			"◉" => t.style.effects.bypass ^= true,
			"resetFx" => {
				t.style = t.read(cx)?;
				t.style.effects = Default::default();
				t.populate(&t.get("name", cx), w, cx)
			}
			"line" if t.tab == "effects" => t.style.effects.per_line ^= true,
			"⇄" => a.reverse ^= true,
			"∿" => a.smooth ^= true,
			"char" => a.unit = Unit::Grapheme,
			"word" => a.unit = Unit::Word,
			"line" => a.unit = Unit::Line,
			"∅" => a.motion = Motion::Still,
			"fade" => a.motion = Motion::Fade,
			"slide" => a.motion = Motion::Slide,
			"reveal" => a.motion = Motion::Reveal,
			"highlight" => a.motion = Motion::Highlight,
			"⏮" => t.page = t.page.saturating_sub(1),
			"⏭" => t.page += 1,
			"inspect" | "reflow" => return self.inspect(k, cx),
			"setWords" => {
				let (i, j) = self
					.doc
					.locate(self.current.ok_or("Select a cue")?)
					.ok_or("Missing cue")?;
				let mut d = self.doc.clone();
				d.tracks[i].cues[j].words = t
					.get("wordTimes", cx)
					.split_whitespace()
					.map(|p| {
						let (a, b) = p.split_once('-').ok_or("0-5 5-12")?;
						Ok(quercus_engine_rs::captions::WordTime {
							start: a.parse().map_err(|_| "Invalid word start")?,
							end: b.parse().map_err(|_| "Invalid word end")?,
						})
					})
					.collect::<Result<Vec<_>, String>>()?;
				self.commit(d, cx)?;
			}
			"suppress" => t.suppress ^= true,
			"makeGraphic" => {
				let index = t
					.get("V", cx)
					.parse::<usize>()
					.ok()
					.and_then(|n| n.checked_sub(1))
					.ok_or("V1 …")?;
				let hide = t.suppress;
				self.engine.update(cx, |e, cx| {
					e.caption_graphics(&self.doc, &ids, index, hide, cx)
				})?;
			}
			"restore" => {
				let mut d = self.doc.clone();
				for id in ids {
					let (i, j) = d.locate(id).ok_or("Missing cue")?;
					d.tracks[i].cues[j].suppressed = false;
				}
				self.commit(d, cx)?;
			}
			"titleStyle" | "restoreTitle" => {
				let mut layer = Track::new("Text", "und");
				layer.style = t.read(cx)?;
				layer.cues.push(Cue::new(0, i32::MAX as i64, "Text"));
				let doc = Captions {
					tracks: vec![layer],
				};
				self.engine.update(cx, |e, cx| {
					e.design_title((k == "titleStyle").then_some(&doc), cx)
				})?;
			}
			_ => {
				let op = match k {
					"track" => StyleEdit::Track(t.read(cx)?),
					"cue" => StyleEdit::Cue(Some(t.read(cx)?)),
					"inherit" => StyleEdit::Reset,
					"save" | "link" => {
						let style = if k == "save" { Some(t.read(cx)?) } else { None };
						let name = t.get("name", cx);
						self.engine.update(cx, |e, cx| {
							e.link_caption_style(&self.doc, &ids, name, style, cx)
						})?;
						self.key = None;
						return Ok(());
					}
					"detach" => StyleEdit::Detach,
					"span" => {
						if ids.len() != 1 || Some(ids[0]) != self.current {
							return Err("Select one cue".into());
						}
						let s = t.read(cx)?;
						let range = self.text.read(cx).selected_range();
						StyleEdit::Span(Span {
							start: range.start,
							end: range.end,
							color: s.rgba,
							weight: s.weight,
							italic: s.italic,
							underline: s.underline,
						})
					}
					_ => return Err("Unsupported action".into()),
				};
				let d = self.doc.styled(&ids, op)?;
				self.commit(d, cx)?;
			}
		}
		Ok(())
	}
	pub(super) fn sync_style(
		&mut self,
		i: usize,
		j: usize,
		w: &mut Window,
		cx: &mut Context<Self>,
	) {
		let t = &self.doc.tracks[i];
		self.tools.put(
			"wordTimes",
			t.cues[j]
				.words
				.iter()
				.map(|p| format!("{}-{}", p.start, p.end))
				.collect::<Vec<_>>()
				.join(" "),
			w,
			cx,
		);
		let s = t.cues[j].resolved(t).0;
		self.tools.style = s.clone();
		self.tools.mixed = self.doc.tracks.iter().any(|t| {
			t.cues
				.iter()
				.any(|c| self.selected.contains(&c.id) && c.resolved(t).0 != s)
		});
		self.tools
			.populate(t.link.as_deref().unwrap_or_default(), w, cx);
	}
}
