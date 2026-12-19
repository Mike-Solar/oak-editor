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

//! The program viewer panel (序列查看器): the `ViewerWidget` over the
//! program monitor's clock, with a 26px audio level strip attached to its
//! right edge (the design's WP6 layout). A header tab row switches the body
//! between the picture and the scopes (histogram / waveform / vectorscope),
//! whose samples come from the same rendered frame the picture shows.

use crate::panels::PanelFocused;
use crate::widgets::audio_meter::AudioLevelMeter;
use crate::widgets::scopes::{ChromaDataSource, Histogram, LumaDataSource, Vectorscope, Waveform};
use crate::widgets::viewer::{
	InteractPointerKind, SafeMargins, ViewerEvent, ViewerWidget, ViewerZoom, WaveformMode,
};
use gpui_kit::colors::DefaultColors;
use gpui_kit::component::dock::{BasePanel, Panel, PanelEvent};
use gpui_kit::{
	AnyElement, App, ClickEvent, Context, Entity, EventEmitter, MouseButton, Point, Render, Window,
	div, prelude::*, px,
};
use gpui_kit::{FocusHandle, Focusable};

use crate::actions::ActionId;
use crate::oakui::component::menu;
use crate::oakui::component::menu::{ContextMenuHandle, ContextMenuTriggered};
use crate::oakui::ofx::InteractViewport;
use crate::oakui::timecode::{format_fps, format_resolution};
use crate::oakui::{AppEngine, Monitor};
use crate::panels::commands::{self as panel_commands, PanelCommandHandler};
use crate::panels::{chip, viewer_title};
use std::sync::Arc;

/// Width of the audio level strip, per the design (26px).
const METER_WIDTH: f32 = 26.0;

/// The body tab of the program viewer: the picture or the scopes.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum ProgramViewTab {
	/// The rendered picture (the viewer widget plus the level strip).
	Picture,
	/// The scopes (histogram / waveform / vectorscope).
	Scopes,
}

/// The program monitor's scope samples, refreshed from the engine whenever
/// the displayed frame changes. The scope widgets read this entity through
/// the [`LumaDataSource`] / [`ChromaDataSource`] traits.
struct ScopeState {
	/// Frame width in pixels.
	width: u32,
	/// Frame height in pixels.
	height: u32,
	/// Per-pixel luma of the current frame (`0..=1`), shared via [`Arc`].
	luma: Arc<Vec<f32>>,
	/// Per-pixel chroma `(Cb, Cr)` of the current frame (`0..=1`), shared via [`Arc`].
	chroma: Arc<Vec<(f32, f32)>>,
}

impl LumaDataSource for ScopeState {
	fn luma_samples(&self) -> &[f32] {
		&self.luma
	}

	fn luma_dimensions(&self) -> (usize, usize) {
		(self.width as usize, self.height as usize)
	}
}

impl ChromaDataSource for ScopeState {
	fn chroma_samples(&self) -> &[(f32, f32)] {
		&self.chroma
	}
}

/// The cached overlay composite the viewer displays while an OFX interact
/// is active (redrawn only when the frame/time/viewport changed or the
/// plugin requested a repaint).
struct OverlayComposite {
	/// The base frame the composite was built from (Arc identity compare).
	frame: std::sync::Arc<gpui_kit::RenderImage>,
	/// The plugin instance the overlay came from.
	instance: u64,
	/// The viewport the overlay was drawn at.
	viewport: InteractViewport,
	/// The playhead seconds used for the draw.
	time: f64,
	/// The composited image shown in the viewer.
	image: std::sync::Arc<gpui_kit::RenderImage>,
}

/// The program viewer panel.
pub struct ProgramViewerPanel<E: AppEngine> {
	/// The panel's focus handle (the dock's zoom/focus and the
	/// shell's focused-panel routing need it).
	focus_handle: FocusHandle,
	viewer: Entity<ViewerWidget<E::Clock>>,
	meter: Entity<AudioLevelMeter<E>>,
	engine: Entity<E>,
	/// The program monitor's clock (also owned by the viewer widget; kept
	/// here so transport commands can read the playing state).
	clock: Entity<E::Clock>,
	/// The last CPU frame handed to the viewer (compared by `Arc` identity so
	/// a paused playhead does not re-upload the picture every frame).
	last_cpu_frame: Option<std::sync::Arc<gpui_kit::RenderImage>>,
	/// The last base frame the scope samples were analyzed from (the scopes
	/// follow the raw frame, not the overlay composite).
	scope_frame: Option<std::sync::Arc<gpui_kit::RenderImage>>,
	/// The cached overlay composite (active OFX interact only); `None` when
	/// the viewer shows the raw engine frame.
	overlay: Option<OverlayComposite>,
	interact_error: Option<String>,
	overlay_failure: Option<u64>,
	dragging: Option<u64>,
	caption_drag: Option<captions::Drag>,
	/// The active body tab.
	tab: ProgramViewTab,
	/// The scope samples backing the three scope widgets.
	scope_state: Entity<ScopeState>,
	/// The histogram scope.
	histogram: Entity<Histogram<ScopeState>>,
	/// The waveform scope.
	waveform: Entity<Waveform<ScopeState>>,
	/// The vectorscope.
	vectorscope: Entity<Vectorscope<ScopeState>>,
	/// The right-click context menu.
	context_menu: ContextMenuHandle,
}

