//! "What is BitBurrow?" help modal (F1), built to `design/window-bar.html` (.help-dlg and the
//! animated "How it works" tour, .hx).
use super::*;
use eframe::egui::text::{LayoutJob, TextFormat};

const EDGE: Color32 = Color32::from_rgb(225, 233, 238); // #E1E9EE
const SOFT: Color32 = Color32::from_rgb(248, 250, 251); // #F8FAFB
const FOOT: Color32 = Color32::from_rgb(246, 249, 251); // #F6F9FB
const FAINT: Color32 = Color32::from_rgb(126, 147, 162); // #7E93A2
const PATH: Color32 = Color32::from_rgb(143, 161, 174); // #8FA1AE
const KEY_LINE: Color32 = Color32::from_rgb(191, 207, 217); // --cx-line
const TINT: Color32 = Color32::from_rgb(225, 243, 240); // --cx-sel-bg
const MINT: Color32 = Color32::from_rgb(117, 223, 197);
const VIDEOS: Color32 = Color32::from_rgb(114, 70, 158);
const IMAGES: Color32 = Color32::from_rgb(36, 102, 155);
const DOCS: Color32 = Color32::from_rgb(150, 80, 15);

/// Steps of the tour: tab label, whether it is optional, caption lead, caption body.
const STEPS: [(&str, bool, &str, &str); 5] = [
    ("Your folders", false, "Your folders.", " Your files live in folders on your drives. BitBurrow reads them where they are and never moves them."),
    ("Collect", false, "Collect.", " BitBurrow scans each source and lists every file in its local catalog, sorted by type."),
    ("Organize", true, "Organize (optional).", " Tag files, group them into collections and give them friendlier names. Only the catalog changes; the originals stay exactly as they are."),
    ("Back up", false, "Back up.", " Each file is copied to Backup A, then the copy is read back and its SHA-256 compared with the original."),
    ("Clean up", true, "Clean up (optional).", " Delete originals that have a verified copy. BitBurrow first re-reads every original and copy; if one is missing, changed or damaged, it deletes nothing. Files with no copy, like this new scan, are never touched."),
];
/// Sample rows: type colour, source folder, original name, catalog/backup name, tag.
const ROWS: [(Color32, &str, &str, &str, &str); 5] = [
    (VIDEOS, "Downloads\\", "Trip_09.mp4", "Trip_09.mp4", "Road trips"),
    (IMAGES, "Photos\\", "IMG_0025.jpg", "Beach day.jpg", "Road trips"),
    (IMAGES, "Photos\\", "IMG_0031.jpg", "IMG_0031.jpg", "Road trips"),
    (DOCS, "Work\\", "Invoice_013.pdf", "Invoice_013.pdf", "Tax 2024"),
    (DOCS, "Work\\", "Budget_2024.xlsx", "Budget_2024.xlsx", "Tax 2024"),
];

