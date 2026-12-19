use super::*;
use crate::oakui::engine::CaptionTarget;
use crate::widgets::viewer::PictureRect;
use quercus_engine_rs::captions::Layout;

pub(super) struct Drag {
	target: CaptionTarget,
	picture: PictureRect,
	down: Point<f32>,
	layout: Layout,
}
impl Drag {
	fn slide(&mut self, p: Point<f32>) {
		let l = &self.target.layout;
		let [x, y, w, h] = self.target.rect.unwrap();
		let axis = |initial: f64, delta: f64, start: f64, extent: f64, margin: f64, scale: f64| {
			let mut pos = initial + delta;
			for correction in [
				margin - start,
				0.5 - start - extent * 0.5,
				1. - margin - start - extent,
			] {
				if (correction - delta).abs() * scale <= 5. {
					pos = initial + correction;
					break;
				}
			}
			pos.clamp(-1., 1.)
		};
		self.layout.x = axis(
			l.x,
			((p.x - self.down.x) / self.picture.width) as f64,
			x,
			w,
			l.margin_x,
			self.picture.width as f64,
		);
		self.layout.y = axis(
			l.y,
			((p.y - self.down.y) / self.picture.height) as f64,
			y,
			h,
			l.margin_y,
			self.picture.height as f64,
		);
	}
}
impl<E: AppEngine> ProgramViewerPanel<E> {
	pub(super) fn current_caption(&self, cx: &App) -> Option<CaptionTarget> {
		let e = self.engine.read(cx);
		let target = e.caption_target()?;
		target
			.draggable(e.clock_frame(Monitor::Program, cx).0)
			.then(|| target.clone())
	}
	pub(super) fn sync_caption(&mut self, cx: &mut Context<Self>) {
		let current = self.current_caption(cx);
		if self
			.caption_drag
			.as_ref()
			.is_some_and(|drag| Some(&drag.target) != current.as_ref())
		{
			self.caption_drag = None;
		}
		let guide = current.and_then(|t| {
			let [mut x, mut y, w, h] = t.rect?;
			if let Some(d) = &self.caption_drag {
				x += d.layout.x - t.layout.x;
				y += d.layout.y - t.layout.y;
			}
			Some([x, y, w, h, t.layout.margin_x, t.layout.margin_y])
		});
		self.viewer
			.update(cx, |v, cx| v.set_caption_guide(guide, cx));
	}
	pub(super) fn caption_pointer(
		&mut self,
		kind: InteractPointerKind,
		pos: Point<f32>,
		cx: &mut Context<Self>,
	) -> bool {
		if kind == InteractPointerKind::Down {
			let Some(target) = self.current_caption(cx) else {
				return false;
			};
			let Some(picture) = self.viewer.read(cx).picture_rect() else {
				return false;
			};
			let Some((u, v)) = picture.uv(pos.x, pos.y) else {
				return false;
			};
			let [x, y, w, h] = target.rect.unwrap();
			if !(x..=x + w).contains(&(u as f64)) || !(y..=y + h).contains(&(v as f64)) {
				return false;
			}
			self.caption_drag = Some(Drag {
				layout: target.layout.clone(),
				target,
				picture,
				down: pos,
			});
		} else {
			let Some(mut drag) = self.caption_drag.take() else {
				return false;
			};
			if self.current_caption(cx).as_ref() != Some(&drag.target) {
				cx.notify();
				return true;
			}
			if (pos.x - drag.down.x).abs() + (pos.y - drag.down.y).abs() >= 1. {
				drag.slide(pos)
			} else {
				drag.layout = drag.target.layout.clone()
			}
			if kind == InteractPointerKind::Up {
				if drag.target.layout != drag.layout {
					self.engine.update(cx, |e, cx| {
						e.position_caption(&drag.target, Some(drag.layout), cx)
					});
				}
			} else {
				self.caption_drag = Some(drag)
			}
		}
		cx.notify();
		true
	}
	pub(super) fn caption_key(&mut self, key: &str, cx: &mut Context<Self>) -> bool {
		if key == "escape" && self.caption_drag.take().is_some() {
			cx.notify();
			return true;
		}
		let Some(target) = self.current_caption(cx) else {
			return false;
		};
		let mut l = target.layout.clone();
		let dx = 1. / target.size.0.max(1) as f64;
		let dy = 1. / target.size.1.max(1) as f64;
		match key {
			"left" => l.x -= dx,
			"right" => l.x += dx,
			"up" => l.y -= dy,
			"down" => l.y += dy,
			_ => return false,
		}
		self.caption_drag = None;
		l.x = l.x.clamp(-1., 1.);
		l.y = l.y.clamp(-1., 1.);
		self.engine
			.update(cx, |e, cx| e.position_caption(&target, Some(l), cx));
		true
	}
}

#[test]
fn native_captions_drag_in_picture_space() {
	for (width, height) in [(640., 360.), (720., 1280.), (1280., 720.)] {
		let picture = PictureRect {
			left: -91.,
			top: 123.,
			width,
			height,
		};
		let down = gpui_kit::point(picture.left + width * 0.3, picture.top + height * 0.4);
		let target = CaptionTarget {
			style: Default::default(),
			sequence: 1,
			cue: quercus_engine_rs::captions::Cue::new(0, 2, "a").id,
			start: 0,
			end: 2,
			layout: Layout::default(),
			individual: false,
			overridden: false,
			locked: false,
			rect: Some([0.2, 0.3, 0.2, 0.2]),
			warning: false,
			size: (1920, 1080),
		};
		let mut drag = Drag {
			layout: target.layout.clone(),
			target,
			picture,
			down,
		};
		drag.slide(gpui_kit::point(
			down.x + width * 0.1,
			down.y - height * 0.125,
		));
		assert!((drag.layout.x - 0.1).abs() < 1e-6 && (drag.layout.y + 0.125).abs() < 1e-6);
		drag.slide(gpui_kit::point(
			down.x + width * 0.2 + 3.,
			down.y + height * 0.1 - 3.,
		));
		assert!((drag.layout.x - 0.2).abs() < 1e-6 && (drag.layout.y - 0.1).abs() < 1e-6);
		assert!(drag.target.draggable(1));
		assert!(!drag.target.draggable(2));
		drag.target.locked = true;
		assert!(!drag.target.draggable(1));
		drag.target.locked = false;
		drag.target.rect = None;
		assert!(!drag.target.draggable(1));
	}
}