impl<E: AppEngine> ProgramViewerPanel<E> {
	pub(crate) fn set_video_fullscreen(&mut self, fullscreen: bool, cx: &mut Context<Self>) {
		self.viewer
			.update(cx, |viewer, cx| viewer.set_video_fullscreen(fullscreen, cx));
	}

	/// Builds a viewer over `clock` (the program monitor's clock) with the
	/// level meter `meter` (updated on the app's tick timer).
	pub fn new(
		engine: Entity<E>,
		clock: Entity<E::Clock>,
		meter: Entity<AudioLevelMeter<E>>,
		window: &mut Window,
		cx: &mut Context<Self>,
	) -> Self {
		cx.on_release(|_, _| crate::oakui::ofx::sync_active_interact(None))
			.detach();
		let viewer = cx.new(|cx| ViewerWidget::new(3, clock.clone(), window, cx));
		// Route every transport request to the engine's program monitor, and
		// forward the picture's pointer/key events to the active OFX interact
		// (no-op when none is live).
		cx.subscribe(
			&viewer,
			|this, _viewer, event: &ViewerEvent, cx| match event {
				ViewerEvent::InteractFocus(focused) => {
					if !focused {
						this.caption_drag = None;
						cx.notify()
					}
					let status =
						crate::oakui::ofx::set_interact_focus(*focused, this.interact_seconds(cx));
					this.report_interact(status, cx);
					if !*focused && this.dragging.take().is_some() {
						this.engine
							.update(cx, |e, cx| e.ofx_control_changed(true, cx));
					}
				}
				ViewerEvent::PictureChanged => {
					this.caption_drag = None;
					cx.notify()
				}
				ViewerEvent::InteractPointer {
					kind,
					position,
					button,
					pressed,
				} => {
					if !this.caption_pointer(*kind, *position, cx) {
						this.forward_interact_pointer(*kind, *position, *button, *pressed, cx)
					}
				}
				ViewerEvent::InteractKey { down, keystroke } => {
					if !*down || !this.caption_key(&keystroke.key, cx) {
						this.forward_interact_key(*down, keystroke, cx)
					}
				}
				// The widget already toggled its own overlay state; nothing to
				// forward to the engine.
				ViewerEvent::ToggleSafeFramesRequested { .. } => {}
				ViewerEvent::ToggleZoomRequested { .. } => cx.notify(),
				// The loop in/out range is the shell-owned program workarea, so
				// the panel re-emits the request.
				ViewerEvent::InPointRequested { .. } => cx.emit(menu::ViewerPanelEvent::SetInPoint),
				ViewerEvent::OutPointRequested { .. } => {
					cx.emit(menu::ViewerPanelEvent::SetOutPoint)
				}
				ViewerEvent::ClearRangeRequested { .. } => {
					cx.emit(menu::ViewerPanelEvent::ClearRange)
				}
				// The OFX color picker armed the eyedropper and the user clicked
				// the frame: hand the sampled colour back to the engine's mailbox.
				ViewerEvent::EyedropperPick { color } => this
					.engine
					.update(cx, |engine, cx| engine.eyedropper_picked(*color, cx)),
				event => {
					let monitor = Monitor::Program;
					this.engine.update(cx, |engine, cx| match event {
						ViewerEvent::PlayRequested { .. } => engine.play(monitor, cx),
						ViewerEvent::PauseRequested { .. } => engine.pause(monitor, cx),
						ViewerEvent::StepRequested { delta, .. } => {
							engine.step(monitor, *delta, cx)
						}
						other => println!("[program viewer] request: {other:?}"),
					});
				}
			},
		)
		.detach();

		// Re-render whenever the engine's global eyedropper arm state flips,
		// so `sync_frame` mirrors it into the viewer widget.
		cx.observe(&engine, |_this, _engine, cx| cx.notify())
			.detach();

		// A throttled idle pump for the OFX interact: the plugin's UI work
		// loop is served on the viewer's own timer (the app tick is
		// shell-owned), so an active interact's `idle` action runs without
		// coupling to the shell.
		let this = cx.weak_entity();
		window
			.spawn(cx, async move |cx: &mut gpui_kit::AsyncWindowContext| {
				loop {
					cx.background_executor()
						.timer(std::time::Duration::from_millis(50))
						.await;
					let _ = cx.update(|_window, app| {
						if let Some(this) = this.upgrade() {
							this.update(app, |_this, _cx| {
								crate::oakui::ofx::pump_interact_idle();
							});
						}
					});
				}
			})
			.detach();

		let context_menu = ContextMenuHandle::new(Self::on_local_menu_item, window, cx);

		let scope_state = cx.new(|_cx| ScopeState {
			width: 0,
			height: 0,
			luma: Arc::default(),
			chroma: Arc::default(),
		});
		let histogram = cx.new(|cx| Histogram::new(41, scope_state.clone(), window, cx));
		let waveform = cx.new(|cx| Waveform::new(42, scope_state.clone(), window, cx));
		let vectorscope = cx.new(|cx| Vectorscope::new(43, scope_state.clone(), window, cx));

		Self {
			focus_handle: cx.focus_handle(),
			viewer,
			meter,
			engine,
			clock,
			last_cpu_frame: None,
			scope_frame: None,
			overlay: None,
			interact_error: None,
			overlay_failure: None,
			dragging: None,
			caption_drag: None,
			tab: ProgramViewTab::Picture,
			scope_state,
			histogram,
			waveform,
			vectorscope,
			context_menu,
		}
	}