/// State of the animated "How it works" tour. Times are egui input seconds.
pub(crate) struct Tour {
    /// Current step, 1..=5.
    pub(crate) step: u8,
    /// When the current step was shown.
    pub(crate) since: f64,
    /// Auto-advance through the steps.
    pub(crate) playing: bool,
    /// For the cumulative stages 2..=5 (the mock's .st2–.st5 classes): on, and when it last changed.
    pub(crate) stages: [(bool, f64); 4],
    /// The help modal was open on the previous frame.
    pub(crate) opened: bool,
}
impl Default for Tour {
    fn default() -> Self {
        Self {
            step: 1,
            since: 0.,
            playing: true,
            stages: [(false, f64::NEG_INFINITY); 4],
            opened: false,
        }
    }
}
impl Tour {
    /// Seconds a step stays up before auto-advancing.
    pub(crate) fn duration(step: u8) -> f64 {
        match step {
            5 => 6.5,
            4 => 4.2,
            _ => 3.4,
        }
    }
    /// Show step `n` (1..=5, clamped) from `now`; stages up to `n` turn on, later ones off.
    pub(crate) fn show(&mut self, n: u8, now: f64) {
        let n = n.clamp(1, 5);
        for k in 2..=5u8 {
            let s = &mut self.stages[(k - 2) as usize];
            if s.0 != (n >= k) {
                *s = (n >= k, now)
            }
        }
        self.step = n;
        self.since = now;
    }
    /// A tab was clicked: a different step jumps there, the current one replays from scratch.
    pub(crate) fn pick(&mut self, n: u8, now: f64) {
        if n == self.step {
            self.show(1, now)
        }
        self.show(n, now)
    }
    /// Advance to the next step (5 wraps to 1) once the current one has run its time.
    pub(crate) fn tick(&mut self, now: f64) {
        if self.playing && now - self.since >= Self::duration(self.step) {
            self.show(self.step % 5 + 1, now)
        }
    }
    /// Opacity-style progress 0..1 of stage `k` (2..=5): eases in after `delay` over `dur`
    /// once the stage is on, and back out the same way once it is off.
    pub(crate) fn stage(&self, k: u8, now: f64, delay: f64, dur: f64) -> f32 {
        let (on, at) = self.stages[(k.clamp(2, 5) - 2) as usize];
        let p = ease(((now - at - delay) / dur).clamp(0., 1.)) as f32;
        if on { p } else { 1. - p }
    }
}
fn ease(t: f64) -> f64 {
    t * t * (3. - 2. * t)
}
fn mix(a: Color32, b: Color32, t: f32) -> Color32 {
    let l = |x: u8, y: u8| (x as f32 + (y as f32 - x as f32) * t).round() as u8;
    Color32::from_rgb(l(a.r(), b.r()), l(a.g(), b.g()), l(a.b(), b.b()))
}
fn job(parts: &[(&str, FontId, Color32)], wrap: f32) -> LayoutJob {
    let mut j = LayoutJob::default();
    for (s, f, c) in parts {
        j.append(s, 0., TextFormat::simple(f.clone(), *c));
    }
    j.wrap.max_width = wrap;
    j
}
/// A keyboard key cap like the mock's `kbd`; returns its width.
fn kbd(p: &Painter, x: f32, cy: f32, key: &str, fg: Color32, edge: Color32, bg: Color32) -> f32 {
    let g = p.layout_no_wrap(key.into(), bold(10.), fg);
    let r = Rect::from_min_size(pos2(x, cy - 8.), vec2(g.size().x + 8., 16.));
    p.rect_filled(r, 3, bg);
    p.rect_stroke(r, 3, Stroke::new(1., edge), StrokeKind::Inside);
    p.line_segment([r.left_bottom() + vec2(3., -1.), r.right_bottom() - vec2(3., 1.)], Stroke::new(1., edge));
    p.galley(pos2(x + 4., cy - g.size().y / 2. - 0.5), g, fg);
    r.width()
}
/// A check mark drawn as lines (the app's fonts have no ✓ glyph), `w` wide, centred on `c`.
fn tick(p: &Painter, c: Pos2, w: f32, col: Color32, width: f32) {
    let h = w * 0.75;
    p.add(Shape::line(
        vec![c + vec2(-w / 2., 0.), c + vec2(-w / 6., h / 2.), c + vec2(w / 2., -h / 2.)],
        Stroke::new(width, col),
    ));
}
/// A rounded badge (.bd) right-aligned to `right`; returns its left edge.
/// A leading "✓ " is drawn as a check mark.
fn badge(p: &Painter, right: f32, cy: f32, s: &str, bg: Color32, fg: Color32, a: f32) -> f32 {
    let (check, s) = match s.strip_prefix("✓ ") {
        Some(rest) => (true, rest),
        None => (false, s),
    };
    let lead = if check { 10. } else { 0. };
    let g = p.layout_no_wrap(s.into(), bold(10.), fg.gamma_multiply(a));
    let r = Rect::from_min_max(pos2(right - g.size().x - 10. - lead, cy - 7.), pos2(right, cy + 7.));
    if a > 0. {
        p.rect_filled(r, 7, bg.gamma_multiply(a));
        if check {
            tick(p, pos2(r.left() + 8.5, cy), 6., fg.gamma_multiply(a), 1.4);
        }
        p.galley(pos2(r.left() + 5. + lead, cy - g.size().y / 2.), g, fg);
    }
    r.left()
}
/// A file cell (.hx-cell): type swatch, optional grey folder, name; returns the name's end.
fn cell(p: &Painter, x: f32, cy: f32, sw: Color32, path: &str, name: &str, ink: Color32, strike: bool) -> f32 {
    p.rect_filled(Rect::from_min_size(pos2(x, cy - 5.5), vec2(9., 11.)), 0, sw);
    let mut x = x + 15.;
    let start = x;
    if !path.is_empty() {
        let g = p.layout_no_wrap(path.into(), FontId::proportional(12.), PATH.gamma_multiply(ink.a() as f32 / 255.));
        let w = g.size().x;
        p.galley(pos2(x, cy - g.size().y / 2.), g, PATH);
        x += w;
    }
    let g = p.layout_no_wrap(name.into(), FontId::proportional(12.), ink);
    let w = g.size().x;
    p.galley(pos2(x, cy - g.size().y / 2.), g, ink);
    x += w;
    if strike {
        p.hline(start..=x, cy + 0.5, Stroke::new(1., ink));
    }
    x
}

