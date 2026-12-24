use super::*;
#[path = "help.rs"]
pub(crate) mod help;
fn rect(x: f32, y: f32, w: f32, h: f32) -> Rect {
    Rect::from_min_size(pos2(x, y), vec2(w.max(1.), h.max(1.)))
}
fn fill(ui: &Ui, r: Rect, c: Color32) {
    ui.painter().rect_filled(r, 0, c);
}
fn panel(ui: &Ui, r: Rect) {
    fill(ui, r, WHITE);
    ui.painter()
        .rect_stroke(r, 0, Stroke::new(1., LINE), StrokeKind::Inside);
}
fn line(ui: &Ui, x: f32, y: f32, w: f32) {
    fill(ui, rect(x, y, w, 1.), LINE)
}
fn font(size: f32) -> FontId {
    if size >= 16. {
        FontId::new(size, FontFamily::Name("heading".into()))
    } else {
        FontId::proportional(size)
    }
}
fn label(ui: &Ui, x: f32, y: f32, s: impl AsRef<str>, size: f32, c: Color32) {
    ui.painter()
        .text(pos2(x, y), Align2::LEFT_CENTER, s.as_ref(), font(size), c);
}
fn middle(ui: &Ui, x: f32, y: f32, s: impl AsRef<str>, size: f32, c: Color32) {
    ui.painter()
        .text(pos2(x, y), Align2::CENTER_CENTER, s.as_ref(), font(size), c);
}
fn text_clip(ui: &Ui, r: Rect, s: &str, size: f32, c: Color32) {
    ui.painter()
        .with_clip_rect(r.intersect(ui.clip_rect()))
        .text(
            r.left_center(),
            Align2::LEFT_CENTER,
            s,
            FontId::proportional(size),
            c,
        );
}
fn button(ui: &Ui, r: Rect, s: &str, primary: bool) -> bool {
    button_resp(ui, r, s, primary).clicked()
}
/// Like `button`, but returns the response so callers can add tooltips.
fn button_resp(ui: &Ui, r: Rect, s: &str, primary: bool) -> Response {
    let response = ui.interact(
        r,
        ui.scope_id().with((s, r.min.x as i32, r.min.y as i32)),
        Sense::click(),
    );
    if primary {
        fill(
            ui,
            r,
            if response.hovered() {
                Color32::from_rgb(0, 86, 76)
            } else {
                TEAL
            },
        )
    } else {
        panel(ui, r);
        if response.hovered() {
            fill(ui, r.shrink(1.), Color32::from_rgb(225, 243, 240))
        }
    }
    middle(
        ui,
        r.center().x,
        r.center().y,
        s,
        14.,
        if primary { WHITE } else { INK },
    );
    response.on_hover_cursor(CursorIcon::PointingHand)
}
fn sub(ui: &mut Ui, r: Rect, id: &str) -> Ui {
    let mut u = ui.new_child(
        UiBuilder::new()
            .id_salt(id)
            .max_rect(r)
            .layout(Layout::top_down(Align::Min)),
    );
    u.set_clip_rect(r.intersect(ui.clip_rect()));
    u
}
fn bar(ui: &Ui, r: Rect, f: f32, total: f32) {
    fill(ui, r, Color32::from_rgb(231, 238, 242));
    if total > 0. {
        fill(
            ui,
            rect(r.left(), r.top(), r.width() * total, r.height()),
            BLUE,
        )
    }
    if f > 0. {
        fill(
            ui,
            rect(r.left(), r.top(), r.width() * f, r.height()),
            GREEN,
        )
    }
}
fn folder_icon(ui: &Ui, x: f32, y: f32) {
    let c = Color32::from_rgb(191, 126, 28);
    let p = ui.painter();
    p.rect_filled(rect(x, y - 8., 8., 5.), 1, c);
    p.rect(
        rect(x, y - 6., 18., 13.),
        1,
        Color32::from_rgb(248, 192, 78),
        Stroke::new(1., c),
        StrokeKind::Inside,
    );
    p.line_segment([pos2(x, y - 3.), pos2(x + 18., y - 3.)], Stroke::new(1., c));
}
fn eye(ui: &Ui, r: Rect, unblurred: bool) {
    fill(ui, r, NAVY);
    let p = ui.painter();
    let a = r.center();
    let pts = [
        vec2(-11., 0.),
        vec2(-6., -5.),
        vec2(0., -7.),
        vec2(6., -5.),
        vec2(11., 0.),
        vec2(6., 5.),
        vec2(0., 7.),
        vec2(-6., 5.),
    ];
    p.add(Shape::closed_line(
        pts.iter().map(|x| a + *x).collect(),
        Stroke::new(1.5, WHITE),
    ));
    p.circle_stroke(a, 3., Stroke::new(1.5, WHITE));
    if unblurred {
        p.line_segment(
            [a - vec2(10., 10.), a + vec2(10., 10.)],
            Stroke::new(2., WHITE),
        );
    }
}
fn bold(size: f32) -> FontId {
    FontId::new(size, FontFamily::Name("heading".into()))
}
fn text_width(ui: &Ui, s: &str, f: FontId) -> f32 {
    ui.painter().layout_no_wrap(s.to_string(), f, INK).size().x
}
fn diamond(ui: &Ui, c: Pos2, r: f32, stroke: Stroke) {
    ui.painter().add(Shape::closed_line(
        vec![c + vec2(-r, 0.), c - vec2(0., r), c + vec2(r, 0.), c + vec2(0., r)],
        stroke,
    ));
}
/// Ghost nav button in the app bar; returns (clicked, width).
fn ghost(ui: &Ui, x: f32, name: &str, on: bool, icon: u8) -> (bool, f32) {
    let tw = text_width(ui, name, FontId::proportional(12.));
    let r = rect(x, 7., 10. + 14. + 6. + tw + 10., 26.);
    let resp = ui.interact(r, Id::unique(name), Sense::click());
    let p = ui.painter();
    if on {
        p.rect(
            r,
            4,
            Color32::from_rgb(225, 243, 240),
            Stroke::new(1., Color32::from_rgb(127, 184, 175)),
            StrokeKind::Inside,
        );
    } else if resp.hovered() {
        p.rect_filled(r, 4, Color32::from_rgb(233, 239, 243));
    }
    let ink = if on || resp.hovered() { INK } else { MUTED };
    let s = Stroke::new(1.3, if on { TEAL } else { ink });
    let o = pos2(r.left() + 10., r.center().y - 7.);
    if icon == 0 {
        for (dx, dy) in [(0., 0.), (8., 0.), (0., 8.), (8., 8.)] {
            p.rect_stroke(rect(o.x + dx, o.y + dy, 6., 6.), 1, s, StrokeKind::Inside);
        }
    } else if icon == 2 {
        // Settings: two sliders.
        for (dy, knob) in [(3.5, 9.5), (10.5, 4.5)] {
            p.line_segment([o + vec2(0., dy), o + vec2(knob - 2.5, dy)], s);
            p.line_segment([o + vec2(knob + 2.5, dy), o + vec2(14., dy)], s);
            p.circle_stroke(o + vec2(knob, dy), 2.5, s);
        }
    } else {
        p.add(Shape::closed_line(
            vec![
                o + vec2(0., 2.),
                o + vec2(5., 2.),
                o + vec2(6.5, 4.),
                o + vec2(14., 4.),
                o + vec2(14., 13.),
                o + vec2(0., 13.),
            ],
            s,
        ));
    }
    p.text(
        pos2(r.left() + 30., r.center().y),
        Align2::LEFT_CENTER,
        name,
        FontId::proportional(12.),
        ink,
    );
    (
        resp.on_hover_cursor(CursorIcon::PointingHand).clicked(),
        r.width(),
    )
}
/// Width of the minimise / maximise / close buttons together (3 × 46px, like Windows).
const CAPS: f32 = 138.;
impl Desktop {
    /// Window chrome for the undecorated window: drag area, caption buttons, edge resizing.
    /// Like a native window, the chrome is blocked while a dialog or help is open (egui Modal
    /// blocks every layer below it); Alt+F4 and the taskbar still work then.
    fn window_frame(&mut self, ui: &mut Ui, ctx: &Context, w: f32) {
        let max = ctx.input(|i| i.viewport().maximized.unwrap_or(false));
        // Empty bar space moves the window; double-click toggles maximise. Nav and buttons are
        // added later, so they sit on top of this and keep their own clicks.
        let drag = ui.interact(rect(0., 0., w - CAPS, 39.), Id::unique("bitburrow-drag"), Sense::click_and_drag());
        if drag.double_clicked() {
            ctx.send_viewport_cmd(ViewportCommand::Maximized(!max))
        } else if drag.drag_started_by(PointerButton::Primary) {
            ctx.send_viewport_cmd(ViewportCommand::StartDrag)
        }
        let glyph = Color32::from_rgb(20, 46, 64);
        for (i, tip) in ["Minimise", if max { "Restore" } else { "Maximise" }, "Close"].into_iter().enumerate() {
            let r = rect(w - CAPS + i as f32 * 46., 0., 46., 39.);
            let resp = ui.interact(r, Id::unique(("bitburrow-cap", i)), Sense::click());
            let close = i == 2;
            if resp.hovered() {
                fill(ui, r, if close { Color32::from_rgb(196, 43, 28) } else { Color32::from_rgb(233, 239, 243) })
            }
            let ink = Stroke::new(1., if close && resp.hovered() { WHITE } else { glyph });
            let c = r.center();
            let p = ui.painter();
            match i {
                0 => {
                    p.line_segment([pos2(c.x - 5., c.y + 0.5), pos2(c.x + 5., c.y + 0.5)], ink);
                }
                1 if max => {
                    // Restore: front square plus the corner of the one behind it.
                    p.rect_stroke(Rect::from_min_size(pos2(c.x - 5., c.y - 3.), vec2(7., 7.)), 0., ink, StrokeKind::Inside);
                    p.line_segment([pos2(c.x - 3., c.y - 3.), pos2(c.x - 3., c.y - 5.)], ink);
                    p.line_segment([pos2(c.x - 3., c.y - 5.), pos2(c.x + 5., c.y - 5.)], ink);
                    p.line_segment([pos2(c.x + 5., c.y - 5.), pos2(c.x + 5., c.y + 3.)], ink);
                    p.line_segment([pos2(c.x + 5., c.y + 3.), pos2(c.x + 2., c.y + 3.)], ink);
                }
                1 => {
                    p.rect_stroke(Rect::from_center_size(c, vec2(10., 10.)), 0., ink, StrokeKind::Inside);
                }
                _ => {
                    p.line_segment([pos2(c.x - 5., c.y - 5.), pos2(c.x + 5., c.y + 5.)], ink);
                    p.line_segment([pos2(c.x + 5., c.y - 5.), pos2(c.x - 5., c.y + 5.)], ink);
                }
            }
            if resp.on_hover_text(tip).clicked() {
                ctx.send_viewport_cmd(match i {
                    0 => ViewportCommand::Minimized(true),
                    1 => ViewportCommand::Maximized(!max),
                    _ => ViewportCommand::Close,
                })
            }
        }
    }
    /// No Windows frame either, so draw a 1px border and resize from the edges. Called last so
    /// the edges win hit-testing over page content (scrollbars, status bar) underneath them.
    fn resize_edges(&mut self, ui: &mut Ui, ctx: &Context, w: f32, h: f32) {
        if ctx.input(|i| i.viewport().maximized.unwrap_or(false)) {
            return;
        }
        ui.painter().rect_stroke(rect(0., 0., w, h), 0., Stroke::new(1., LINE), StrokeKind::Inside);
        let e = 5.;
        for (zone, dir, cursor) in [
            (rect(e, 0., w - 2. * e, e), ResizeDirection::North, CursorIcon::ResizeNorth),
            (rect(e, h - e, w - 2. * e, e), ResizeDirection::South, CursorIcon::ResizeSouth),
            (rect(0., e, e, h - 2. * e), ResizeDirection::West, CursorIcon::ResizeWest),
            (rect(w - e, e, e, h - 2. * e), ResizeDirection::East, CursorIcon::ResizeEast),
            (rect(0., 0., e, e), ResizeDirection::NorthWest, CursorIcon::ResizeNorthWest),
            (rect(w - e, 0., e, e), ResizeDirection::NorthEast, CursorIcon::ResizeNorthEast),
            (rect(0., h - e, e, e), ResizeDirection::SouthWest, CursorIcon::ResizeSouthWest),
            (rect(w - e, h - e, e, e), ResizeDirection::SouthEast, CursorIcon::ResizeSouthEast),
        ] {
            let resp = ui.interact(zone, Id::unique(("bitburrow-edge", dir as u8)), Sense::drag()).on_hover_cursor(cursor);
            if resp.drag_started_by(PointerButton::Primary) {
                ctx.send_viewport_cmd(ViewportCommand::BeginResize(dir))
            }
        }
    }
    pub(super) fn draw(&mut self, ui: &mut Ui) {
        let ctx = ui.ctx().clone();
        let w = ui.max_rect().width();
        let h = ui.max_rect().height();
        fill(ui, ui.max_rect(), BG);
        // App bar: logo, nav, watcher chip and help, merged into one 40px strip.
        fill(ui, rect(0., 0., w, 40.), WHITE);
        line(ui, 0., 39., w);
        diamond(ui, pos2(17., 20.), 8., Stroke::new(3., TEAL));
        ui.painter()
            .text(pos2(34., 20.), Align2::LEFT_CENTER, "BitBurrow", bold(14.), INK);
        fill(ui, rect(114., 10., 1., 20.), LINE);
        self.window_frame(ui, &ctx, w);
        // Help and the watcher chip sit left of the three 46px caption buttons.
        let hx = w - CAPS - 21.;
        let help = ui.interact(
            Rect::from_center_size(pos2(hx, 20.), vec2(26., 26.)),
            Id::unique("bitburrow-help-button"),
            Sense::click(),
        );
        // design/window-bar.html .help-btn: 26px circle, #BFCFD9 border, bold muted "?";
        // hover or open turns border and "?" teal on the teal selection tint.
        let lit = help.hovered() || self.help;
        ui.painter().circle(
            pos2(hx, 20.),
            12.5,
            if lit { Color32::from_rgb(225, 243, 240) } else { WHITE },
            Stroke::new(1., if lit { TEAL } else { Color32::from_rgb(191, 207, 217) }),
        );
        ui.painter().text(
            pos2(hx, 20.),
            Align2::CENTER_CENTER,
            "?",
            bold(13.),
            if lit { TEAL } else { MUTED },
        );
        if help
            .on_hover_cursor(CursorIcon::PointingHand)
            .on_hover_text("What is BitBurrow? (F1)")
            .clicked()
            && self.dialog.is_empty()
        {
            self.help = true
        }
        if self.dialog.is_empty() && ctx.input(|i| i.key_pressed(Key::F1)) {
            self.help = !self.help
        }
        let (chip, dot) = if self.watch.is_some() {
            ("Watching sources", GREEN)
        } else {
            ("Not watching", Color32::from_rgb(160, 176, 188))
        };
        let tw = text_width(ui, chip, FontId::proportional(11.));
        let c = rect(hx - 23. - tw - 26., 11., tw + 26., 18.);
        ui.painter()
            .rect(c, 9, BG, Stroke::new(1., LINE), StrokeKind::Inside);
        ui.painter()
            .circle_filled(pos2(c.left() + 10., c.center().y), 3., dot);
        ui.painter().text(
            pos2(c.left() + 18., c.center().y),
            Align2::LEFT_CENTER,
            chip,
            FontId::proportional(11.),
            MUTED,
        );
        let locked = !self.dialog.is_empty() || self.help;
        // Scoped so the lock (disabled nav and page) doesn't reach the window edges drawn after.
        ui.scope(|ui| {
            if locked {
                ui.disable()
            }
            let mut x = 124.;
            for (name, on, icon) in [
                ("Dashboard", !self.settings && !self.collect, 0),
                ("Collect files", !self.settings && self.collect, 1),
                ("Settings", self.settings, 2),
            ] {
                let (clicked, width) = ghost(ui, x, name, on, icon);
                x += width + 4.;
                if clicked {
                    if self.builder.as_ref().is_some_and(|b| !b.selected.is_empty()) {
                        // Ticked files would be lost: ask first, then go where the user clicked.
                        self.nav_to = Some(name);
                        self.dialog = "Discard collection".into();
                    } else {
                        self.builder = None;
                        self.go(name);
                    }
                }
            }
            if self.builder.is_some() {
                self.builder_ui(ui, w, h)
            } else if self.settings {
                self.settings_page(ui, w, h)
            } else if self.collect {
                self.workspace(ui, w, h)
            } else {
                self.dashboard(ui, w, h)
            }
            if self.builder.is_none() && (self.settings || !self.collect) {
                self.changes_strip(ui, rect(20., h - 24. - 52., w - 40., 40.));
            }
            self.statusbar(ui, w, h);
            self.undo_toast(ui, w, h);
            self.notice_toast(ui, w, h);
        });
        self.resize_edges(ui, &ctx, w, h);
        let can_drop = !locked && self.task.is_none() && self.builder.is_none();
        let hovered = ctx.input(|i| i.raw.hovered_files.clone());
        if can_drop && !hovered.is_empty() {
            let r = rect(0., 40., w, h - 64.);
            let p = ctx.layer_painter(LayerId::new(Order::Foreground, Id::unique("bitburrow-drop")));
            p.rect_filled(r, 0, Color32::from_rgba_unmultiplied(243, 246, 248, 230));
            p.rect_stroke(
                r.shrink(14.),
                8,
                Stroke::new(2., TEAL),
                StrokeKind::Inside,
            );
            p.text(
                r.center() - vec2(0., 12.),
                Align2::CENTER_CENTER,
                "Drop folders to add them as sources",
                bold(18.),
                INK,
            );
            let files = hovered
                .iter()
                .any(|f| f.path.as_ref().is_some_and(|p| !p.is_dir()));
            let note = if files {
                "Single files can't be added on their own. Drop the folder that holds them."
            } else {
                "BitBurrow scans them and watches for new files. Nothing is moved."
            };
            p.text(
                r.center() + vec2(0., 16.),
                Align2::CENTER_CENTER,
                note,
                FontId::proportional(13.),
                if files {
                    Color32::from_rgb(122, 78, 6)
                } else {
                    MUTED
                },
            );
        }
        if can_drop {
            let drops = ctx.input(|i| i.raw.dropped_files.clone());
            if !drops.is_empty() {
                let mut any = false;
                let mut ignored = false;
                for d in drops {
                    let path = d.path();
                    if path.is_dir() {
                        let path = path.to_string_lossy().to_string();
                        let list = &mut self.profiles[self.idx].sources;
                        if !list.iter().any(|x| x.eq_ignore_ascii_case(&path)) {
                            list.push(path);
                            any = true
                        }
                    } else {
                        ignored = true
                    }
                }
                if any {
                    self.go("Collect files");
                    self.store();
                    self.scan(&ctx)
                }
                if ignored {
                    self.status =
                        "Single files can't be added on their own. Drop the folder that holds them."
                            .into()
                }
            }
        }
        self.apply_action(&ctx);
        self.dialog(&ctx);
        self.help_modal(&ctx);
    }
    /// What automatic scans found, with a way to each part of it. Returns whether there is anything to show.
    fn changes_strip(&mut self, ui: &mut Ui, r: Rect) -> bool {
        let tally = self.changes.tally(&self.files);
        if tally == Tally::default() {
            return false;
        }
        ui.painter().rect(r, 6, Color32::from_rgb(225, 243, 240), Stroke::new(1., TEAL), StrokeKind::Inside);
        let mut x = r.right() - 8.;
        let mut place = |width: f32| {
            x -= width + 6.;
            rect(x + 6., r.top() + 6., width, 28.)
        };
        if button(ui, place(28.), "×", false) {
            self.changes.clear()
        }
        if tally.ready > 0 && button(ui, place(84.), "Back up", true) {
            self.backup_changes = true
        }
        for (count, name, view, filter) in [
            (tally.explicit, "Explicit", View::Explicit, "Explicit"),
            (tally.review, "Review", View::Folders, "Review"),
            (tally.ready, "Ready", View::Folders, "General"),
        ] {
            if count > 0 && button(ui, place(104.), &format!("{name} ({})", num(count)), false) {
                self.set_view(view, filter)
            }
        }
        text_clip(ui, rect(r.left() + 16., r.top(), x - r.left() - 24., 40.), &tally.text(), 13., INK);
        true
    }
    fn undo_toast(&mut self, ui: &mut Ui, w: f32, h: f32) {
        let ctx = ui.ctx().clone();
        let now = ctx.input(|i| i.time);
        if self.undo.as_ref().is_some_and(|u| now - u.at > 8.) {
            self.undo = None
        }
        let Some(u) = &self.undo else { return };
        ctx.request_repaint_after(std::time::Duration::from_millis(250));
        let free = self.dialog.is_empty()
            && !self.help
            && ctx.memory(|m| m.focused().is_none());
        if free && !ctx.input(|i| i.modifiers.shift) && ctx.input_mut(|i| i.consume_key(Modifiers::COMMAND, Key::Z)) {
            self.undo_last(&ctx);
            return;
        }
        let text = u.text.clone();
        let tw = text_width(ui, &text, FontId::proportional(13.));
        let width = 18. + tw + 18. + 40. + 12. + 44. + 14. + 18.;
        let r = rect((w - width) * 0.5, h - 24. - 16. - 40., width, 40.);
        let p = ctx.layer_painter(LayerId::new(Order::Foreground, Id::unique("bitburrow-toast")));
        p.rect_filled(r.translate(vec2(0., 3.)), 6, Color32::from_rgba_unmultiplied(17, 43, 59, 40));
        p.rect_filled(r, 6, NAVY);
        p.text(
            pos2(r.left() + 18., r.center().y),
            Align2::LEFT_CENTER,
            &text,
            FontId::proportional(13.),
            WHITE,
        );
        let mint = Color32::from_rgb(117, 223, 197);
        let ux = r.left() + 18. + tw + 18.;
        let undo_r = rect(ux - 6., r.top() + 8., 52., 24.);
        let undo = ui.interact(undo_r, Id::unique("bitburrow-undo"), Sense::click());
        if undo.hovered() {
            p.rect_filled(undo_r, 4, Color32::from_rgb(31, 62, 82));
        }
        p.text(pos2(ux, r.center().y), Align2::LEFT_CENTER, "Undo", bold(13.), mint);
        p.text(
            pos2(ux + 52., r.center().y),
            Align2::LEFT_CENTER,
            "Ctrl+Z",
            FontId::proportional(11.),
            Color32::from_rgb(169, 188, 200),
        );
        let close_r = rect(r.right() - 32., r.top() + 8., 24., 24.);
        let close = ui.interact(close_r, Id::unique("bitburrow-undo-close"), Sense::click());
        p.text(
            close_r.center(),
            Align2::CENTER_CENTER,
            "✕",
            FontId::proportional(12.),
            if close.hovered() { WHITE } else { Color32::from_rgb(169, 188, 200) },
        );
        if undo
            .on_hover_cursor(CursorIcon::PointingHand)
            .on_hover_text("Undo the last change (Ctrl+Z)")
            .clicked()
        {
            self.undo_last(&ctx)
        } else if close.on_hover_cursor(CursorIcon::PointingHand).clicked() {
            self.undo = None
        }
    }
    /// Shown for 8 seconds, counted only while the window is in front: opening a file puts another one there.
    fn notice_toast(&mut self, ui: &Ui, w: f32, h: f32) {
        let ctx = ui.ctx();
        let Some((text, since)) = &mut self.notice else { return };
        if !ctx.input(|i| i.focused) {
            *since = Instant::now()
        }
        if since.elapsed().as_secs() >= 8 {
            self.notice = None;
            return;
        }
        ctx.request_repaint_after(Duration::from_millis(250));
        let width = text_width(ui, text, FontId::proportional(13.)) + 36.;
        let above = if self.undo.is_some() { 48. } else { 0. };
        let r = rect((w - width) * 0.5, h - 24. - 16. - 40. - above, width, 40.);
        let p = ctx.layer_painter(LayerId::new(Order::Foreground, Id::unique("bitburrow-notice")));
        p.rect_filled(r.translate(vec2(0., 3.)), 6, Color32::from_rgba_unmultiplied(17, 43, 59, 40));
        p.rect_filled(r, 6, NAVY);
        p.text(r.center(), Align2::CENTER_CENTER, text, FontId::proportional(13.), WHITE);
    }
    fn statusbar(&self, ui: &Ui, w: f32, h: f32) {
        let r = rect(0., h - 24., w, 24.);
        fill(ui, r, WHITE);
        line(ui, 0., h - 24., w);
        let summary;
        let message = if let Some(t) = &self.task {
            match t.cmd.as_str() {
                "load" => "Loading local catalog…",
                "edit" => "Saving changes…",
                "pick" => "Choose a folder in the Windows dialog…",
                "thumb" => "Loading preview…",
                "copy" => "Copying and verifying files…",
                "restore" => "Restoring files from the backup…",
                "retire" => "Removing the burrow from the drive…",
                "cleancheck" => "Checking every original against its copy…",
                "clean" => "Deleting verified originals…",
                _ => "Scanning sources…",
            }
        } else if self.status.is_empty() {
            summary = format!(
                "Local catalog  ·  Originals remain in place  ·  {} backup location{}  ·  {} files",
                self.profiles.len(),
                if self.profiles.len() == 1 { "" } else { "s" },
                num(self.files.len())
            );
            &summary
        } else {
            &self.status
        };
        text_clip(ui, rect(12., h - 24., w - 280., 24.), message, 11., MUTED);
        ui.painter().text(
            pos2(w - 12., h - 12.),
            Align2::RIGHT_CENTER,
            concat!("Local processing  ·  BitBurrow ", env!("CARGO_PKG_VERSION"), "  ·  x64"),
            FontId::proportional(11.),
            MUTED,
        );
    }
    fn settings_page(&mut self, ui: &mut Ui, w: f32, h: f32) {
        let x = 20.;
        let width = (w - x * 2.).min(760.);
        label(ui, x, 80., "Settings", 29., INK);
        label(ui, x, 110., "They apply to every backup location.", 14., MUTED);
        let mut page = sub(ui, rect(x, 138., width, h - 138. - 24.), "settings");
        // The card is as tall as its text, which wraps differently at every width.
        Frame::new().fill(WHITE).stroke(Stroke::new(1., LINE)).inner_margin(20.).show(&mut page, |ui| self.video_setting(ui));
    }
    fn video_setting(&mut self, ui: &mut Ui) {
        let note = |ui: &mut Ui, s: String| ui.label(RichText::new(s).size(13.).color(MUTED));
        ui.set_width(ui.available_width());
        ui.label(RichText::new("Video check speed").font(bold(19.)));
        note(ui, "A scan checks single frames of each video for explicit content and motorcycles.".into());
        ui.add_space(12.);
        for (check, name, what) in [
            (VideoCheck::Quick, "Quick", "For a first look at a large collection. Short explicit scenes are the most likely to be missed."),
            (VideoCheck::Balanced, "Balanced", "The default. Short explicit scenes in long videos can be missed."),
            (VideoCheck::Thorough, "Thorough", "One frame for every 5 seconds, so long videos take much longer. Only scenes shorter than that can be missed."),
        ] {
            let on = self.prefs.video_check == check;
            if ui.radio(on, RichText::new(name).font(bold(15.)).color(if on { TEAL } else { INK })).clicked() && !on {
                self.prefs.video_check = check;
                store_prefs(&self.prefs)
            }
            Frame::new().inner_margin(Margin { left: 24, ..Default::default() }).show(ui, |ui| {
                note(ui, format!("{} frames for a clean 10-minute video. {what}", frames_checked(600, check)))
            });
            ui.add_space(8.);
        }
        note(ui, "A scan looks closer wherever a frame seems suspicious.".into());
        note(ui, "Changes apply from your next scan. Videos that were checked at least as thoroughly, or are already backed up, aren't checked again.".into());
    }
    fn choose_profile(&mut self, ui: &mut Ui, r: Rect) {
        let mut menu = sub(ui, r, "profile");
        let mut chosen = self.idx;
        menu.add_enabled_ui(self.task.is_none(), |ui| {
            ComboBox::from_id_salt("backup")
                .width(r.width() - 2.)
                .selected_text(&self.profile().name)
                .show_ui(ui, |ui| {
                    for (i, p) in self.profiles.iter().enumerate() {
                        ui.selectable_value(&mut chosen, i, &p.name)
                            .on_hover_text(&p.root);
                    }
                });
        });
        if chosen != self.idx {
            self.idx = chosen;
            let collect = self.collect;
            self.set_view(View::Folders, "General");
            self.collect = collect;
            self.load(ui.ctx())
        }
    }
    fn dashboard(&mut self, ui: &mut Ui, w: f32, h: f32) {
        let x = 20.;
        let width = w - x * 2.;
        let a = (width - 18.) * 0.52;
        let b = width - a - 18.;
        let x2 = x + a + 18.;
        label(ui, x, 80., "Backup dashboard", 29., INK);
        label(
            ui,
            x,
            110.,
            format!(
                "{} copied   ·   {} backup location{}",
                size(self.profiles.iter().map(|p| p.stored).sum()),
                self.profiles.len(),
                if self.profiles.len() == 1 { "" } else { "s" }
            ),
            14.,
            MUTED,
        );
        let add = button_resp(ui, rect(w - x - 332., 70., 147., 38.), "+  Add backup", false)
            .on_hover_text("Add a drive or folder that BitBurrow copies files to. Originals are never moved.");
        if add.clicked() && self.task.is_none() {
            self.pick(ui.ctx(), "destination")
        }
        if button(
            ui,
            rect(w - x - 174., 70., 174., 38.),
            "+   Collect files",
            true,
        ) {
            self.collect = true
        }
        let top = 138.;
        let cardh = (h * 0.395).clamp(265., 334.);
        panel(ui, rect(x, top, a, cardh));
        panel(ui, rect(x2, top, b, cardh));
        label(ui, x + 20., top + 34., "Copy progress", 19., INK);
        self.choose_profile(ui, rect(x + a - 205., top + 18., 185., 36.));
        let profile = self.profile().clone();
        let center = pos2(x + a * 0.25, top + cardh * 0.5 + 6.);
        let radius = ((cardh - 150.) / 2.).min(a * 0.2);
        let percent = profile.copied as f32 / profile.total.max(1) as f32;
        ui.painter().circle_stroke(
            center,
            radius - 9.,
            Stroke::new(18., if profile.total == 0 { LINE } else { BLUE }),
        );
        if percent > 0. {
            let arc = (0..=160)
                .map(|i| {
                    center
                        + Vec2::angled(std::f32::consts::TAU * (i as f32 / 160. * percent - 0.25))
                            * radius
                })
                .collect();
            ui.painter().add(Shape::line(arc, Stroke::new(18., GREEN)));
        }
        middle(ui, center.x, center.y - 10., num(profile.total), 30., INK);
        middle(
            ui,
            center.x,
            center.y + 16.,
            if radius < 71. {
                "Collected"
            } else {
                "Virtually collected"
            },
            12.,
            MUTED,
        );
        for (i, (tag, n, c)) in [
            ("Not yet copied", profile.total - profile.copied, BLUE),
            ("Copied", profile.copied, GREEN),
        ]
        .iter()
        .enumerate()
        {
            let lx = x + a * 0.54;
            let ly = center.y - 45. + i as f32 * 64.;
            fill(ui, rect(lx, ly - 5., 11., 11.), *c);
            label(ui, lx + 19., ly, tag, 14., MUTED);
            label(ui, lx + 19., ly + 25., num(*n), 24., INK);
            if i == 0 && *n > 0 {
                let ready = profile
                    .total
                    .saturating_sub(profile.copied + profile.held + profile.private);
                let nw = text_width(ui, &num(*n), font(24.));
                let mut cx = lx + 19. + nw + 12.;
                for (k, word, ink) in [
                    (ready, "ready", TEAL),
                    (profile.held, "to review", Color32::from_rgb(122, 78, 6)),
                ] {
                    if k == 0 {
                        continue;
                    }
                    let t = format!("{} {word}", num(k));
                    let tw = text_width(ui, &t, FontId::proportional(11.));
                    let r = rect(cx, ly + 16., tw + 14., 18.);
                    ui.painter().rect(r, 9, BG, Stroke::new(1., LINE), StrokeKind::Inside);
                    ui.painter().text(
                        r.center(),
                        Align2::CENTER_CENTER,
                        t,
                        FontId::proportional(11.),
                        ink,
                    );
                    cx += r.width() + 6.;
                }
            }
        }
        let bot = top + cardh;
        line(ui, x + 20., bot - 45., a - 40.);
        text_clip(
            ui,
            rect(x + 20., bot - 41., a - 145., 37.),
            &profile.root,
            14.,
            MUTED,
        );
        label(
            ui,
            x + a - 120.,
            bot - 23.,
            format!("{:.1}% copied", percent * 100.),
            14.,
            TEAL,
        );
        label(ui, x2 + 20., top + 31., "Storage by backup", 19., INK);
        label(
            ui,
            x2 + 20.,
            top + 55.,
            "Copied size / total collection size",
            14.,
            MUTED,
        );
        let max = self
            .profiles
            .iter()
            .map(|p| p.bytes)
            .max()
            .unwrap_or(0)
            .max(1) as f32;
        let mut bars = sub(
            ui,
            rect(x2 + 10., top + 74., b - 20., cardh - 113.),
            "storage",
        );
        let mut change = None;
        let mut menu_action: Option<(usize, &str)> = None;
        let busy = self.task.is_some();
        ScrollArea::vertical().show(&mut bars, |ui| {
            for (i, p) in self.profiles.iter().enumerate() {
                let (r, resp) =
                    ui.allocate_exact_size(vec2(ui.available_width() - 5., 48.), Sense::click());
                if i == self.idx || resp.hovered() {
                    fill(ui, r, Color32::from_rgb(236, 245, 249))
                }
                if i == self.idx {
                    fill(ui, rect(r.left(), r.top(), 3., r.height()), BLUE)
                }
                text_clip(
                    ui,
                    rect(r.left() + 12., r.top(), r.width() - 210., 28.),
                    &p.name,
                    14.,
                    INK,
                );
                let nw = text_width(ui, &p.name, FontId::proportional(14.)).min(r.width() - 210.);
                let more = ui.interact(
                    rect(r.left() + 12. + nw + 6., r.top() + 4., 22., 20.),
                    Id::unique(("bitburrow-location-menu", i)),
                    Sense::click(),
                );
                if more.hovered() {
                    ui.painter().rect_filled(more.rect, 3, Color32::from_rgb(220, 232, 239));
                }
                for k in [-5., 0., 5.] {
                    ui.painter()
                        .circle_filled(more.rect.center() + vec2(k, 0.), 1.6, MUTED);
                }
                Popup::menu(&more.on_hover_text("Location options")).show(|ui| {
                    ui.label(
                        RichText::new(format!("{}  ·  {}", p.name, p.root))
                            .size(11.)
                            .color(MUTED),
                    );
                    ui.separator();
                    if ui.add_enabled(!busy, Button::new("Rename…")).clicked() {
                        menu_action = Some((i, "Rename location"));
                    }
                    if ui.button("Show in Explorer").clicked() {
                        menu_action = Some((i, "Explorer"));
                    }
                    ui.separator();
                    let remove = ui
                        .add_enabled(
                            !busy,
                            Button::new(RichText::new("Remove location…").color(RED)),
                        )
                        .on_disabled_hover_text("Wait for the current task to finish");
                    if remove.clicked() {
                        menu_action = Some((i, "Remove location"));
                    }
                    ui.label(
                        RichText::new("Your copies always stay on the drive")
                            .size(11.)
                            .color(MUTED),
                    );
                });
                ui.painter().text(
                    r.right_top() + vec2(-10., 14.),
                    Align2::RIGHT_CENTER,
                    format!("{} / {}", size(p.stored), size(p.bytes)),
                    FontId::proportional(14.),
                    TEAL,
                );
                bar(
                    ui,
                    rect(r.left() + 12., r.top() + 30., r.width() - 24., 9.),
                    p.stored as f32 / max,
                    p.bytes as f32 / max,
                );
                if resp.clicked() {
                    change = Some(i)
                }
            }
        });
        if let Some((i, what)) = menu_action {
            change = None;
            match what {
                "Explorer" => {
                    let _ = std::process::Command::new("explorer")
                        .arg(&self.profiles[i].root)
                        .spawn();
                }
                "Rename location" => {
                    self.target = i;
                    self.value = self.profiles[i].name.clone();
                    self.dialog = what.into();
                }
                _ => {
                    self.target = i;
                    // Tidying up the drive is the default; the dialog turns it off for a missing drive.
                    self.tidy = true;
                    self.dialog = what.into();
                }
            }
        }
        if let Some(i) = change
            && self.task.is_none()
        {
            self.idx = i;
            self.load(ui.ctx())
        }
        for (i, (name, c)) in [("Copied", GREEN), ("Not yet copied", BLUE)]
            .iter()
            .enumerate()
        {
            let px = x2 + 22. + i as f32 * 99.;
            fill(ui, rect(px, bot - 27., 10., 10.), *c);
            label(ui, px + 17., bot - 22., name, 13., MUTED)
        }
        let y = bot + 17.;
        let mut actions = vec![];
        if self.offline {
            actions.push((
                format!("Connect {}", profile.name),
                "The backup location can't be found. It loads by itself once the drive is back.",
                "Try again",
                "Load",
            ))
        } else if profile.total == 0 {
            actions.push((
                "Scan your first source folder".to_string(),
                "Choose a source or scan the backup location itself.",
                "Collect files",
                "General",
            ))
        }
        if profile.held > 0 && !self.offline {
            actions.push((
                format!("Review {} uncertain files", num(profile.held)),
                "Held files stay out of automatic copies.",
                "Review files",
                "Review",
            ))
        }
        let ready = profile
            .total
            .saturating_sub(profile.copied + profile.held + profile.private);
        let ready_note = {
            let bytes = ready_bytes(&self.files);
            // While the catalog loads the file list is empty, so a byte sum would read 0 B.
            if self.task.as_ref().is_some_and(|t| t.cmd == "load") {
                "Loading the catalog…".to_string()
            } else if profile.held > 0 {
                format!(
                    "{}  ·  {} {} wait for review first",
                    size(bytes),
                    num(profile.held),
                    if profile.held == 1 { "file" } else { "files" }
                )
            } else {
                format!("{}  ·  copies are verified, originals stay in place", size(bytes))
            }
        };
        if ready > 0 && !self.offline {
            actions.push((
                format!("{} files ready to copy", num(ready)),
                ready_note.as_str(),
                "Back up ready files",
                "Backup",
            ))
        }
        if profile.total > 0 && profile.copied == profile.total && !self.offline {
            actions.push((
                "All indexed files copied".into(),
                "Scan again to check for changes.",
                "Collect files",
                "General",
            ))
        }
        if profile.cleanable() && !self.offline {
            actions.push((
                "Free up space on your sources".into(),
                "Optional. Deletes originals only after re-verifying every copy.",
                "Delete source files…",
                "Clean",
            ))
        }
        if !self.offline {
            actions.push((
                format!("Explicit   ·   {} pending separately", num(profile.private)),
                "Isolated from ordinary folders and collections.",
                "Open Explicit",
                "Explicit",
            ))
        }
        panel(
            ui,
            rect(
                x,
                y,
                width,
                (h - y - 42.).min(60. + actions.len() as f32 * 70.),
            ),
        );
        label(
            ui,
            x + 21.,
            y + 29.,
            format!("Recommended actions   ·   {}", profile.name),
            19.,
            INK,
        );
        let mut area = sub(
            ui,
            rect(x + 20., y + 54., width - 40., h - y - 103.),
            "next",
        );
        ScrollArea::vertical().show(&mut area, |ui| {
            for (title, note, cta, target) in actions {
                let (_, r) = ui.allocate_space(vec2(ui.available_width() - 8., 62.));
                let color = if target == "Explicit" || target == "Clean" { RED } else { TEAL };
                line(ui, r.left(), r.top(), r.width());
                fill(ui, rect(r.left(), r.top() + 14., 4., 34.), color);
                label(ui, r.left() + 16., r.top() + 21., title, 16., INK);
                label(ui, r.left() + 16., r.top() + 43., note, 13., MUTED);
                if button(
                    ui,
                    rect(r.right() - 169., r.top() + 13., 169., 36.),
                    cta,
                    matches!(target, "Backup" | "Load") || profile.total == 0 && target == "General",
                ) {
                    if target == "Load" {
                        if self.task.is_none() {
                            self.load(ui.ctx())
                        }
                    } else if target == "Clean" {
                        if self.task.is_none() {
                            self.check_cleanup(ui.ctx())
                        }
                    } else if target == "Explicit" {
                        self.set_view(View::Explicit, "Explicit")
                    } else if target == "Backup" {
                        self.set_view(View::Folders, "General");
                        self.copy_dialog(ui.ctx(), false, false)
                    } else {
                        self.set_view(View::Folders, target)
                    }
                }
            }
        });
    }