	/// Handles the viewer's local (non-registry) context-menu items.
	///
	/// `item` is the numeric id emitted by the shared viewer menu; it is resolved
	/// through `menu::viewer_menu_action` and then applied by `apply_viewer_action`,
	/// the same path the source viewer uses, so both monitors behave identically. An
	/// unrecognised id is logged and ignored rather than panicking.
	fn on_local_menu_item(&mut self, item: usize, cx: &mut Context<Self>) {
		let Some(action) = menu::viewer_menu_action(item) else {
			println!("[program viewer] context-menu item {item} (not handled)");
			return;
		};
		self.apply_viewer_action(action, cx);
	}

	/// Applies one viewer context-menu action. Zoom, safe margins and the FPS
	/// overlay are viewer-widget state; the resolution divider, stop-on-last
	/// and waveform mode are engine config; full-screen and the in/out range
	/// requests are re-emitted for the app shell (the workarea is shell-owned).
	fn apply_viewer_action(&mut self, action: menu::ViewerMenuAction, cx: &mut Context<Self>) {
		match action {
			menu::ViewerMenuAction::ZoomFit => {
				let zoom = ViewerZoom::Fit;
				self.viewer
					.update(cx, |viewer, cx| viewer.set_zoom(zoom, cx));
			}
			menu::ViewerMenuAction::ZoomLevel(index) => {
				let zoom = ViewerZoom::Level(index);
				self.viewer
					.update(cx, |viewer, cx| viewer.set_zoom(zoom, cx));
			}
			menu::ViewerMenuAction::Resolution(divider) => self
				.engine
				.update(cx, |engine, cx| engine.set_playback_divider(divider, cx)),
			menu::ViewerMenuAction::SafeOff => {
				let margins = SafeMargins::Off;
				self.viewer
					.update(cx, |viewer, cx| viewer.set_safe_margins(margins, cx));
			}
			menu::ViewerMenuAction::SafeOn => {
				let margins = SafeMargins::On;
				self.viewer
					.update(cx, |viewer, cx| viewer.set_safe_margins(margins, cx));
			}
			menu::ViewerMenuAction::SafeCustom => {
				let margins = SafeMargins::Custom(0.9, 0.8);
				self.viewer
					.update(cx, |viewer, cx| viewer.set_safe_margins(margins, cx));
			}
			menu::ViewerMenuAction::StopOnLast => {
				let enabled = self.engine.read(cx).stop_on_last();
				self.engine
					.update(cx, |engine, cx| engine.set_stop_on_last(!enabled, cx));
			}
			menu::ViewerMenuAction::Waveform(mode) => self.engine.update(cx, |engine, cx| {
				engine.set_waveform_mode(mode.config_value(), cx);
			}),
			menu::ViewerMenuAction::ShowFps => {
				let show = self.viewer.read(cx).show_fps();
				self.viewer
					.update(cx, |viewer, cx| viewer.set_show_fps(!show, cx));
			}
			menu::ViewerMenuAction::SaveFrame => self.save_frame(cx),
			menu::ViewerMenuAction::FullScreen => {
				cx.emit(menu::ViewerPanelEvent::FullScreenRequested)
			}
		}
	}