impl Desktop {
    pub(crate) fn help_modal(&mut self, ctx: &Context) {
        let now = ctx.input(|i| i.time);
        if !self.help {
            self.tour.opened = false;
            return;
        }
        if !self.tour.opened {
            self.tour.opened = true;
            self.tour.show(1, now);
        }
        self.tour.tick(now);
        ctx.request_repaint();
        let modal = Modal::new(Id::unique("bitburrow-help"))
            .frame(
                Frame::new()
                    .fill(WHITE)
                    .stroke(Stroke::new(1., Color32::from_rgb(185, 201, 211)))
                    .shadow(Shadow { offset: [0, 16], blur: 48, spread: 0, color: Color32::from_black_alpha(77) }),
            )
            .backdrop_color(Color32::from_rgba_unmultiplied(17, 43, 59, 107))
            .show(ctx, |ui| {
                ui.set_width(730.);
                ui.spacing_mut().item_spacing = vec2(0., 0.);
                self.help_head(ui);
                Frame::new().inner_margin(Margin { left: 22, right: 22, top: 16, bottom: 6 }).show(ui, |ui| {
                    ui.set_width(686.);
                    let lead = job(
                        &[
                            ("BitBurrow keeps safe copies of the files you care about. It finds them in the folders you choose, helps you sort them, and copies them to a backup drive or folder, checking every copy. ", FontId::proportional(14.), INK),
                            ("Your originals are never moved or renamed, and are only deleted if you ask, once their copies are verified.", bold(14.), INK),
                        ],
                        686.,
                    );
                    ui.add(Label::new(lead).wrap());
                    ui.add_space(16.);
                    ui.label(RichText::new("HOW IT WORKS").font(bold(11.)).color(MUTED));
                    ui.add_space(8.);
                    self.tour_view(ui, now);
                    ui.add_space(16.);
                    ui.label(RichText::new("WHAT BITBURROW PROMISES").font(bold(11.)).color(MUTED));
                    ui.add_space(8.);
                    let promises = [
                        ("Originals stay put", "It reads and copies. Cleanup is optional and deletes only originals whose copy is verified."),
                        ("Everything stays local", "No account, no cloud, no upload. The catalog lives on this computer."),
                        ("Copies are checked", "A file only counts as backed up once its copy has been verified."),
                        ("Explicit files stay apart", "Files you mark Explicit are kept out of collections and copied to a separate folder."),
                    ];
                    for row in promises.chunks(2) {
                        ui.horizontal_top(|ui| {
                            for (k, (title, text)) in row.iter().enumerate() {
                                if k > 0 {
                                    ui.add_space(18.);
                                }
                                ui.allocate_ui_with_layout(vec2(334., 0.), Layout::left_to_right(Align::Min), |ui| {
                                    ui.set_width(334.);
                                    let (r, _) = ui.allocate_exact_size(vec2(16., 18.), Sense::hover());
                                    tick(ui.painter(), pos2(r.center().x, r.top() + 9.), 10., TEAL, 2.);
                                    ui.add_space(8.);
                                    ui.vertical(|ui| {
                                        ui.set_width(310.);
                                        ui.label(RichText::new(*title).font(bold(13.)).color(INK));
                                        ui.add_space(2.);
                                        ui.add(Label::new(RichText::new(*text).size(12.).color(MUTED)).wrap());
                                    });
                                });
                            }
                        });
                        ui.add_space(8.);
                    }
                    ui.add_space(6.);
                });
                self.help_foot(ui);
            });
        if modal.should_close() {
            self.help = false;
            self.tour.opened = false;
        }
    }
    /// Header (.hh): navy logo tile, title and version, close button.
    fn help_head(&mut self, ui: &mut Ui) {
        let r = Frame::new()
            .inner_margin(Margin { left: 22, right: 22, top: 20, bottom: 14 })
            .show(ui, |ui| {
                ui.set_width(686.);
                ui.horizontal(|ui| {
                    let (r, _) = ui.allocate_exact_size(vec2(40., 40.), Sense::hover());
                    ui.painter().rect_filled(r, 0, NAVY);
                    diamond(ui, r.center(), 8., Stroke::new(3., MINT));
                    ui.add_space(14.);
                    ui.vertical(|ui| {
                        ui.add_space(1.);
                        ui.label(RichText::new("What is BitBurrow?").font(bold(18.)).color(INK));
                        ui.add_space(2.);
                        ui.label(
                            RichText::new(concat!("Version ", env!("CARGO_PKG_VERSION"), " · runs entirely on this computer"))
                                .size(12.)
                                .color(MUTED),
                        );
                    });
                    ui.with_layout(Layout::right_to_left(Align::Min), |ui| {
                        let (r, x) = ui.allocate_exact_size(vec2(28., 28.), Sense::click());
                        if x.hovered() {
                            ui.painter().rect_filled(r, 0, Color32::from_rgb(238, 243, 247));
                        }
                        let c = r.center();
                        for d in [vec2(5., 5.), vec2(5., -5.)] {
                            ui.painter().line_segment([c - d, c + d], Stroke::new(1.3, MUTED));
                        }
                        if x.on_hover_cursor(CursorIcon::PointingHand).on_hover_text("Close (Esc)").clicked() {
                            ui.close()
                        }
                    });
                });
            })
            .response
            .rect;
        ui.painter().hline(r.x_range(), r.bottom(), Stroke::new(1., EDGE));
    }
    /// Footer (.hf): F1 hint and the "Got it  Esc" primary button.
    fn help_foot(&mut self, ui: &mut Ui) {
        let foot = Frame::new().fill(FOOT).inner_margin(Margin::symmetric(22, 12)).show(ui, |ui| {
            ui.set_width(686.);
            let (r, _) = ui.allocate_exact_size(vec2(686., 32.), Sense::hover());
            let p = ui.painter();
            let cy = r.center().y;
            let g = p.layout_no_wrap("Press ".into(), FontId::proportional(12.), MUTED);
            let mut x = r.left() + g.size().x;
            p.galley(pos2(r.left(), cy - g.size().y / 2.), g, MUTED);
            x += kbd(p, x, cy, "F1", MUTED, KEY_LINE, WHITE) + 8.;
            p.text(pos2(x, cy), Align2::LEFT_CENTER, "to open this again", FontId::proportional(12.), MUTED);
            let label = p.layout_no_wrap("Got it".into(), FontId::proportional(13.), WHITE);
            let kw = p.layout_no_wrap("Esc".into(), bold(10.), WHITE).size().x + 8.;
            let bw = 16. + label.size().x + 8. + kw + 16.;
            let b = Rect::from_min_max(pos2(r.right() - bw, r.top()), r.right_bottom());
            let resp = ui.interact(b, Id::unique("bitburrow-help-ok"), Sense::click());
            let p = ui.painter();
            p.rect_filled(b, 0, if resp.hovered() { Color32::from_rgb(0, 94, 82) } else { TEAL });
            p.galley(pos2(b.left() + 16., cy - label.size().y / 2.), label, WHITE);
            kbd(p, b.right() - 16. - kw, cy, "Esc", WHITE, Color32::from_white_alpha(140), Color32::TRANSPARENT);
            if resp.on_hover_cursor(CursorIcon::PointingHand).clicked() {
                ui.close()
            }
        });
        let t = foot.response.rect;
        ui.painter().hline(t.x_range(), t.top(), Stroke::new(1., EDGE));
    }
    /// The animated tour (.hx): step tabs with play/pause, the three-column stage, the caption.
    fn tour_view(&mut self, ui: &mut Ui, now: f64) {
        const W: f32 = 686.;
        const TABS: f32 = 42.;
        const STAGE: f32 = 8. + 22. + 6. * 25. + 6.;
        let sum = "5 deleted · 1 kept · copies safe";
        let sum_w = ui.painter().layout_no_wrap(sum.into(), bold(11.), TEAL).size().x + 16.;
        let cap_wrap = W - 2. - 24. - 12. - sum_w;
        let caption = |i: usize| {
            job(&[(STEPS[i].2, bold(12.), INK), (STEPS[i].3, FontId::proportional(12.), MUTED)], cap_wrap)
        };
        // Tallest caption sets the height, so the dialog doesn't jump between steps.
        let cap_h = (0..5)
            .map(|i| ui.fonts_mut(|f| f.layout_job(caption(i))).size().y + 18.)
            .fold(82_f32, f32::max);
        let (r, _) = ui.allocate_exact_size(vec2(W, TABS + 1. + STAGE + cap_h), Sense::hover());
        let t = &mut self.tour;
        let p = ui.painter().clone();
        p.rect_filled(r, 0, SOFT);
        // Tabs.
        let tabs = Rect::from_min_size(r.min + vec2(1., 1.), vec2(W - 2., TABS));
        p.rect_filled(tabs, 0, WHITE);
        let tw = (tabs.width() - 34.) / 5.;
        for (i, (name, optional, ..)) in STEPS.iter().enumerate() {
            let n = i as u8 + 1;
            let tr = Rect::from_min_size(tabs.min + vec2(i as f32 * tw, 0.), vec2(tw, TABS));
            let resp = ui.interact(tr, Id::unique("bitburrow-tour-tab").with(i), Sense::click());
            let on = t.step == n;
            let cy = tr.center().y;
            let c = pos2(tr.left() + 8. + 9., cy);
            let (dot, num) = if on {
                (TEAL, WHITE)
            } else if n < t.step {
                (Color32::from_rgb(183, 220, 213), INK)
            } else {
                (Color32::from_rgb(220, 228, 233), INK)
            };
            p.circle_filled(c, 9., dot);
            p.text(c, Align2::CENTER_CENTER, n.to_string(), bold(10.), num);
            let lx = c.x + 9. + 7.;
            let (f, col) = if on { (bold(12.), INK) } else { (FontId::proportional(12.), MUTED) };
            if *optional {
                p.text(pos2(lx, cy - 6.), Align2::LEFT_CENTER, *name, f, col);
                p.text(pos2(lx, cy + 8.), Align2::LEFT_CENTER, "optional", FontId::proportional(10.), FAINT);
            } else {
                p.text(pos2(lx, cy), Align2::LEFT_CENTER, *name, f, col);
            }
            if on {
                p.rect_filled(Rect::from_min_max(pos2(tr.left(), tr.bottom() - 2.), tr.right_bottom()), 0, TEAL);
            }
            if resp.on_hover_cursor(CursorIcon::PointingHand).clicked() {
                t.pick(n, now)
            }
        }
        let pp = Rect::from_min_max(pos2(tabs.right() - 34., tabs.top()), tabs.right_bottom());
        let resp = ui.interact(pp, Id::unique("bitburrow-tour-play"), Sense::click());
        p.vline(pp.left(), pp.y_range(), Stroke::new(1., EDGE));
        let ic = if resp.hovered() { TEAL } else { MUTED };
        let c = pp.center();
        if t.playing {
            for dx in [-2.5, 2.5] {
                p.rect_filled(Rect::from_center_size(c + vec2(dx, 0.), vec2(2.5, 9.)), 0, ic);
            }
        } else {
            p.add(Shape::convex_polygon(
                vec![c + vec2(-3., -5.), c + vec2(5., 0.), c + vec2(-3., 5.)],
                ic,
                Stroke::NONE,
            ));
        }
        if resp
            .on_hover_cursor(CursorIcon::PointingHand)
            .on_hover_text(if t.playing { "Pause" } else { "Play" })
            .clicked()
        {
            t.playing = !t.playing;
            let s = t.step;
            t.show(s, now)
        }
        p.hline(r.x_range(), tabs.bottom(), Stroke::new(1., EDGE));
        // Stage: header row, five files that get collected, organized, backed up and cleaned up, one new file.
        let stage = Rect::from_min_size(pos2(r.left() + 1., tabs.bottom() + 1.), vec2(W - 2., STAGE));
        let clip = p.with_clip_rect(stage.intersect(ui.clip_rect()));
        let (sx, sy, cw) = (stage.left() + 12., stage.top() + 8., stage.width() - 24.);
        let fr = (cw - 36.) / 3.25;
        let cols = [(sx, 1.25 * fr), (sx + 1.25 * fr + 18., fr), (sx + 2.25 * fr + 36., fr)];
        for ((x, w), head) in cols.iter().zip(["E:\\ · YOUR FOLDERS", "BITBURROW CATALOG", "BACKUP A"]) {
            clip.text(pos2(*x, sy + 9.), Align2::LEFT_CENTER, head, bold(10.), FAINT);
            clip.hline(*x..=*x + w, sy + 21.5, Stroke::new(1., EDGE));
        }
        let gone = Color32::from_rgb(185, 201, 211);
        for (i, (sw, path, name, alias, tag)) in ROWS.iter().enumerate() {
            let f = i as f64;
            let cy = sy + 22. + f as f32 * 25. + 12.5;
            // Original: struck through and faded once cleanup deletes it.
            let (x, w) = cols[0];
            let cells = clip.with_clip_rect(Rect::from_min_max(pos2(x, cy - 12.5), pos2(x + w, cy + 12.5)).intersect(clip.clip_rect()));
            let d = t.stage(5, now, f * 0.14 + 1.1, 0.45);
            let a = 1. - 0.5 * d;
            let ink = mix(INK, MUTED, d).gamma_multiply(a);
            let end = cell(&cells, x, cy, mix(*sw, gone, d).gamma_multiply(a), path, name, ink, t.step >= 5);
            let del = badge(&cells, x + w, cy, "deleted", Color32::from_rgb(244, 228, 232), RED, t.stage(5, now, f * 0.14 + 1.1, 0.35) * a);
            if i == 1 && t.step < 5 {
                // Like the mock's flex row: next to the (hidden) "deleted" badge, never over the name.
                let bw = cells.layout_no_wrap("unchanged".into(), bold(10.), MUTED).size().x + 10.;
                badge(&cells, (del - 6.).max(end + 6. + bw), cy, "unchanged", Color32::from_rgb(238, 243, 247), MUTED, t.stage(3, now, f * 0.11, 0.35));
            }
            // Catalog: slides in on Collect; Organize renames and tags.
            let (x, w) = cols[1];
            let a = t.stage(2, now, f * 0.11, 0.45);
            if a > 0. {
                let x = x - 10. * (1. - a);
                let cells = clip.with_clip_rect(Rect::from_min_max(pos2(cols[1].0, cy - 12.5), pos2(cols[1].0 + w, cy + 12.5)).intersect(clip.clip_rect()));
                let shown = if t.step >= 3 { alias } else { name };
                cell(&cells, x, cy, sw.gamma_multiply(a), "", shown, INK.gamma_multiply(a), false);
                badge(&cells, x + w, cy, tag, TINT, TEAL, t.stage(3, now, f * 0.11, 0.35) * a);
            }
            // Backup: copies arrive one by one, get their SHA-256 check, turn solid on cleanup.
            let (x, w) = cols[2];
            let a = t.stage(4, now, f * 0.38 + 0.25, 0.45);
            if a > 0. {
                let x = x - 10. * (1. - a);
                let cells = clip.with_clip_rect(Rect::from_min_max(pos2(cols[2].0, cy - 12.5), pos2(cols[2].0 + w, cy + 12.5)).intersect(clip.clip_rect()));
                cell(&cells, x, cy, sw.gamma_multiply(a), "", alias, INK.gamma_multiply(a), false);
                let ba = t.stage(4, now, f * 0.38 + 0.6, 0.35) * a;
                let solid = t.step >= 5 && now - t.stages[3].1 >= f * 0.14;
                if solid {
                    badge(&cells, x + w, cy, "✓ checked", TEAL, WHITE, ba);
                } else {
                    badge(&cells, x + w, cy, "✓ SHA-256", TINT, TEAL, ba);
                }
            }
            // On Back up, a swatch flies from the original towards the backup.
            if t.step == 4 {
                let u = ((now - t.since - f * 0.38) / 0.75).clamp(0., 1.);
                if u > 0. && u < 1. {
                    let o = if u < 0.15 { u / 0.15 } else if u > 0.85 { (1. - u) / 0.15 } else { 1. } as f32;
                    let gx = sx + ease(u) as f32 * (0.61 * cw + 9.);
                    clip.rect_filled(Rect::from_min_size(pos2(gx, cy - 5.5), vec2(9., 11.)), 0, sw.gamma_multiply(o));
                }
            }
        }
        // A new file that has no copy, so cleanup keeps it.
        let cy = sy + 22. + 5. * 25. + 12.5;
        let a = t.stage(5, now, 0., 0.45);
        if a > 0. {
            let (x, w) = cols[0];
            cell(&clip, x, cy, DOCS.gamma_multiply(a), "Downloads\\", "Scan_0412.pdf", INK.gamma_multiply(a), false);
            badge(&clip, x + w, cy, "new · kept", Color32::from_rgb(255, 241, 214), Color32::from_rgb(138, 83, 0), a);
        }
        // On Collect, a mint scan line sweeps down the source column.
        if t.step == 2 {
            let u = ((now - t.since) / 1.3).clamp(0., 1.);
            if u < 1. {
                let o = if u < 0.1 { u / 0.1 } else if u > 0.9 { (1. - u) / 0.1 } else { 1. } as f32;
                let y = stage.top() + 30. + ease(u) as f32 * 146.;
                let line = Rect::from_min_size(pos2(sx, y), vec2((stage.width() - 60.) * 1.25 / 3.25, 2.));
                clip.rect_filled(line.expand2(vec2(0., 3.)), 3, MINT.gamma_multiply(0.25 * o));
                clip.rect_filled(line, 0, MINT.gamma_multiply(o));
            }
        }
        // Caption.
        let cap = Rect::from_min_max(pos2(r.left() + 1., stage.bottom()), r.max - vec2(1., 1.));
        p.rect_filled(cap, 0, WHITE);
        p.hline(cap.x_range(), cap.top(), Stroke::new(1., EDGE));
        let g = ui.fonts_mut(|f| f.layout_job(caption(t.step as usize - 1)));
        p.galley(cap.min + vec2(12., 8.), g, INK);
        let sa = t.stage(5, now, 2., 0.4);
        if sa > 0. {
            let sr = Rect::from_min_size(pos2(cap.right() - 12. - sum_w, cap.top() + 8.), vec2(sum_w, 18.));
            p.rect_filled(sr, 0, TINT.gamma_multiply(sa));
            p.text(sr.center(), Align2::CENTER_CENTER, sum, bold(11.), TEAL.gamma_multiply(sa));
        }
        p.rect_stroke(r, 0, Stroke::new(1., EDGE), StrokeKind::Inside);
    }
}