    fn workspace(&mut self, ui: &mut Ui, w: f32, h: f32) {
        let ctx = ui.ctx().clone();
        let idle = self.task.is_none();
        label(ui, 21., 77., "Collect files", 24., INK);
        self.choose_profile(ui, rect(161., 61., 183., 37.));
        let right = w - 20.;
        text_clip(
            ui,
            rect(359., 58., w - 684., 38.),
            &self.profile().root,
            14.,
            MUTED,
        );
        if button(
            ui,
            rect(right - 280., 59., 134., 37.),
            &format!("Sources ({})", self.profile().sources.len()),
            false,
        ) {
            self.locations = !self.locations
        }
        if button(
            ui,
            rect(right - 137., 59., 137., 37.),
            "+  Open folder…",
            false,
        ) && idle
        {
            self.pick(&ctx, "source")
        }
        let mut top = 112.;
        let busy_note = self.task.as_ref().map(|t| {
            if t.cmd == "copy" {
                format!(
                    "Disabled while {} is being copied. Wait for it to finish, or cancel it below.",
                    self.profile().name
                )
            } else {
                "Disabled while BitBurrow is working. Wait for it to finish, or cancel it below.".to_owned()
            }
        });
        if self.scan_errors > 0 {
            let r = rect(20., top, w - 40., 40.);
            ui.painter().rect(
                r,
                6,
                Color32::from_rgb(253, 240, 243),
                Stroke::new(1., Color32::from_rgb(232, 170, 186)),
                StrokeKind::Inside,
            );
            label(
                ui,
                36.,
                top + 20.,
                format!(
                    "{} {} could not be read during the last scan. They were skipped; nothing was changed.",
                    num(self.scan_errors as usize),
                    if self.scan_errors == 1 { "file" } else { "files" }
                ),
                13.,
                RED,
            );
            if button(ui, rect(right - 112., top + 6., 70., 28.), "Retry", false) && idle {
                self.scan(&ctx)
            }
            if button(ui, rect(right - 36., top + 6., 28., 28.), "✕", false) {
                self.scan_errors = 0
            }
            top += 48.;
        }
        let away = if self.offline {
            Some("The backup location can't be found. Connect its drive; the catalog loads by itself once it is back.".to_owned())
        } else if self.missing.is_empty() {
            None
        } else {
            Some(format!(
                "Can't find {}. Files from there stay listed as they were; the other sources were scanned.",
                self.missing.join(", ")
            ))
        };
        if let Some(text) = away {
            let r = rect(20., top, w - 40., 40.);
            ui.painter().rect(
                r,
                6,
                Color32::from_rgb(253, 246, 232),
                Stroke::new(1., Color32::from_rgb(232, 201, 140)),
                StrokeKind::Inside,
            );
            text_clip(ui, rect(36., top, w - 180., 40.), &text, 13., Color32::from_rgb(122, 78, 6));
            if button(ui, rect(right - 98., top + 6., 90., 28.), "Try again", false) && idle {
                if self.offline {
                    self.load(&ctx)
                } else {
                    self.scan(&ctx)
                }
            }
            top += 48.;
        }
        let undetected = self.files.iter().filter(|f| f.undetected()).count();
        if undetected > 0 {
            let r = rect(20., top, w - 40., 40.);
            ui.painter().rect(
                r,
                6,
                Color32::from_rgb(253, 246, 232),
                Stroke::new(1., Color32::from_rgb(232, 201, 140)),
                StrokeKind::Inside,
            );
            text_clip(
                ui,
                rect(36., top, w - 190., 40.),
                &format!(
                    "Explicit detection is off: model files missing or damaged. {} {} in Review. Reinstall BitBurrow to fix it.",
                    num(undetected),
                    if undetected == 1 { "photo or video waits" } else { "photos and videos wait" }
                ),
                13.,
                Color32::from_rgb(122, 78, 6),
            );
            if button(ui, rect(right - 98., top + 6., 90., 28.), "Scan again", false) && idle {
                self.scan(&ctx)
            }
            top += 48.;
        }
        if self.changes_strip(ui, rect(20., top, w - 40., 40.)) {
            top += 48.;
        }
        if self.review_banner {
            let r = rect(20., top, w - 40., 40.);
            ui.painter().rect(
                r,
                6,
                Color32::from_rgb(253, 246, 232),
                Stroke::new(1., Color32::from_rgb(232, 201, 140)),
                StrokeKind::Inside,
            );
            label(
                ui,
                36.,
                top + 20.,
                "Some files wait in Review until you sort them.",
                13.,
                Color32::from_rgb(122, 78, 6),
            );
            if button(ui, rect(right - 178., top + 6., 100., 28.), "Review now", true) {
                self.review_banner = false;
                self.set_view(View::Folders, "Review")
            }
            if button(ui, rect(right - 72., top + 6., 64., 28.), "Later", false) {
                self.review_banner = false
            }
            top += 48.;
        }
        if self.locations {
            let mut remove: Option<String> = None;
            let mut sources = sub(ui, rect(21., top, w - 42., 82.), "sources");
            ScrollArea::vertical().show(&mut sources, |ui| {
                if self.profile().sources.is_empty() {
                    ui.label(
                        "No additional sources. Scan only will scan the backup location itself.",
                    );
                }
                for p in self.profile().sources.iter() {
                    ui.horizontal(|ui| {
                        if ui
                            .add_enabled(idle, Button::new("Remove").small())
                            .on_disabled_hover_text(busy_note.clone().unwrap_or_default())
                            .on_hover_text("Stop watching this folder. Nothing is deleted.")
                            .clicked()
                        {
                            remove = Some(p.clone())
                        }
                        ui.label(p);
                    });
                }
                ui.label("Drop one or more folders onto this window to add and scan them.");
            });
            if let Some(path) = remove
                && idle
            {
                self.value = path;
                self.dialog = "Remove source".into();
            }
            top += 90.;
        }
        let p = self.profile().clone();
        let busy = self
            .task
            .as_ref()
            .is_some_and(|t| matches!(t.cmd.as_str(), "scan" | "standalone" | "copy" | "restore"));
        let cw = w - 40.;
        let cw1 = if busy { 173. } else { 86. };
        panel(ui, rect(20., top, cw, cw1));
        for (x, n, caption) in [
            (39., p.total, "Virtually collected"),
            (190., p.total.saturating_sub(p.copied), "Not yet copied"),
        ] {
            label(ui, x, top + 30., num(n), 21., INK);
            label(ui, x, top + 57., caption, 13., MUTED);
        }
        let percent = p.copied as f32 / p.total.max(1) as f32;
        label(
            ui,
            332.,
            top + 31.,
            format!("{} copied", num(p.copied)),
            15.,
            INK,
        );
        label(
            ui,
            right - 358.,
            top + 31.,
            format!("{:.1}%", percent * 100.),
            13.,
            MUTED,
        );
        bar(ui, rect(332., top + 52., w - 650., 7.), percent, 0.);
        let mut scan = button_resp(ui, rect(right - 270., top + 24., 97., 38.), "Scan only", false);
        let mut start = button_resp(
            ui,
            rect(right - 162., top + 24., 143., 38.),
            if self.view == View::Explicit {
                "Back up Explicit"
            } else {
                "Start backup"
            },
            true,
        );
        if let Some(note) = &busy_note {
            scan = scan.on_hover_text(note);
            start = start.on_hover_text(note);
        }
        if scan.clicked() && idle {
            self.scan(&ctx)
        }
        if start.clicked() && idle {
            self.copy_dialog(&ctx, false, false)
        }
        if busy && let Some(t) = self.task.as_mut() {
            let pr = &t.progress;
            let index = pr["index"].as_u64().unwrap_or(0);
            let total = pr["total"].as_u64().unwrap_or(0);
            let file = pr["file"].as_str().unwrap_or("Preparing…");
            line(ui, 20., top + 84., cw);
            fill(
                ui,
                rect(21., top + 85., cw - 2., 86.),
                Color32::from_rgb(248, 251, 252),
            );
            label(
                ui,
                39.,
                top + 106.,
                format!(
                    "{}     ·     {} / {}",
                    if t.paused {
                        "Paused"
                    } else if t.cmd == "copy" {
                        "Copying and verifying"
                    } else if t.cmd == "restore" {
                        "Restoring and checking"
                    } else {
                        "Scanning sources"
                    },
                    num(index as usize),
                    num(total as usize)
                ),
                15.,
                TEAL,
            );
            text_clip(ui, rect(39., top + 117., w - 390., 24.), file, 14., MUTED);
            bar(
                ui,
                rect(39., top + 152., cw - 38., 6.),
                index as f32 / total.max(1) as f32,
                0.,
            );
            if pr["skip"] == true
                && button(
                    ui,
                    rect(right - 294., top + 101., 90., 35.),
                    "Skip file",
                    false,
                )
            {
                let _ = t.tx.send(format!("skip {}", pr["seq"]));
            }
            if button(
                ui,
                rect(right - 194., top + 101., 82., 35.),
                if t.paused { "Resume" } else { "Pause" },
                false,
            ) {
                t.paused = !t.paused;
                let _ =
                    t.tx.send(if t.paused { "pause" } else { "resume" }.to_owned());
            }
            if button(
                ui,
                rect(right - 102., top + 101., 83., 35.),
                "Cancel",
                false,
            ) {
                let _ = t.tx.send("cancel".into());
            }
        }
        top += cw1;
        for (v, x, width, title) in [
            (View::Folders, 20., 138., "Default folders".to_owned()),
            (View::Collections, 158., 123., "Collections".into()),
            (
                View::Explicit,
                281.,
                142.,
                format!(
                    "Explicit ({})",
                    num(self.files.iter().filter(|x| x.private()).count())
                ),
            ),
        ] {
            let r = rect(x, top, width, 49.);
            let resp = ui.interact(r, Id::unique(("tab", x as usize)), Sense::click());
            if resp.hovered() {
                fill(ui, r, Color32::from_rgb(232, 240, 244))
            }
            let c = if v == View::Explicit {
                RED
            } else if v == self.view {
                TEAL
            } else {
                MUTED
            };
            middle(ui, r.center().x, r.center().y, title, 15., c);
            if self.view == v {
                fill(ui, rect(x, top + 46., width, 3.), c)
            }
            if resp.on_hover_cursor(CursorIcon::PointingHand).clicked() {
                self.set_view(
                    v,
                    match v {
                        View::Folders => "General",
                        View::Collections => "Default",
                        View::Explicit => "Explicit",
                    },
                )
            }
        }
        let count: usize = self.tree.kids.values().map(|x| x.ids.len()).sum();
        if self.selected.len() > 1 {
            // Navy selection bar: what the selection can do, right where it is.
            let n = self.selected.len();
            let r = rect(right - 125. - 372., top + 8., 362., 33.);
            ui.painter().rect_filled(r, 6, NAVY);
            label(
                ui,
                r.left() + 14.,
                r.center().y,
                format!("{} selected", num(n)),
                13.,
                WHITE,
            );
            let mut bx = r.left() + 118.;
            for (caption, act, width) in [
                ("Back up", "Backup", 74.),
                ("Copy to…", "Copy to", 82.),
            ] {
                let b = ui.interact(
                    rect(bx, r.top() + 5., width, 23.),
                    Id::unique(("bitburrow-selbar", act)),
                    Sense::click(),
                );
                let b = match &busy_note {
                    Some(note) => b.on_hover_text(note),
                    None => b.on_hover_cursor(CursorIcon::PointingHand),
                };
                ui.painter().rect(
                    b.rect,
                    4,
                    if b.hovered() { Color32::from_rgb(40, 72, 92) } else { NAVY },
                    Stroke::new(1., Color32::from_rgb(70, 102, 122)),
                    StrokeKind::Inside,
                );
                middle(
                    ui,
                    b.rect.center().x,
                    b.rect.center().y,
                    caption,
                    12.,
                    if idle { WHITE } else { Color32::from_rgb(140, 160, 175) },
                );
                if b.clicked() && idle {
                    self.action = act.into()
                }
                bx += width + 8.;
            }
            let x = ui.interact(
                rect(r.right() - 30., r.top() + 5., 23., 23.),
                Id::unique("bitburrow-selbar-clear"),
                Sense::click(),
            );
            middle(
                ui,
                x.rect.center().x,
                x.rect.center().y,
                "✕",
                12.,
                Color32::from_rgb(117, 223, 197),
            );
            if x.on_hover_text("Clear selection").clicked() {
                self.selected.clear()
            }
        } else {
            ui.painter().text(
                pos2(right - 125., top + 25.),
                Align2::RIGHT_CENTER,
                format!("{} files", num(count)),
                FontId::proportional(14.),
                MUTED,
            );
        }
        if button(
            ui,
            rect(right - 110., top + 9., 110., 31.),
            if self.preview {
                "Hide preview"
            } else {
                "Show preview"
            },
            false,
        ) {
            self.preview = !self.preview
        }
        top += 49.;
        panel(ui, rect(20., top, cw, 51.));
        let mut choice = None;
        match self.view {
            View::Folders => {
                let mut x = 29.;
                for (caption, width) in [
                    ("General", 77.),
                    ("Images", 74.),
                    ("Videos", 70.),
                    ("Documents", 99.),
                    ("Software", 85.),
                    ("Generic", 75.),
                    ("Review", 75.),
                ] {
                    if button(
                        ui,
                        rect(x, top + 9., width, 32.),
                        caption,
                        self.filter == caption,
                    ) {
                        choice = Some(caption.to_string())
                    }
                    x += width + 4.;
                }
            }
            View::Collections => {
                let mut combo = sub(ui, rect(30., top + 10., 245., 35.), "collections");
                ComboBox::from_id_salt("branch")
                    .width(240.)
                    .selected_text(&self.filter)
                    .show_ui(&mut combo, |ui| {
                        for s in &self.choices {
                            if ui.selectable_label(s == &self.filter, s).clicked() {
                                choice = Some(s.clone());
                            }
                        }
                    });
                if button(
                    ui,
                    rect(281., top + 9., 152., 32.),
                    "+  New collection",
                    false,
                ) && idle
                {
                    let mut builder = Builder::default();
                    builder.browse(&self.files, "Default");
                    self.builder = Some(builder)
                }
            }
            View::Explicit => label(
                ui,
                36.,
                top + 25.,
                "Isolated files    /    Separate backup destination",
                14.,
                RED,
            ),
        }
        if let Some(f) = choice {
            self.filter = f;
            self.reset_tree()
        }
        let response = ui.put(
            rect(right - 292., top + 10., 205., 31.),
            TextEdit::singleline(&mut self.search)
                .hint_text("Search files or folders")
                .desired_width(194.),
        );
        if response.changed() {
            self.fold.clear();
            self.rebuild()
        }
        for (dx, title, open) in [(79., "+", true), (43., "−", false)] {
            if button(ui, rect(right - dx, top + 9., 31., 32.), title, false) {
                self.tree.expand("", &mut self.fold, open);
                self.refresh_rows()
            }
        }
        top += 51.;
        let side = if self.preview {
            let width = if self.preview_width == 0. {
                w * 0.285
            } else {
                self.preview_width
            }
            .clamp(268., w - 610.);
            let grip = rect(right - width - 12., top, 12., h - 40. - top);
            let resp = ui
                .interact(grip, Id::unique("resize-preview"), Sense::drag())
                .on_hover_cursor(CursorIcon::ResizeHorizontal);
            if resp.dragged() {
                self.preview_width =
                    (width - ui.input(|i| i.pointer.delta().x)).clamp(268., w - 610.)
            }
            fill(
                ui,
                rect(grip.center().x - 1., grip.center().y - 16., 2., 32.),
                if resp.hovered() { TEAL } else { LINE },
            );
            width
        } else {
            0.
        };
        let body = rect(
            20.,
            top,
            cw - side - if self.preview { 12. } else { 0. },
            h - 40. - top,
        );
        self.file_table(ui, body);
        if self.preview {
            self.details(ui, rect(right - side, top, side, body.height()))
        }
    }
    fn file_table(&mut self, ui: &mut Ui, r: Rect) {
        panel(ui, r);
        fill(
            ui,
            rect(r.left() + 1., r.top() + 1., r.width() - 2., 35.),
            Color32::from_rgb(246, 249, 251),
        );
        let tags = r.width() > 785.;
        let sw = if tags { 410. } else { 298. };
        let x = r.right() - sw;
        for (lx, s) in [
            (r.left() + 12., "Folders and files"),
            (x, "Status"),
            (x + 104., "Types/reasons"),
            (x + 218., "Size"),
        ] {
            label(ui, lx, r.top() + 18., s, 13., MUTED)
        }
        if tags {
            label(ui, x + 305., r.top() + 18., "Tags", 13., MUTED)
        }
        line(ui, r.left(), r.top() + 36., r.width());
        if self.files.is_empty() && self.offline {
            middle(ui, r.center().x, r.center().y, "Connect the backup drive to see its files", 14., MUTED);
            return;
        }
        if self.files.is_empty() && self.task.is_none() {
            let c = r.center();
            middle(ui, c.x, c.y - 48., "Ready to collect files", 22., INK);
            middle(
                ui,
                c.x,
                c.y - 16.,
                "Drop folders here or scan the backup location.",
                14.,
                MUTED,
            );
            if button(
                ui,
                rect(c.x - 84., c.y + 10., 168., 38.),
                "Scan this location",
                true,
            ) {
                self.scan(ui.ctx())
            }
            return;
        }
        let mut area = sub(
            ui,
            rect(
                r.left() + 1.,
                r.top() + 37.,
                r.width() - 2.,
                r.height() - 38.,
            ),
            "files",
        );
        area.spacing_mut().item_spacing.y = 0.;
        let mut toggle = None;
        let (mut open, mut show, mut copy_paths) = (None, None, false);
        ScrollArea::vertical()
            .id_salt(("tree", &self.filter))
            .show_rows(&mut area, 39., self.rows.len(), |ui, range| {
                for i in range {
                    let row = &self.rows[i];
                    let (rr, resp) = ui.allocate_exact_size(
                        vec2(ui.available_width(), 39.),
                        Sense::click_and_drag(),
                    );
                    let folder = row.file.is_none();
                    let selected = if let Some(id) = row.file {
                        self.selected.contains(&id)
                    } else {
                        self.current.as_ref().is_some_and(|c| c.key == row.key)
                    };
                    let hovered = resp.hovered() || resp.dnd_hover_payload::<usize>().is_some();
                    if selected {
                        fill(ui, rr, Color32::from_rgb(223, 239, 254))
                    } else if hovered {
                        fill(ui, rr, Color32::from_rgb(228, 243, 243))
                    } else if folder {
                        fill(ui, rr, Color32::from_rgb(240, 245, 250))
                    }
                    let cy = rr.center().y;
                    let nx = rr.left()
                        + 11.
                        + (row.depth as f32 * 16.).min((x - rr.left() - 160.).max(0.));
                    if folder {
                        if !row.standalone {
                            let a = pos2(nx + 5., cy);
                            let d = if row.open { vec2(0., 3.) } else { vec2(3., 0.) };
                            let e = vec2(d.y, -d.x) * 1.5;
                            ui.painter().add(Shape::line(
                                vec![a - d + e, a + d, a - d - e],
                                Stroke::new(1.6, MUTED),
                            ));
                        }
                        folder_icon(ui, nx + 17., cy);
                        label(
                            ui,
                            x,
                            cy,
                            format!("{} / {}", num(row.done), num(row.count)),
                            13.,
                            if row.done > 0 { TEAL } else { MUTED },
                        );
                        if row.standalone {
                            label(ui, x + 104., cy, "Standalone", 13., BLUE)
                        }
                    } else if let Some(id) = row.file {
                        let f = &self.files[id];
                        let color = match f.category.as_str() {
                            "Explicit" => RED,
                            "Images" => Color32::from_rgb(36, 102, 155),
                            "Videos" => Color32::from_rgb(114, 70, 158),
                            "Documents" | "Review" => Color32::from_rgb(150, 80, 15),
                            _ => MUTED,
                        };
                        ui.painter().rect_stroke(
                            rect(nx + 20., cy - 8., 12., 16.),
                            1,
                            Stroke::new(1.4, color),
                            StrokeKind::Inside,
                        );
                        ui.painter().circle_stroke(
                            pos2(x + 6., cy),
                            6.,
                            Stroke::new(
                                1.3,
                                if f.verified {
                                    TEAL
                                } else if f.held() {
                                    color
                                } else {
                                    MUTED
                                },
                            ),
                        );
                        if f.verified {
                            ui.painter().add(Shape::line(
                                vec![
                                    pos2(x + 3., cy),
                                    pos2(x + 5., cy + 2.),
                                    pos2(x + 9., cy - 2.),
                                ],
                                Stroke::new(1.3, TEAL),
                            ));
                            label(ui, x + 19., cy, if f.removed { "Backup only" } else { "Verified" }, 13., TEAL)
                        } else if f.held() {
                            label(ui, x + 19., cy, "Review", 13., color)
                        } else {
                            label(ui, x + 19., cy, "Ready", 13., MUTED)
                        }
                        fill(ui, rect(x + 104., cy - 11., 93., 22.), color);
                        middle(ui, x + 150., cy, &f.category, 12., WHITE);
                        label(ui, x + 218., cy, size(f.bytes), 13., MUTED);
                        if tags {
                            text_clip(ui, rect(x + 305., cy - 14., 100., 28.), &f.tags, 12., MUTED)
                        }
                    }
                    text_clip(
                        ui,
                        rect(nx + 43., cy - 17., x - nx - 52., 34.),
                        &row.name,
                        14.,
                        if selected { BLUE } else { INK },
                    );
                    line(ui, rr.left(), rr.bottom() - 1., rr.width());
                    if resp.double_clicked() && !ui.input(|s| s.modifiers.ctrl || s.modifiers.shift) {
                        open = row.file
                    }
                    if resp.clicked() || resp.secondary_clicked() {
                        if let Some(id) = row.file {
                            if !(resp.secondary_clicked() && self.selected.contains(&id)) {
                                let mods = ui.input(|s| s.modifiers);
                                if mods.shift && self.anchor < self.rows.len() {
                                    self.selected = self.rows
                                        [self.anchor.min(i)..=self.anchor.max(i)]
                                        .iter()
                                        .filter_map(|r| r.file)
                                        .collect()
                                } else {
                                    if !mods.ctrl {
                                        self.selected.clear()
                                    }
                                    if !self.selected.insert(id) {
                                        self.selected.remove(&id);
                                    }
                                    self.anchor = i
                                }
                            }
                        } else {
                            self.selected.clear();
                            if row.standalone {
                                if let Some(group) = self.tree.get(&row.key) {
                                    self.selected.extend(&group.ids)
                                }
                            } else if resp.clicked() {
                                toggle = Some((row.key.clone(), !row.open))
                            }
                        }
                        self.current = Some(row.clone());
                        self.thumb = None;
                        self.thumb_key.clear();
                        self.thumb_error.clear()
                    }
                    if self.view == View::Collections
                        && self.filter != "Default"
                        && self.task.is_none()
                    {
                        if let Some(id) = row.file {
                            resp.dnd_set_drag_payload(id)
                        } else if let Some(id) = resp.dnd_release_payload::<usize>() {
                            self.selected.clear();
                            self.selected.insert(*id);
                            self.action = format!("drop:{}", row.key)
                        }
                    }
                    resp.context_menu(|ui| {
                        ui.set_min_width(168.);
                        if row.file.is_some() {
                            // These change nothing in the catalog, so they also work during a task.
                            // They go by the selection: a scan that ends can move another file into this row.
                            let n = self.selected.len();
                            let id = self.selected.first().copied();
                            if ui.add_enabled(n == 1, Button::new("Open File")).clicked() {
                                open = id;
                                ui.close()
                            }
                            if ui.add_enabled(n == 1, Button::new("Show file in Explorer")).clicked() {
                                show = id;
                                ui.close()
                            }
                            if ui.button(if n > 1 { format!("Copy {} paths", num(n)) } else { "Copy path".into() }).clicked() {
                                copy_paths = true;
                                ui.close()
                            }
                            ui.separator();
                        }
                        if self.task.is_some() {
                            ui.label("Operation in progress");
                            return;
                        }
                        if folder {
                            if self.view == View::Collections
                                && self.filter != "Default"
                                && ui.button("Create subfolder").clicked()
                            {
                                self.action = "Create subfolder".into();
                                ui.close()
                            }
                            if self.view == View::Folders || self.filter == "Default" {
                                let a = if row.standalone {
                                    "Remove Standalone"
                                } else {
                                    "Standalone"
                                };
                                if ui.button(a).clicked() {
                                    self.action = a.into();
                                    ui.close()
                                }
                                if ui.button("Stop tracking…").clicked() {
                                    self.action = "Stop tracking".into();
                                    ui.close()
                                }
                            }
                            if let Some(n) = self.tree.get(&row.key) {
                                let copies = n.ids.iter().any(|&i| self.files[i].restorable());
                                for name in ["Backup", "Copy to", "Restore"] {
                                    if name == "Restore" && !copies {
                                        continue;
                                    }
                                    if ui.button(name).clicked() {
                                        self.selected = n.ids.iter().copied().collect();
                                        self.action = name.into();
                                        ui.close()
                                    }
                                }
                            }
                        } else {
                            let n = self.selected.len().max(1);
                            let files_word = if n == 1 { "file" } else { "files" };
                            ui.label(
                                RichText::new(format!("{} {} SELECTED", num(n), files_word.to_uppercase()))
                                    .size(10.)
                                    .strong()
                                    .color(MUTED),
                            );
                            if ui.button(format!("Back up {} {files_word}", num(n))).clicked() {
                                self.action = "Backup".into();
                                ui.close()
                            }
                            if ui.button(format!("Copy {} {files_word} to…", num(n))).clicked() {
                                self.action = "Copy to".into();
                                ui.close()
                            }
                            let copies = self.selected.iter().filter(|&&i| self.files[i].restorable()).count();
                            if copies > 0
                                && ui
                                    .button(format!("Restore {} {}…", num(copies), if copies == 1 { "file" } else { "files" }))
                                    .clicked()
                            {
                                self.action = "Restore".into();
                                ui.close()
                            }
                            ui.separator();
                            if self.view != View::Explicit {
                                // ✓ = every selected file has it, "– k of N" = some do.
                                let state = |has: &dyn Fn(&FileItem) -> bool| {
                                    let k = self.selected.iter().filter(|&&i| has(&self.files[i])).count();
                                    if k == 0 {
                                        String::new()
                                    } else if k == self.selected.len() {
                                        "✓  ".to_owned()
                                    } else {
                                        format!("–  {k} of {}  ·  ", self.selected.len())
                                    }
                                };
                                ui.menu_button("Tag", |ui| {
                                    let tags = tag_choices(&self.files);
                                    for tag in &tags {
                                        let mark = state(&|f: &FileItem| f.tags.split(", ").any(|t| t == tag));
                                        if ui.button(format!("{mark}{tag}")).clicked() {
                                            self.action = format!("tag:{tag}");
                                            ui.close()
                                        }
                                    }
                                    ui.separator();
                                    if ui.button("+ New tag…").clicked() {
                                        self.action = "New tag".into();
                                        ui.close()
                                    }
                                    if ui.button("Clear tags").clicked() {
                                        self.action = "clear-tags".into();
                                        ui.close()
                                    }
                                    ui.label(
                                        RichText::new("Your own tags · click a ticked one to remove it")
                                            .size(11.)
                                            .color(MUTED),
                                    );
                                });
                                ui.menu_button("Reason", |ui| {
                                    for name in [
                                        "Images",
                                        "Videos",
                                        "Documents",
                                        "Software",
                                        "Generic",
                                        "Motorcycles",
                                        "ID or contract",
                                        "Duplicate",
                                        "Incomplete scan",
                                        "Possible explicit",
                                    ] {
                                        if ui.button(name).clicked() {
                                            self.action = format!("reason:{name}");
                                            ui.close()
                                        }
                                    }
                                });
                                if !self.folders.is_empty() {
                                    ui.menu_button("Collections", |ui| {
                                        for name in &self.folders {
                                            let mark = state(&|f: &FileItem| {
                                                f.collections.iter().any(|x| x == name)
                                            });
                                            if ui.button(format!("{mark}{name}")).clicked() {
                                                self.action = format!("include:{name}");
                                                ui.close()
                                            }
                                        }
                                    });
                                }
                                if ui
                                    .add_enabled(self.selected.len() == 1, Button::new("Rename"))
                                    .clicked()
                                {
                                    self.action = "Rename".into();
                                    ui.close()
                                }
                            }
                            ui.separator();
                            let name = if self.view == View::Explicit {
                                "Unmark as Explicit"
                            } else {
                                "Mark as Explicit"
                            };
                            if ui.button(RichText::new(name).color(RED)).clicked() {
                                self.action = name.into();
                                ui.close()
                            }
                        }
                    });
                }
            });
        if let Some(id) = open {
            self.open_file(id)
        }
        if let Some(id) = show {
            self.show_file(id)
        }
        if copy_paths && !self.selected.is_empty() {
            ui.ctx().copy_text(self.selected_paths());
            self.say(if self.selected.len() == 1 { "Path copied." } else { "Paths copied." })
        }
        if let Some((key, open)) = toggle {
            self.fold.insert(key, open);
            self.refresh_rows();
            if let Some(row) = &mut self.current {
                row.open = open;
            }
        }
    }