	/// Saves the current program-monitor frame to a PNG in `$HOME/Pictures`
	/// (falling back to the working directory), named after the frame number
	/// and a timestamp. The program monitor requests a fresh frame for 16-bit PNG delivery.
	fn save_frame(&mut self, cx: &mut Context<Self>) {
		let frame = self.engine.read(cx).clock_frame(Monitor::Program, cx).0;
		let ts = std::time::SystemTime::now()
			.duration_since(std::time::UNIX_EPOCH)
			.map(|duration| duration.as_nanos())
			.unwrap_or(0);
		let name = format!("oak-frame-program-{frame}-{ts}.png");
		let dir = std::env::var_os("HOME")
			.map(std::path::PathBuf::from)
			.map(|home| home.join("Pictures"))
			.filter(|dir| std::fs::create_dir_all(dir).is_ok())
			.unwrap_or_else(|| std::path::PathBuf::from("."));
		let path = dir.join(name);
		if let Some(capture) = self.engine.read(cx).program_capture(cx) {
			let result = std::thread::Builder::new()
				.name("oak-save-frame".into())
				.spawn(move || match capture.and_then(|c| c.write_png(&path)) {
					Ok(()) => log::info!("Saved frame to {}", path.display()),
					Err(err) => log::error!("Save frame failed: {err}"),
				});
			if let Err(err) = result {
				log::error!("Cannot start frame capture: {err}");
			}
			return;
		}
		match self
			.engine
			.read(cx)
			.save_frame(Monitor::Program, path.clone(), cx)
		{
			Ok(path) => println!("[program viewer] saved frame to {}", path.display()),
			Err(error) => println!("[program viewer] save frame failed: {error}"),
		}
	}

	/// Routes a transport command to the engine's program monitor.
	///
	/// `action` is a viewer transport action id (play/pause, step, shuttle,
	/// go-to-start/end, in/out, play-in-to-out). The shared
	/// `panel_commands::viewer_transport` helper applies it to the engine and its
	/// clock for `Monitor::Program` — the same code the source viewer drives for
	/// `Monitor::Source`, so both monitors stay in lockstep. Returns `false` when the
	/// action is not a transport command, letting the caller fall through.
	fn transport(&mut self, action: ActionId, cx: &mut Context<Self>) -> bool {
		let engine = self.engine.clone();
		let clock = self.clock.clone();
		panel_commands::viewer_transport(&engine, &clock, Monitor::Program, action, cx)
	}

	/// Pushes the engine's current frame into the viewer and the scopes, but
	/// only when it actually changed (the engine caches one image per
	/// playhead frame, with the scope samples analyzed in the same pass).
	///
	/// When an OFX interact is live, the displayed picture is the engine
	/// frame with the interact's GL-drawn overlay composited over it; the
	/// composite is cached and only redrawn when the frame / playhead /
	/// viewport changed or the plugin requested a repaint (so a paused
	/// viewer stays inert).
	fn sync_frame(&mut self, device: f32, cx: &mut Context<Self>) {
		// Mirror the OFX color picker's eyedropper arm state into the viewer
		// widget; while armed, clicking the frame samples the pixel under the
		// cursor (the setter no-ops when the state is unchanged, so a paused
		// viewer stays inert).
		let armed = self.engine.read(cx).eyedropper_armed(cx);
		self.viewer
			.update(cx, |viewer, cx| viewer.set_eyedropper_armed(armed, cx));

		// Keep the main-process interact in sync with the inspector's
		// current selection (creates/destroys the interact as the target
		// moves; a no-op while it is unchanged).
		let target = self.engine.read(cx).ofx_interact_target(cx).map(|x| x.0);
		if target.is_none()
			|| target != self.overlay_failure
				&& target != crate::oakui::ofx::active_interact().map(|x| x.0)
		{
			self.interact_error = None;
			self.dragging = None;
			self.overlay = None;
		}
		if self.overlay_failure != target || target.is_none() {
			if self.overlay_failure.take().is_some() {
				self.interact_error = None;
			}
			if let Err(status) = crate::oakui::ofx::try_sync_active_interact(target) {
				self.overlay_failure = target;
				self.interact_error =
					Some(format!("{} ({status})", crate::i18n::tr("viewer.ofxError")));
			}
		}

		let frame = self.engine.read(cx).cpu_frame(Monitor::Program, cx);

		// The scopes follow the *base* frame (the overlay is not part of the
		// analysed picture).
		if self.tab == ProgramViewTab::Scopes
			&& self
				.scope_frame
				.as_ref()
				.is_none_or(|last| !std::sync::Arc::ptr_eq(last, &frame))
		{
			self.scope_frame = Some(frame.clone());
			let scope = self.engine.read(cx).scope_data(Monitor::Program, cx);
			self.scope_state.update(cx, |state, cx| {
				state.width = scope.width;
				state.height = scope.height;
				state.luma = scope.luma;
				state.chroma = scope.chroma;
				cx.notify();
			});
		}

		// The picture actually shown: the raw frame, or the overlay
		// composite while an interact is live.
		let extent = self.engine.read(cx).program_extent();
		self.viewer
			.update(cx, |viewer, cx| viewer.set_canonical_size(extent, cx));
		let displayed = self.displayed_frame(&frame, device, cx);

		if self
			.last_cpu_frame
			.as_ref()
			.is_none_or(|last| !std::sync::Arc::ptr_eq(last, &displayed))
		{
			self.last_cpu_frame = Some(displayed.clone());
			let displayed = displayed.clone();
			if std::env::var_os("OAK_DEBUG_VIEWER").is_some() {
				let sz = displayed.size(0);
				eprintln!("[viewer] push frame {}x{}", sz.width.0, sz.height.0);
				// Dump the displayed pixels (BGRA -> PPM) for black-frame
				// debugging: what the viewer RECEIVES, before the GPU path.
				if let Some(bytes) = displayed.as_bytes(0) {
					let (w, h) = (sz.width.0 as usize, sz.height.0 as usize);
					let mut ppm = format!("P6\n{w} {h}\n255\n").into_bytes();
					for px in bytes[..w * h * 4].as_chunks::<4>().0 {
						ppm.extend_from_slice(&[px[2], px[1], px[0]]);
					}
					let _ = std::fs::write("/tmp/oak_viewer_frame.ppm", ppm);
				}
			}
			self.viewer
				.update(cx, |viewer, cx| viewer.set_cpu_frame(Some(displayed), cx));
		}
	}

