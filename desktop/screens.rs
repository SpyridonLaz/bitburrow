use super::*;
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
    response.on_hover_cursor(CursorIcon::PointingHand).clicked()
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
impl Desktop {
    pub(super) fn draw(&mut self, ui: &mut Ui) {
        let ctx = ui.ctx().clone();
        self.receive(&ctx);
        self.monitor(&ctx);
        let w = ui.max_rect().width();
        let h = ui.max_rect().height();
        fill(ui, ui.max_rect(), BG);
        fill(ui, rect(0., 0., w, 56.), NAVY);
        let p = ui.painter();
        let logo = pos2(34., 28.);
        p.add(Shape::closed_line(
            vec![
                logo + vec2(-12., 0.),
                logo - vec2(0., 12.),
                logo + vec2(12., 0.),
                logo + vec2(0., 12.),
            ],
            Stroke::new(4., Color32::from_rgb(117, 223, 197)),
        ));
        label(ui, 56., 27., "BitBurrow", 22., WHITE);
        let locked = !self.dialog.is_empty();
        if locked {
            ui.disable()
        }
        for (name, x, on) in [
            ("Dashboard", 186., !self.collect),
            ("Collect files", 302., self.collect),
        ] {
            let r = rect(x, 0., 116., 56.);
            let resp = ui.interact(r, Id::unique(name), Sense::click());
            if on || resp.hovered() {
                fill(ui, r, Color32::from_rgb(28, 61, 79))
            }
            if on {
                fill(ui, rect(x, 53., 116., 3.), Color32::from_rgb(117, 223, 197))
            }
            middle(
                ui,
                x + 58.,
                28.,
                name,
                15.,
                if on {
                    WHITE
                } else {
                    Color32::from_rgb(187, 212, 223)
                },
            );
            if resp.on_hover_cursor(CursorIcon::PointingHand).clicked() {
                self.builder = None;
                self.collect = name == "Collect files";
            }
        }
        ui.painter()
            .circle_filled(pos2(w - 145., 28.), 4., Color32::from_rgb(117, 223, 197));
        label(
            ui,
            w - 132.,
            28.,
            if self.watch.is_some() {
                "Watching sources"
            } else {
                "Local processing"
            },
            13.,
            Color32::from_rgb(202, 225, 230),
        );
        if self.builder.is_some() {
            self.builder_ui(ui, w, h)
        } else if self.collect {
            self.workspace(ui, w, h)
        } else {
            self.dashboard(ui, w, h)
        }
        if !locked && self.task.is_none() && self.builder.is_none() {
            let drops = ctx.input(|i| i.raw.dropped_files.clone());
            if !drops.is_empty() {
                let mut any = false;
                for d in drops {
                    let path = d.path();
                    if path.is_dir() {
                        let path = path.to_string_lossy().to_string();
                        let list = &mut self.profiles[self.idx].sources;
                        if !list.iter().any(|x| x.eq_ignore_ascii_case(&path)) {
                            list.push(path);
                            any = true
                        }
                    }
                }
                if any {
                    self.collect = true;
                    self.store();
                    self.scan(&ctx)
                }
            }
        }
        self.apply_action(&ctx);
        self.dialog(&ctx);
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
        let x = ((w - 1190.) * 0.5).max(28.);
        let width = w - x * 2.;
        let a = (width - 18.) * 0.52;
        let b = width - a - 18.;
        let x2 = x + a + 18.;
        label(ui, x, 96., "Backup dashboard", 29., INK);
        label(
            ui,
            x,
            126.,
            format!(
                "{} copied   ·   {} backup location{}",
                size(self.profiles.iter().map(|p| p.stored).sum()),
                self.profiles.len(),
                if self.profiles.len() == 1 { "" } else { "s" }
            ),
            14.,
            MUTED,
        );
        if button(
            ui,
            rect(w - x - 332., 86., 147., 38.),
            "+  Add backup",
            false,
        ) && self.task.is_none()
        {
            self.pick(ui.ctx(), "destination")
        }
        if button(
            ui,
            rect(w - x - 174., 86., 174., 38.),
            "+   Collect files",
            true,
        ) {
            self.collect = true
        }
        let top = 154.;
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
            label(ui, lx + 19., ly + 25., num(*n), 24., INK)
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
                    rect(r.left() + 12., r.top(), r.width() - 180., 28.),
                    &p.name,
                    14.,
                    INK,
                );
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
        if profile.total == 0 {
            actions.push((
                "Scan your first source folder".to_string(),
                "Choose a source or scan the backup location itself.",
                "Collect files",
                "General",
            ))
        }
        if profile.held > 0 {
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
        if ready > 0 {
            actions.push((
                format!("{} files ready to copy", num(ready)),
                "Verify copies while keeping all originals in place.",
                "Back up ready files",
                "Backup",
            ))
        }
        if profile.total > 0 && profile.copied == profile.total {
            actions.push((
                "All indexed files copied".into(),
                "Scan again to check for changes.",
                "Collect files",
                "General",
            ))
        }
        if profile.cleanable() {
            actions.push((
                "Free up space on your sources".into(),
                "Optional. Deletes originals only after re-verifying every copy.",
                "Delete source files…",
                "Clean",
            ))
        }
        actions.push((
            format!("Explicit   ·   {} pending separately", num(profile.private)),
            "Isolated from ordinary folders and collections.",
            "Open Explicit",
            "Explicit",
        ));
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
                    target == "Backup" || profile.total == 0 && target == "General",
                ) {
                    if target == "Clean" {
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
        self.footer(ui, w, h)
    }
    fn footer(&self, ui: &Ui, w: f32, h: f32) {
        let message = if let Some(t) = &self.task {
            match t.cmd.as_str() {
                "load" => "Loading local catalog…",
                "edit" => "Saving changes…",
                "pick" => "Choose a folder in the Windows dialog…",
                "thumb" => "Loading preview…",
                "cleancheck" => "Checking every original against its copy…",
                "clean" => "Deleting verified originals…",
                _ => "Operation in progress · Collect files",
            }
        } else if self.status.is_empty() {
            "Local catalog    /    Originals remain in place"
        } else {
            &self.status
        };
        text_clip(ui, rect(24., h - 37., w - 305., 34.), message, 13., MUTED);
        label(
            ui,
            w - 255.,
            h - 20.,
            concat!("BitBurrow  ", env!("CARGO_PKG_VERSION"), "   ·   x64"),
            13.,
            MUTED,
        )
    }

    fn workspace(&mut self, ui: &mut Ui, w: f32, h: f32) {
        let ctx = ui.ctx().clone();
        let idle = self.task.is_none();
        label(ui, 21., 93., "Collect files", 24., INK);
        self.choose_profile(ui, rect(161., 77., 183., 37.));
        let right = w - 20.;
        text_clip(
            ui,
            rect(359., 74., w - 684., 38.),
            &self.profile().root,
            14.,
            MUTED,
        );
        if button(
            ui,
            rect(right - 280., 75., 134., 37.),
            &format!("Sources ({})", self.profile().sources.len()),
            false,
        ) {
            self.locations = !self.locations
        }
        if button(
            ui,
            rect(right - 137., 75., 137., 37.),
            "+  Open folder…",
            false,
        ) && idle
        {
            self.pick(&ctx, "source")
        }
        let mut top = 128.;
        if self.locations {
            let mut remove = None;
            let mut sources = sub(ui, rect(21., top, w - 42., 82.), "sources");
            ScrollArea::vertical().show(&mut sources, |ui| {
                if self.profile().sources.is_empty() {
                    ui.label(
                        "No additional sources. Scan only will scan the backup location itself.",
                    );
                }
                for (i, p) in self.profile().sources.iter().enumerate() {
                    ui.horizontal(|ui| {
                        if ui.small_button("Remove").clicked() {
                            remove = Some(i)
                        }
                        ui.label(p);
                    });
                }
                ui.label("Drop one or more folders onto this window to add and scan them.");
            });
            if let Some(i) = remove
                && idle
            {
                self.profiles[self.idx].sources.remove(i);
                self.store();
                self.scan(&ctx)
            }
            top += 90.;
        }
        let p = self.profile().clone();
        let busy = self
            .task
            .as_ref()
            .is_some_and(|t| matches!(t.cmd.as_str(), "scan" | "standalone" | "copy"));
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
        if button(
            ui,
            rect(right - 270., top + 24., 97., 38.),
            "Scan only",
            false,
        ) && idle
        {
            self.scan(&ctx)
        }
        if button(
            ui,
            rect(right - 162., top + 24., 143., 38.),
            if self.view == View::Explicit {
                "Back up Explicit"
            } else {
                "Start backup"
            },
            true,
        ) && idle
        {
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
        let t = if self.selected.len() > 1 {
            format!("{} selected", num(self.selected.len()))
        } else {
            format!("{} files", num(count))
        };
        ui.painter().text(
            pos2(right - 125., top + 25.),
            Align2::RIGHT_CENTER,
            t,
            FontId::proportional(14.),
            MUTED,
        );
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
        self.footer(ui, w, h)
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
                            label(ui, x + 19., cy, "Verified", 13., TEAL)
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
                        self.thumb_key.clear()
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
                            }
                            if let Some(n) = self.tree.get(&row.key) {
                                for name in ["Backup", "Copy to"] {
                                    if ui.button(name).clicked() {
                                        self.selected = n.ids.iter().copied().collect();
                                        self.action = name.into();
                                        ui.close()
                                    }
                                }
                            }
                        } else {
                            if ui.button("Backup").clicked() {
                                self.action = "Backup".into();
                                ui.close()
                            }
                            if self.view != View::Explicit {
                                ui.menu_button("Tag", |ui| {
                                    for tag in ["Favorites", "Personal", "Work", "Travel"] {
                                        if ui.button(tag).clicked() {
                                            self.action = format!("tag:{tag}");
                                            ui.close()
                                        }
                                    }
                                    if ui.button("New tag…").clicked() {
                                        self.action = "New tag".into();
                                        ui.close()
                                    }
                                    if ui.button("Clear tags").clicked() {
                                        self.action = "clear-tags".into();
                                        ui.close()
                                    }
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
                                            if ui.button(name).clicked() {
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
                            if ui.button("Copy to…").clicked() {
                                self.action = "Copy to".into();
                                ui.close()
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
            let photo = f.category == "Images" || f.category == "Motorcycles" || f.private();
            if f.held() {
                middle(ui, c.x, c.y, "Preview held for review", 14., MUTED);
                review = true
            } else if photo {
                if self.thumb_key != f.path
                    && self.task.is_none()
                    && self.builder.is_none()
                    && self.action.is_empty()
                    && self.dialog.is_empty()
                    && !ui.input(|s| s.pointer.secondary_clicked())
                {
                    self.thumb_key = f.path.clone();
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
                            "Image preview unavailable"
                        },
                        13.,
                        MUTED,
                    )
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
        label(ui, 24., 92., "New collection", 26., INK);
        label(
            ui,
            24.,
            121.,
            "Choose whole folders or individual files. Selections stay checked when you switch sources.",
            14.,
            MUTED,
        );
        if button(ui, rect(w - 124., 78., 100., 36.), "Cancel", false) {
            return;
        }
        let split = w * 0.39;
        label(ui, 24., 154., "Collection name", 14., INK);
        ui.put(
            rect(24., 169., split - 39., 33.),
            TextEdit::singleline(&mut b.name)
                .hint_text("Personal / Road trips")
                .desired_width(split - 46.),
        );
        label(ui, split, 154., "Choose from", 14., INK);
        let mut sel = sub(ui, rect(split, 169., w - split - 24., 36.), "from");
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
        let a = rect(24., 218., split - 39., h - 349.);
        let right = rect(split, 218., w - split - 24., h - 349.);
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
        if button(
            ui,
            rect(w - 190., h - 114., 166., 36.),
            "Create collection",
            true,
        ) {
            let name = b
                .name
                .replace('/', "\\")
                .split('\\')
                .map(str::trim)
                .collect::<Vec<_>>()
                .join("\\");
            if !name.split('\\').all(valid)
                || ["default", "content", "timeline", "explicit"]
                    .contains(&name.split('\\').next().unwrap().to_lowercase().as_str())
                || self.choices.iter().any(|c| c.eq_ignore_ascii_case(&name))
            {
                self.status =
                    "Choose a unique collection name outside the reserved collections.".into();
            } else {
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
        self.footer(ui, w, h)
    }
}