    fn details(&mut self, ui: &mut Ui, r: Rect) {
        panel(ui, r);
        let x = r.left() + 14.;
        let y = r.top();
        let Some(row) = self.current.clone() else {
            label(ui, x, y + 19., "File details", 16., INK);
            line(ui, r.left(), y + 38., r.width());
            middle(
                ui,
                r.center().x,
                r.center().y,
                "Select a folder or file",
                14.,
                MUTED,
            );
            return;
        };
        label(
            ui,
            x,
            y + 19.,
            if row.file.is_some() {
                "File details"
            } else {
                "Folder details"
            },
            16.,
            INK,
        );
        line(ui, r.left(), y + 38., r.width());
        let area = rect(
            x,
            y + 53.,
            r.width() - 28.,
            (r.height() * 0.32).clamp(92., 200.),
        );
        fill(ui, area, Color32::from_rgb(232, 239, 243));
        let c = area.center();
        let mut info = vec![];
        let mut preview = None;
        let mut review = false;
        if let Some(i) = row.file {
            let f = &self.files[i];
            let media = matches!(f.category.as_str(), "Images" | "Motorcycles" | "Videos") || f.private();
            if f.held() || f.withheld {
                let text = if f.undetected() {
                    "Not checked yet: detection is off"
                } else {
                    "Preview held for review"
                };
                middle(ui, c.x, c.y, text, 14., MUTED);
                review = true
            } else if media {
                if self.thumb_key != f.path
                    && self.task.is_none()
                    && self.builder.is_none()
                    && self.action.is_empty()
                    && self.dialog.is_empty()
                    && !ui.input(|s| s.pointer.secondary_clicked())
                {
                    self.thumb_key = f.path.clone();
                    self.thumb_error.clear();
                    preview = Some(
                        json!({"cmd":"thumb","path":f.path,"hash":f.hash,"restricted":f.private()}),
                    )
                }
                if let Some(tex) = &self.thumb {
                    let sz = tex.size_vec2();
                    let scale = (area.width() / sz.x).min(area.height() / sz.y);
                    ui.painter().image(
                        tex.id(),
                        Rect::from_center_size(c, sz * scale),
                        Rect::from_min_max(Pos2::ZERO, pos2(1., 1.)),
                        WHITE,
                    );
                } else {
                    middle(
                        ui,
                        c.x,
                        c.y,
                        if self.task.is_some() {
                            "Loading preview…"
                        } else {
                            "Preview unavailable"
                        },
                        13.,
                        MUTED,
                    );
                    if self.task.is_none() && !self.thumb_error.is_empty() {
                        let mut job = text::LayoutJob::simple(self.thumb_error.clone(), font(11.), MUTED, area.width() - 20.);
                        job.halign = Align::Center;
                        let note = ui.painter().layout_job(job);
                        ui.painter().with_clip_rect(area).galley(pos2(c.x, c.y + 12.), note, MUTED)
                    }
                }
            } else {
                middle(ui, c.x, c.y, &f.category, 20., MUTED)
            }
            if f.private() {
                let b = rect(area.right() - 43., area.top() + 8., 35., 34.);
                eye(ui, b, self.reveal);
                let response = ui
                    .interact(b, Id::unique("eye"), Sense::click())
                    .on_hover_text(if self.reveal {
                        "Blur all Explicit previews"
                    } else {
                        "Unblur all Explicit previews"
                    });
                if response.clicked() {
                    self.reveal = !self.reveal;
                    self.thumb = None;
                    self.thumb_key.clear();
                    ui.ctx().request_repaint();
                }
            }
            info.push(("Original location", f.path.clone()));
            if f.removed {
                info.push(("Original", "Deleted. Only the backup copy is left.".into()))
            }
            info.push(("Type", format!("{}   ·   {}", f.category, size(f.bytes))));
            if !f.reason.is_empty() {
                info.push(("Reason", f.reason.clone()))
            }
            if !f.tags.is_empty() {
                info.push(("Tags", f.tags.clone()))
            }
            if !f.private() && !f.held() {
                info.push((
                    "Collections",
                    format!(
                        "Default   ·   {}   ·   {}   {}",
                        f.content(),
                        f.timeline(),
                        f.collections.join(", ")
                    ),
                ))
            }
            if !f.target.is_empty() {
                info.push(("Backup copy", f.target.clone()))
            }
        } else {
            let fr = Rect::from_center_size(c, vec2(76., 53.));
            fill(
                ui,
                rect(fr.left(), fr.top() - 9., 33., 14.),
                Color32::from_rgb(204, 137, 32),
            );
            ui.painter().rect(
                fr,
                3,
                Color32::from_rgb(248, 191, 74),
                Stroke::new(2., Color32::from_rgb(175, 117, 25)),
                StrokeKind::Inside,
            );
            info.push(("Location", row.key.replace("\\\\", "\\")));
            info.push(("Files", num(row.count)));
            info.push(("Copied", num(row.done)));
            info.push(("Size", size(row.bytes)))
        }
        if let Some(v) = preview {
            self.launch(ui.ctx(), v)
        }
        let mut scroll = sub(
            ui,
            rect(
                x,
                area.bottom() + 12.,
                area.width(),
                r.bottom() - area.bottom() - 20.,
            ),
            "properties",
        );
        ScrollArea::vertical()
            .id_salt(&row.key)
            .show(&mut scroll, |ui| {
                ui.label(RichText::new(&row.name).size(16.).strong());
                for (k, v) in info {
                    ui.horizontal_top(|ui| {
                        ui.add_sized(
                            [82., 18.],
                            Label::new(RichText::new(k).size(13.).color(MUTED))
                                .halign(Align::Min)
                                .wrap(),
                        );
                        ui.add(Label::new(v).wrap());
                    });
                }
                ui.horizontal_wrapped(|ui| {
                    if row.file.is_some_and(|i| self.files[i].removed && self.files[i].restorable())
                        && ui.add_enabled(self.task.is_none(), Button::new("Restore…")).clicked()
                    {
                        self.selected = row.file.into_iter().collect();
                        self.action = "Restore".into()
                    }
                    if review {
                        ui.menu_button("Approve category", |ui| {
                            for name in [
                                "Images",
                                "Videos",
                                "Documents",
                                "Software",
                                "Generic",
                                "Possible explicit",
                            ] {
                                if ui.button(name).clicked() {
                                    self.action = format!("reason:{name}");
                                    ui.close()
                                }
                            }
                        });
                    }
                });
                if row.file.is_none()
                    && !row.standalone
                    && ui
                        .button(if row.open {
                            "Collapse folder"
                        } else {
                            "Expand folder"
                        })
                        .clicked()
                {
                    self.fold.insert(row.key.clone(), !row.open);
                    self.refresh_rows();
                    self.current = self.rows.iter().find(|r| r.key == row.key).cloned()
                }
            });
    }
    fn builder_ui(&mut self, ui: &mut Ui, w: f32, h: f32) {
        let mut b = self.builder.take().unwrap();
        label(ui, 24., 76., "New collection", 26., INK);
        label(
            ui,
            24.,
            105.,
            "Choose whole folders or individual files. Selections stay checked when you switch sources.",
            14.,
            MUTED,
        );
        if button(ui, rect(w - 124., 62., 100., 36.), "Cancel", false) {
            if b.selected.is_empty() {
                return;
            }
            // Ticked files would be lost: ask first. The dialog clears the builder.
            self.dialog = "Discard collection".into();
        }
        let split = w * 0.39;
        label(ui, 24., 138., "Collection name", 14., INK);
        ui.put(
            rect(24., 153., split - 39., 33.),
            TextEdit::singleline(&mut b.name)
                .hint_text("Personal / Road trips")
                .desired_width(split - 46.),
        );
        label(ui, split, 138., "Choose from", 14., INK);
        let mut sel = sub(ui, rect(split, 153., w - split - 24., 36.), "from");
        let mut change = None;
        ComboBox::from_id_salt("from")
            .width(w - split - 30.)
            .selected_text(&b.source)
            .show_ui(&mut sel, |ui| {
                for c in &self.choices {
                    if ui.selectable_label(*c == b.source, c).clicked() {
                        change = Some(c.clone())
                    }
                }
            });
        if let Some(c) = change {
            b.browse(&self.files, &c)
        }
        let checked_name = collection_name(&b.name, &self.choices);
        // Say what's wrong only once the user has typed something.
        if let Err(why) = &checked_name
            && !b.name.trim().is_empty()
        {
            label(ui, 24., 194., why.as_str(), 12., RED);
        }
        let a = rect(24., 208., split - 39., h - 339.);
        let right = rect(split, 208., w - split - 24., h - 339.);
        for (r, title) in [(a, "Folders"), (right, "Files")] {
            panel(ui, r);
            label(ui, r.left() + 12., r.top() + 24., title, 17., INK);
            line(ui, r.left(), r.top() + 48., r.width())
        }
        ui.put(
            rect(right.right() - 224., right.top() + 8., 210., 32.),
            TextEdit::singleline(&mut b.text).hint_text("Filter files"),
        );
        let mut left = sub(
            ui,
            rect(
                a.left() + 8.,
                a.top() + 52.,
                a.width() - 16.,
                a.height() - 58.,
            ),
            "folders",
        );
        ScrollArea::vertical().show_rows(&mut left, 29., b.paths.len(), |ui, range| {
            for i in range {
                let (name, ids) = &b.paths[i];
                let mut toggle = None;
                let count = ids.iter().filter(|id| b.selected.contains_key(id)).count();
                let mut check = count == ids.len();
                ui.horizontal(|ui| {
                    ui.add_space(((name.matches('\\').count() * 10) as f32).min(70.));
                    if ui
                        .add(
                            Checkbox::without_text(&mut check)
                                .indeterminate(count > 0 && count != ids.len()),
                        )
                        .changed()
                    {
                        toggle = Some(check)
                    }
                    let title = if name.is_empty() {
                        &b.source
                    } else {
                        leaf(name)
                    };
                    if ui
                        .selectable_label(
                            name == &b.active,
                            format!("{}  ({})", title, num(ids.len())),
                        )
                        .on_hover_text(name)
                        .clicked()
                    {
                        b.active = name.clone()
                    }
                });
                if let Some(on) = toggle {
                    for id in ids.clone() {
                        b.select(&self.files, id, on)
                    }
                }
            }
        });
        let q = b.text.to_lowercase();
        let list = b
            .paths
            .iter()
            .find(|(k, _)| k == &b.active)
            .map(|p| {
                p.1.iter()
                    .copied()
                    .filter(|&i| self.files[i].name().to_lowercase().contains(&q))
                    .collect::<Vec<_>>()
            })
            .unwrap_or_default();
        let mut files = sub(
            ui,
            rect(
                right.left() + 12.,
                right.top() + 53.,
                right.width() - 22.,
                right.height() - 59.,
            ),
            "builder-files",
        );
        if list.is_empty() {
            files.label("No eligible files in this collection.");
        }
        ScrollArea::vertical().id_salt(&b.active).show_rows(
            &mut files,
            40.,
            list.len(),
            |ui, range| {
                for j in range {
                    let i = list[j];
                    let f = &self.files[i];
                    let mut checked = b.selected.contains_key(&i);
                    let (rr, resp) = ui
                        .allocate_exact_size(vec2(ui.available_width() - 5., 40.), Sense::click());
                    if resp.hovered() {
                        fill(ui, rr, BG)
                    }
                    let y = rr.center().y;
                    let x = rr.left();
                    ui.painter().rect_stroke(
                        rect(x, y - 8., 16., 16.),
                        1,
                        Stroke::new(1., MUTED),
                        StrokeKind::Inside,
                    );
                    if checked {
                        fill(ui, rect(x, y - 8., 16., 16.), TEAL);
                        middle(ui, x + 8., y, "✓", 13., WHITE)
                    }
                    text_clip(
                        ui,
                        rect(x + 26., y - 20., rr.width() - 123., 20.),
                        f.name(),
                        14.,
                        INK,
                    );
                    text_clip(
                        ui,
                        rect(x + 26., y, rr.width() - 123., 19.),
                        &f.source_branch(),
                        12.,
                        MUTED,
                    );
                    label(ui, rr.right() - 82., y, size(f.bytes), 13., MUTED);
                    if resp.clicked() {
                        checked = !checked;
                        b.select(&self.files, i, checked)
                    }
                }
            },
        );
        label(
            ui,
            24.,
            h - 103.,
            format!(
                "{} files selected   ·   {}",
                num(b.selected.len()),
                size(b.selected.keys().map(|&i| self.files[i].bytes).sum())
            ),
            16.,
            TEAL,
        );
        label(
            ui,
            24.,
            h - 78.,
            "Originals stay in place. Explicit and held items are excluded.",
            13.,
            MUTED,
        );
        if button(ui, rect(w - 287., h - 114., 81., 36.), "Clear", false) {
            b.selected.clear()
        }
        let blocker = match &checked_name {
            Err(why) => Some(why.clone()),
            Ok(_) if b.selected.is_empty() => Some("Tick at least one file or folder".to_owned()),
            Ok(_) => None,
        };
        let create_rect = rect(w - 190., h - 114., 166., 36.);
        let create = if blocker.is_none() && self.task.is_none() {
            button_resp(ui, create_rect, "Create collection", true)
        } else {
            // Drawn by hand: a faded teal block reads as "not yet", without egui's dimming artefacts.
            fill(ui, create_rect, Color32::from_rgb(160, 205, 198));
            middle(
                ui,
                create_rect.center().x,
                create_rect.center().y,
                "Create collection",
                14.,
                WHITE,
            );
            ui.interact(create_rect, Id::unique("bitburrow-create-off"), Sense::hover())
        };
        if let Some(why) = &blocker {
            ui.painter().text(
                pos2(w - 24., h - 68.),
                Align2::RIGHT_CENTER,
                why,
                FontId::proportional(12.),
                MUTED,
            );
        }
        if create.clicked()
            && let Ok(name) = checked_name
            && blocker.is_none()
            && self.task.is_none()
        {
            {
                let mut files = vec![];
                for (&i, relative) in &b.selected {
                    let mut f = self.files[i].clone();
                    f.collections.push(if relative.is_empty() {
                        name.clone()
                    } else {
                        format!("{name}\\{relative}")
                    });
                    files.push(f)
                }
                self.set_view(View::Collections, &name);
                self.edit(ui.ctx(), files, vec![name]);
                return;
            }
        }
        self.builder = Some(b);
    }
}