	/// The picture for the current engine `frame`: the frame itself, or —
	/// when an interact is live — the cached overlay composite, redrawing it
	/// when any redraw condition changed.
	fn displayed_frame(
		&mut self,
		frame: &std::sync::Arc<gpui_kit::RenderImage>,
		device: f32,
		cx: &mut Context<Self>,
	) -> std::sync::Arc<gpui_kit::RenderImage> {
		let Some((instance, interact, _)) = crate::oakui::ofx::active_interact() else {
			self.overlay = None;
			return frame.clone();
		};
		if self.tab == ProgramViewTab::Scopes {
			self.overlay = None;
			return frame.clone();
		}
		if !self.engine.read(cx).ofx_frame_current(frame, cx) {
			if let Some(o) = self.overlay.as_ref().filter(|o| {
				self.dragging == Some(instance)
					&& o.instance == instance
					&& o.time == self.interact_seconds(cx)
			}) {
				return o.image.clone();
			}
			self.overlay = None;
			return frame.clone();
		}
		if !quercus_engine_rs::ofx::gl::available() {
			self.interact_error = Some(format!("{} (OpenGL)", crate::i18n::tr("viewer.ofxError")));
			self.overlay = None;
			return frame.clone();
		}
		let Some(viewport) = self.viewer.read(cx).picture_rect().and_then(|rect| {
			let engine = self.engine.read(cx);
			let native = &engine.current_sequence()?.format;
			let raster = frame.size(0);
			let mut v = InteractViewport::displayed(rect, engine.program_extent()?, device)?;
			v.render_scale = (
				raster.width.0 as f64 / native.width as f64,
				raster.height.0 as f64 / native.height as f64,
			);
			Some(v)
		}) else {
			self.overlay = None;
			return frame.clone();
		};
		let time = self.interact_seconds(cx);

		// Redraw when the base frame, the target instance, the playhead, or
		// the viewport changed, or when the plugin asked for a repaint via
		// interactRedraw / interactSwapBuffers (polled and cleared here —
		// outside the cache predicate so a redraw request during a cache-miss
		// frame is not replayed).
		let plugin_redraw = interact.take_redraw() || interact.take_swap();
		let stale = plugin_redraw
			|| self.overlay.as_ref().is_none_or(|o| {
				!std::sync::Arc::ptr_eq(&o.frame, frame)
					|| o.instance != instance
					|| o.time != time
					|| o.viewport != viewport
			});
		if stale {
			if let Some(image) = crate::oakui::ofx::draw_interact_composite(
				instance, &interact, &viewport, time, frame,
			) {
				if self
					.interact_error
					.as_ref()
					.is_some_and(|e| e.ends_with("(OpenGL)") || e.ends_with("(Draw)"))
				{
					self.interact_error = None;
				}
				self.overlay = Some(OverlayComposite {
					frame: frame.clone(),
					instance,
					viewport,
					time,
					image: image.clone(),
				});
				return image;
			}
			self.interact_error = Some(format!("{} (Draw)", crate::i18n::tr("viewer.ofxError")));
			// The interact is inert (no GL / the plugin failed to draw):
			// show the base frame. The next frame re-probes (cheap when GL
			// is unavailable).
			self.overlay = None;
			return frame.clone();
		}
		self.overlay.as_ref().unwrap().image.clone()
	}

	/// Match Inspector keyframes and render actions after trims and retimes.
	fn interact_seconds(&self, cx: &App) -> f64 {
		self.engine
			.read(cx)
			.ofx_interact_target(cx)
			.map(|v| v.1)
			.unwrap_or_default()
	}

	/// Forwards a picture pointer event to the active OFX interact, mapping
	/// the picture-local position into the interact's viewport pixels (the
	/// frame's pixel grid). Only the primary (left) button drives
	/// pen_down/pen_up (the OFX pen is a two-state device); moves forward
	/// pen_motion with the pen-down state reflecting whether a button is
	/// held. No-op without an active interact or outside the frame rect.
	fn forward_interact_pointer(
		&mut self,
		kind: InteractPointerKind,
		position: Point<f32>,
		button: Option<MouseButton>,
		pressed: bool,
		cx: &mut Context<Self>,
	) {
		let Some((id, interact, v)) = crate::oakui::ofx::active_interact() else {
			return;
		};
		if kind == InteractPointerKind::Up && self.dragging == Some(id) && self.overlay.is_none() {
			self.dragging = None;
			let status = crate::oakui::ofx::set_interact_focus(false, self.interact_seconds(cx));
			self.report_interact(status, cx);
			self.engine
				.update(cx, |e, cx| e.ofx_control_changed(true, cx));
			return;
		}
		if !self
			.overlay
			.as_ref()
			.is_some_and(|o| o.instance == id && o.viewport == v)
		{
			return;
		}
		let Some((current, time)) = self.engine.read(cx).ofx_interact_target(cx) else {
			return;
		};
		if kind == InteractPointerKind::Down
			&& !self.overlay.as_ref().is_some_and(|o| {
				o.time == time && self.engine.read(cx).ofx_frame_current(&o.frame, cx)
			}) {
			return;
		}
		if current != id {
			return;
		}
		let Some((u, y)) = self
			.viewer
			.read(cx)
			.picture_rect()
			.and_then(|r| r.uv(position.x, position.y))
		else {
			if kind == InteractPointerKind::Up && self.dragging.take() == Some(id) {
				let status = crate::oakui::ofx::set_interact_focus(false, time);
				self.report_interact(status, cx);
				self.engine
					.update(cx, |e, cx| e.ofx_control_changed(true, cx));
			}
			return;
		};
		let point = (u as f64 * v.width, y as f64 * v.height);
		let dragging = self.dragging == Some(id);
		let status = match kind {
			InteractPointerKind::Down if button == Some(MouseButton::Left) => {
				let status = crate::oakui::ofx::set_interact_focus(true, time);
				if self.report_interact(status, cx) {
					return;
				}
				let status = interact.pen_down(point, time);
				if status == 0 {
					self.dragging = Some(id);
				}
				self.interact_error = None;
				status
			}
			InteractPointerKind::Move if !pressed || dragging => {
				interact.pen_motion(point, pressed, time)
			}
			InteractPointerKind::Up if button == Some(MouseButton::Left) && dragging => {
				self.dragging = None;
				interact.pen_up(point, time)
			}
			_ => return,
		};
		if self.report_interact(status, cx) {
			self.dragging = None;
		}
		if dragging || self.dragging.is_some() {
			let finished = self.dragging.is_none();
			self.engine
				.update(cx, |e, cx| e.ofx_control_changed(finished, cx));
		}
	}

	fn report_interact(&mut self, status: i32, cx: &mut Context<Self>) -> bool {
		if matches!(
			status,
			quercus_engine_rs::ofx::status::OK | quercus_engine_rs::ofx::status::REPLY_DEFAULT
		) {
			return false;
		}
		self.interact_error = Some(format!("{} ({status})", crate::i18n::tr("viewer.ofxError")));
		cx.notify();
		true
	}

	/// Forwards a key event to the active OFX interact, for plugins that consume
	/// keyboard input.
	///
	/// `down` selects key-down (`true`) or key-up (`false`); `keystroke` supplies the
	/// key symbol and printable string the interact receives, together with the
	/// current playhead time. No-op when no interact is active.
	///
	/// # Consumption semantics
	///
	/// gpui dispatches the global keybindings *before* the focused element's
	/// key handlers, so a key consumed by the app's action system (space =
	/// play/pause, J/K/L = shuttle, …) never reaches the picture's key
	/// handler and therefore never reaches the interact — the existing
	/// shortcut system keeps priority. A key that reaches here was not
	/// consumed by any binding. The plugin's return status is deliberately
	/// not acted on: the app does not steal key repeat or other listeners,
	/// so the interact is a passive consumer of otherwise-unused keys.
	fn forward_interact_key(
		&mut self,
		down: bool,
		keystroke: &gpui_kit::Keystroke,
		cx: &mut Context<Self>,
	) {
		let before = quercus_engine_rs::node::undo_index();
		let status = crate::oakui::ofx::forward_key(down, keystroke, self.interact_seconds(cx));
		self.report_interact(status, cx);
		if before != quercus_engine_rs::node::undo_index() {
			self.engine
				.update(cx, |e, cx| e.ofx_control_changed(true, cx));
		}
		cx.notify();
	}

	/// Builds one viewer header tab button (picture / scopes).
	///
	/// `id` is the gpui element id, `label` the visible text, `tab` the state the
	/// button selects on click, and `colors` the active theme. The button is drawn
	/// highlighted (selected background, accent hover) when `tab` equals the panel's
	/// current tab; clicking assigns it and notifies the panel so the picture or
	/// scopes repaint. Returns the button element for the header row.
	fn tab_button(
		&self,
		id: &'static str,
		label: &'static str,
		tab: ProgramViewTab,
		colors: &gpui_kit::colors::Colors,
		cx: &mut Context<Self>,
	) -> impl IntoElement {
		let active = self.tab == tab;
		div()
			.id(id)
			.px_2()
			.py_1()
			.rounded_sm()
			.border_1()
			.border_color(colors.border)
			.bg(if active {
				colors.selected
			} else {
				colors.container
			})
			.hover(|style| {
				if active {
					style.bg(crate::widgets::theme::accent_hover(&colors))
				} else {
					style.bg(crate::widgets::theme::neutral_hover(&colors))
				}
			})
			.text_color(colors.text)
			.cursor_pointer()
			.child(label)
			.on_click(cx.listener(move |this, _event: &ClickEvent, _window, cx| {
				this.tab = tab;
				cx.notify();
			}))
	}
}

impl<E: AppEngine> Render for ProgramViewerPanel<E> {
	fn render(&mut self, _window: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
		self.sync_frame(_window.scale_factor(), cx);
		self.sync_caption(cx);

		let colors = cx.default_colors().clone();
		let format = self
			.engine
			.read(cx)
			.current_sequence()
			.map(|sequence| sequence.format)
			.unwrap_or(crate::oakui::VideoFormat::hd_1080p25());
		let sequence_name = self
			.engine
			.read(cx)
			.current_sequence()
			.map(|sequence| sequence.name.clone())
			.unwrap_or_default();
		let title = viewer_title("panel.program_viewer", &sequence_name);

		let e = self.engine.read(cx);
		let hidden = e.hidden_video_at(e.clock_frame(Monitor::Program, cx));
		let body = match self.tab {
			ProgramViewTab::Picture => div()
				.flex_1()
				.flex()
				.min_h_0()
				.min_w_0()
				.child(
					div()
						.flex_1()
						.min_w_0()
						.min_h_0()
						.overflow_hidden()
						.child(self.viewer.clone()),
				)
				.child(
					div()
						.w(px(METER_WIDTH))
						.flex_shrink_0()
						.border_l_1()
						.border_color(colors.border)
						.child(self.meter.clone()),
				),
			ProgramViewTab::Scopes => {
				let cell = |label: &'static str, scope: AnyElement| {
					div()
						.flex_1()
						.flex()
						.flex_col()
						.min_w_0()
						.child(
							div()
								.px_2()
								.py_1()
								.text_xs()
								.text_color(colors.disabled)
								.child(label),
						)
						.child(div().flex_1().min_h_0().child(scope))
				};
				div()
					.flex_1()
					.flex()
					.min_h_0()
					.child(cell(
						crate::i18n::tr("scope.histogram"),
						self.histogram.clone().into_any_element(),
					))
					.child(cell(
						crate::i18n::tr("scope.waveform"),
						self.waveform.clone().into_any_element(),
					))
					.child(cell(
						crate::i18n::tr("scope.vectorscope"),
						self.vectorscope.clone().into_any_element(),
					))
			}
		};

		div()
			.size_full()
			.flex()
			.flex_col()
			.overflow_hidden()
			// Any click inside the panel makes it the focused panel (the
			// dock re-emits this as `DockEvent::PanelFocused`, which the
			// shell uses to route focused-panel commands).
			.on_mouse_down(MouseButton::Left, {
				cx.listener(|_this, _event: &gpui_kit::MouseDownEvent, _window, cx| {
					cx.emit(PanelFocused);
				})
			})
			// The viewer widget has no right-click handling of its own, so
			// the panel opens the shared viewer menu here.
			.on_mouse_down(MouseButton::Right, {
				cx.listener(|this, event: &gpui_kit::MouseDownEvent, _window, cx| {
					let state = menu::ViewerMenuState {
						playback_divider: this.engine.read(cx).playback_divider(),
						zoom: this.viewer.read(cx).zoom(),
						safe: this.viewer.read(cx).safe_margins(),
						stop_on_last: this.engine.read(cx).stop_on_last(),
						waveform: WaveformMode::from_config_value(
							this.engine.read(cx).waveform_mode(),
						),
						show_fps: this.viewer.read(cx).show_fps(),
					};
					this.context_menu
						.show(event.position, menu::viewer_menu(&state), cx);
					cx.stop_propagation();
				})
			})
			.child(
				div()
					.flex()
					.items_center()
					.gap_2()
					.px_2()
					.py_1()
					.border_b_1()
					.border_color(colors.border)
					.child(chip(&colors, title))
					.child(chip(
						&colors,
						format_resolution(format.width, format.height),
					))
					.child(chip(&colors, format_fps(format.rate)))
					.child(self.tab_button(
						"program-tab-picture",
						crate::i18n::tr("viewer.picture"),
						ProgramViewTab::Picture,
						&colors,
						cx,
					))
					.child(self.tab_button(
						"program-tab-scopes",
						crate::i18n::tr("viewer.scopes"),
						ProgramViewTab::Scopes,
						&colors,
						cx,
					)),
			)
			.when_some(
				self.engine
					.read(cx)
					.program_render_error(cx)
					.or_else(|| self.interact_error.clone()),
				|panel, error| {
					panel.child(div().px_2().text_xs().text_color(colors.text).child(error))
				},
			)
			.when_some(hidden, |panel, (_, name)| {
				panel.child(
					div()
						.flex()
						.flex_shrink_0()
						.items_center()
						.justify_center()
						.gap_2()
						.py_1()
						.text_sm()
						.bg(colors.container)
						.text_color(colors.text)
						.child(crate::i18n::tr("viewer.hidden_tracks"))
						.child(
							div()
								.id("show-hidden-track")
								.debug_selector(|| "show-hidden-track".into())
								.cursor_pointer()
								.rounded_sm()
								.px_2()
								.py_1()
								.bg(colors.selected)
								.text_color(colors.selected_text)
								.child(format!("{} {}", crate::i18n::tr("viewer.show_track"), name))
								.on_click(cx.listener(|this, _, _, cx| {
									use crate::widgets::timeline::{
										TimelineEvent, TrackHeaderEvent,
									};
									this.engine.update(cx, |e, cx| {
										if let Some((track, _)) =
											e.hidden_video_at(e.clock_frame(Monitor::Program, cx))
										{
											e.apply_timeline_event(
												&TimelineEvent::TrackToggleRequested {
													track,
													toggle: TrackHeaderEvent::ToggleVisibility,
												},
												cx,
											);
										}
									});
								})),
						),
				)
			})
			.child(body)
			// The right-click popup renders anchored above the panel.
			.child(self.context_menu.widget())
	}
}

impl<E: AppEngine> PanelCommandHandler for ProgramViewerPanel<E> {
	fn play_pause(&mut self, cx: &mut Context<Self>) -> bool {
		self.transport(ActionId::PlayPause, cx)
	}
	fn prev_frame(&mut self, cx: &mut Context<Self>) -> bool {
		self.transport(ActionId::PrevFrame, cx)
	}
	fn next_frame(&mut self, cx: &mut Context<Self>) -> bool {
		self.transport(ActionId::NextFrame, cx)
	}
	fn go_to_start(&mut self, cx: &mut Context<Self>) -> bool {
		self.transport(ActionId::GoToStart, cx)
	}
	fn go_to_end(&mut self, cx: &mut Context<Self>) -> bool {
		self.transport(ActionId::GoToEnd, cx)
	}
	fn play_in_to_out(&mut self, cx: &mut Context<Self>) -> bool {
		self.transport(ActionId::PlayInToOut, cx)
	}
	fn go_to_in(&mut self, cx: &mut Context<Self>) -> bool {
		self.transport(ActionId::GoToIn, cx)
	}
	fn go_to_out(&mut self, cx: &mut Context<Self>) -> bool {
		self.transport(ActionId::GoToOut, cx)
	}
	fn shuttle_left(&mut self, cx: &mut Context<Self>) -> bool {
		self.transport(ActionId::ShuttleLeft, cx)
	}
	fn shuttle_stop(&mut self, cx: &mut Context<Self>) -> bool {
		self.transport(ActionId::ShuttleStop, cx)
	}
	fn shuttle_right(&mut self, cx: &mut Context<Self>) -> bool {
		self.transport(ActionId::ShuttleRight, cx)
	}
}

impl<E: AppEngine> EventEmitter<PanelEvent> for ProgramViewerPanel<E> {}

impl<E: AppEngine> EventEmitter<menu::ViewerPanelEvent> for ProgramViewerPanel<E> {}

impl<E: AppEngine> EventEmitter<ContextMenuTriggered> for ProgramViewerPanel<E> {}

impl<E: AppEngine> EventEmitter<PanelFocused> for ProgramViewerPanel<E> {}

impl<E: AppEngine> Focusable for ProgramViewerPanel<E> {
	fn focus_handle(&self, _cx: &App) -> FocusHandle {
		self.focus_handle.clone()
	}
}

impl<E: AppEngine> BasePanel for ProgramViewerPanel<E> {
	fn panel_name(&self) -> &'static str {
		crate::panels::ids::PROGRAM_VIEWER
	}
}

impl<E: AppEngine> Panel for ProgramViewerPanel<E> {
	fn title(&mut self, _window: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
		let name = self
			.engine
			.read(cx)
			.current_sequence()
			.map(|sequence| sequence.name.clone())
			.unwrap_or_default();
		viewer_title("panel.program_viewer", &name)
	}
}

#[cfg(test)]
mod tests;

mod captions;
