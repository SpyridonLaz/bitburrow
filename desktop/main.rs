#![cfg_attr(not(feature = "render"), windows_subsystem = "windows")]
mod links;
mod model;
#[cfg(feature = "render")]
mod render;
mod screens;
use base64::Engine as _;
use eframe::egui::*;
use model::*;
use serde_json::{Value, json};
use std::{
    collections::{BTreeMap, BTreeSet},
    time::{Duration, Instant},
};

const NAVY: Color32 = Color32::from_rgb(17, 43, 59);
const TEAL: Color32 = Color32::from_rgb(0, 111, 97);
const INK: Color32 = Color32::from_rgb(20, 46, 64);
const MUTED: Color32 = Color32::from_rgb(80, 106, 125);
const LINE: Color32 = Color32::from_rgb(213, 225, 232);
const BLUE: Color32 = Color32::from_rgb(73, 121, 173);
const BG: Color32 = Color32::from_rgb(243, 246, 248);
const WHITE: Color32 = Color32::WHITE;
const RED: Color32 = Color32::from_rgb(151, 36, 64);
const GREEN: Color32 = Color32::from_rgb(7, 148, 127);
#[derive(Default)]
struct Desktop {
    watch: Option<Task>,
    dirty: bool,
    open_review: bool,
    profiles: Vec<Profile>,
    idx: usize,
    collect: bool,
    /// The Settings page is open, over the dashboard or Collect files.
    settings: bool,
    view: View,
    filter: String,
    search: String,
    files: Vec<FileItem>,
    folders: Vec<String>,
    choices: Vec<String>,
    tree: Branch,
    rows: Vec<Row>,
    fold: BTreeMap<String, bool>,
    current: Option<Row>,
    selected: BTreeSet<usize>,
    anchor: usize,
    preview: bool,
    reveal: bool,
    thumb: Option<TextureHandle>,
    thumb_key: String,
    /// Why the selected file has no preview.
    thumb_error: String,
    task: Option<Task>,
    picker: String,
    picked: String,
    status: String,
    dialog: String,
    value: String,
    builder: Option<Builder>,
    output: Vec<usize>,
    action: String,
    locations: bool,
    preview_width: f32,
    /// The "What is BitBurrow?" help modal (F1).
    help: bool,
    /// Step, timing and play state of the help modal's animated tour.
    tour: screens::help::Tour,
    /// The watcher found files that need review; shown as a banner instead of stealing focus.
    review_banner: bool,
    /// Files the last scan couldn't read (engine "errors" count).
    scan_errors: u64,
    /// Last undoable catalog edit: toast text, the files as they were before, when it happened.
    undo: Option<Undo>,
    /// What came of opening or showing a file, shown over the page: the status bar is taken during a task.
    notice: Option<(String, Instant)>,
    /// Profile index a location dialog (rename/remove) acts on.
    target: usize,
    /// Dialog shown on the previous frame; Enter is ignored on the frame a dialog opens.
    shown: String,
    /// Nav target held while "Discard collection" asks.
    nav_to: Option<&'static str>,
    /// What closing the window does (ask, quit or tray), saved beside the profiles.
    prefs: Prefs,
    /// The window is hidden and BitBurrow runs from the tray icon.
    hidden: bool,
    /// Quit was chosen: let the next close request through.
    quitting: bool,
    /// "Remember my choice" in the close prompt.
    remember: bool,
    /// "Also tidy up the drive" in the Remove location dialog.
    tidy: bool,
    /// Root of the burrow the engine is removing from disk; its profile goes once that succeeds.
    retiring: Option<String>,
    /// The once-a-minute check for new files; runs beside `task`, never blocking the UI.
    probe: Option<Task>,
    /// When that check last started; none yet means now. Not egui's time: that stands still while the window is hidden.
    probed_at: Option<Instant>,
    /// What the last check found, so the same unreadable files don't rescan every minute.
    probe_seen: String,
    /// The watcher saw something happen since the last check.
    activity: bool,
    /// The running scan was started by the minute check, not by the user.
    auto_scan: bool,
    /// What automatic scans found; shown as a banner and in a Windows notification.
    changes: Changes,
    /// "Back up" was pressed for those files; starts as soon as nothing else is going on.
    backup_changes: bool,
    /// The running backup was started that way, so its result is reported there too.
    noted_backup: bool,
    /// Last source-cleanup check or result from the engine.
    clean: Value,
    /// "I understand" box in the Delete source files dialog.
    agree: bool,
    /// Result of the last backup, copy or restore ("copied" / "restored" message from the engine).
    report: Value,
    /// The backup location of the current profile can't be found (usually an unplugged drive).
    offline: bool,
    /// Sources the last scan couldn't find; their items stay listed as they were.
    missing: Vec<String>,
    /// Tells other apps which of their files are backed up.
    links: links::Links,
}
struct Undo {
    text: String,
    files: Vec<FileItem>,
    at: f64,
}
impl Desktop {
    fn new() -> Self {
        Self {
            profiles: profiles(),
            prefs: load_prefs(),
            links: links::Links::new(config().map(|c| c.with_file_name("desktop-links.json"))),
            filter: "General".into(),
            preview: true,
            ..Default::default()
        }
    }
    fn profile(&self) -> &Profile {
        &self.profiles[self.idx]
    }
    fn store(&self) {
        self.links.watching(&self.profiles);
        let Some(config) = config() else { return };
        if let Some(p) = config.parent() {
            let _ = std::fs::create_dir_all(p);
        }
        if let Ok(data) = serde_json::to_vec_pretty(&self.profiles) {
            let tmp = config.with_extension("tmp");
            if std::fs::write(&tmp, data).is_ok() {
                let _ = std::fs::rename(tmp, config);
            }
        }
    }
    fn load(&mut self, ctx: &Context) {
        self.watch = None;
        self.probe = None;
        self.probe_seen.clear();
        self.activity = false;
        self.backup_changes = false;
        self.noted_backup = false;
        if self.changes.root != self.profile().root {
            self.changes = Changes::of(&self.profile().root)
        }
        self.dirty = false;
        self.open_review = false;
        self.review_banner = false;
        self.scan_errors = 0;
        self.undo = None;
        self.missing.clear();
        self.files.clear();
        self.folders.clear();
        self.choices = choices(&[], &[]);
        self.reset_tree();
        self.status.clear();
        self.launch(ctx, json!({"cmd":"load"}))
    }
    fn launch(&mut self, ctx: &Context, mut v: Value) {
        if self.task.is_some() {
            return;
        }
        // The user's task wins over the minute check: stop it rather than share the catalog.
        if let Some(probe) = self.probe.take() {
            let _ = probe.tx.send("cancel".into());
        }
        if v.get("root").is_none() {
            v["root"] = json!(self.profile().root);
        }
        v["sources"] = json!(self.profile().sources);
        v["exclude"] = json!(exclusions(&self.profiles, self.idx));
        v["check"] = json!(self.prefs.video_check.key());
        self.task = Some(engine(v, ctx.clone()));
        ctx.request_repaint()
    }
    fn reset_tree(&mut self) {
        self.fold.clear();
        self.search.clear();
        self.rebuild()
    }
    fn rebuild(&mut self) {
        self.tree = Branch::default();
        self.selected.clear();
        self.current = None;
        self.thumb = None;
        self.thumb_key.clear();
        self.thumb_error.clear();
        let q = self.search.to_lowercase();
        for (i, f) in self.files.iter().enumerate() {
            if let Some(parts) = f.parts(self.view, &self.filter) {
                if !q.is_empty()
                    && !format!(
                        "{} {} {} {} {}",
                        parts.join("\\"),
                        f.name(),
                        f.tags,
                        f.reason,
                        f.category
                    )
                    .to_lowercase()
                    .contains(&q)
                {
                    continue;
                }
                self.tree.insert(&parts, Some((i, f)))
            }
        }
        if self.view == View::Collections && self.filter != "Default" {
            for path in &self.folders {
                if under(path, &self.filter) && path.to_lowercase().contains(&q) {
                    self.tree.insert(
                        &path.split('\\').map(String::from).collect::<Vec<_>>(),
                        None,
                    )
                }
            }
        }
        self.refresh_rows()
    }
    fn refresh_rows(&mut self) {
        self.rows.clear();
        self.tree.flatten(
            &self.files,
            &mut self.rows,
            "",
            0,
            &self.fold,
            !self.search.is_empty(),
        )
    }
    /// Opens a page by its name in the app bar.
    fn go(&mut self, page: &str) {
        self.settings = page == "Settings";
        if !self.settings {
            self.collect = page == "Collect files"
        }
    }
    fn set_view(&mut self, v: View, filter: &str) {
        self.settings = false;
        self.collect = true;
        self.builder = None;
        self.view = v;
        self.filter = filter.into();
        self.reset_tree()
    }
    fn scan(&mut self, ctx: &Context) {
        self.scan_dropping(ctx, &[])
    }
    /// Scan; items under `drop` leave the list even when they are outside every source.
    fn scan_dropping(&mut self, ctx: &Context, drop: &[String]) {
        self.status.clear();
        self.dirty = false;
        self.auto_scan = false;
        self.launch(ctx, json!({"cmd":"scan","drop":drop}))
    }
    /// Scans only what changed; the user's own Scan reads everything again.
    fn quick_scan(&mut self, ctx: &Context) {
        self.dirty = false;
        self.launch(ctx, json!({"cmd":"scan","quick":true}));
        self.auto_scan = true
    }
    /// The user isn't looking at the window.
    fn away(&self, ctx: &Context) -> bool {
        self.hidden || !ctx.input(|i| i.viewport().focused.unwrap_or(true))
    }
    /// Backs up the changed files that are ready, as the ordinary backup would.
    fn submit_changes(&mut self, ctx: &Context) {
        self.backup_changes = false;
        let entries: Vec<_> = self
            .changes
            .ready(&self.files)
            .map(|f| json!({"path":f.path,"hash":f.hash,"placement":f.output(View::Folders, "General")}))
            .collect();
        if entries.is_empty() {
            self.status = "The changed files are already backed up, or wait in Review.".into();
            return;
        }
        self.report = Value::Null;
        self.launch(ctx, json!({"cmd":"copy","files":entries,"destination":"","restricted":false}));
        self.noted_backup = true
    }
    fn watch_request(&self) -> Value {
        json!({"cmd":"watch","root":self.profile().root,"sources":self.profile().sources,
            "exclude":exclusions(&self.profiles, self.idx)})
    }
    /// (Re)starts the watcher for the current profile when its request changed.
    fn ensure_watch(&mut self, ctx: &Context) {
        let request = self.watch_request();
        if self.watch.as_ref().is_none_or(|watch| watch.request != request) {
            self.watch = Some(engine(request, ctx.clone()));
            if self.hidden
                && let Some(w) = &self.watch
            {
                let _ = w.tx.send("tray on".into());
            }
        }
    }
    /// Hides the window; the watcher's tray icon brings it back.
    fn to_tray(&mut self, ctx: &Context) {
        self.ensure_watch(ctx);
        if let Some(w) = &self.watch {
            let _ = w.tx.send("tray on".into());
        }
        self.hidden = true;
        // Windows forgets that a hidden window was minimised, and would bring it back tiny.
        if ctx.input(|i| i.viewport().minimized == Some(true)) {
            ctx.send_viewport_cmd(ViewportCommand::Minimized(false))
        }
        ctx.send_viewport_cmd(ViewportCommand::Visible(false));
    }
    fn show_window(&mut self, ctx: &Context) {
        if self.hidden
            && let Some(w) = &self.watch
        {
            let _ = w.tx.send("tray off".into());
        }
        self.hidden = false;
        ctx.send_viewport_cmd(ViewportCommand::Visible(true));
        ctx.send_viewport_cmd(ViewportCommand::Minimized(false));
        ctx.send_viewport_cmd(ViewportCommand::Focus);
    }
    fn quit(&mut self, ctx: &Context) {
        self.quitting = true;
        ctx.send_viewport_cmd(ViewportCommand::Close);
    }
    /// Closing asks once (or follows the remembered choice); Shift while closing always asks.
    fn close_requests(&mut self, ctx: &Context) {
        if !ctx.input(|i| i.viewport().close_requested()) || self.quitting {
            return;
        }
        let ask = ctx.input(|i| i.modifiers.shift) || !matches!(self.prefs.on_close.as_str(), "quit" | "tray");
        if !ask && self.prefs.on_close == "quit" {
            self.quitting = true;
            return;
        }
        ctx.send_viewport_cmd(ViewportCommand::CancelClose);
        if ask {
            self.show_window(ctx);
            self.remember = false;
            self.dialog = "Close BitBurrow".into();
        } else {
            self.to_tray(ctx);
        }
    }
    fn monitor(&mut self, ctx: &Context) {
        let mut show = false;
        let mut quit = false;
        if let Some(t) = &self.watch {
            while let Ok(event) = t.rx.try_recv() {
                match event["kind"].as_str() {
                    Some("changed") => self.activity = true,
                    Some("review") => {
                        self.open_review = true;
                        show = true
                    }
                    // The banner with the results is on every page.
                    Some("show" | "results") => show = true,
                    Some("backup") => self.backup_changes = true,
                    Some("quit") => quit = true,
                    Some("exit") => {
                        self.watch = None;
                        self.status =
                            "Monitoring stopped. Check source access and scan again.".into();
                        // Without a watcher there is no tray icon to come back from.
                        show = self.hidden;
                        break;
                    }
                    _ => {}
                }
            }
        }
        if quit {
            self.quit(ctx);
            return;
        }
        if show {
            self.show_window(ctx)
        }
        // Check the sources for changed files once a minute, in the window or from the tray.
        let left = self.probed_at.map_or(Duration::ZERO, |at| Duration::from_secs(60).saturating_sub(at.elapsed()));
        ctx.request_repaint_after(if self.offline { Duration::from_secs(5) } else { left.max(Duration::from_secs(1)) });
        if self.task.is_some() || self.builder.is_some() || !self.dialog.is_empty() {
            return;
        }
        if self.offline {
            // Nothing works without the drive; load the catalog as soon as it is back.
            if !unplugged(&self.profile().root) {
                self.load(ctx)
            }
            return;
        }
        if self.open_review {
            // Tell the user in the window rather than jumping views or stealing focus.
            self.open_review = false;
            self.review_banner = true;
        }
        if self.backup_changes {
            self.submit_changes(ctx)
        } else if self.dirty {
            self.quick_scan(ctx)
        } else if self.probe.is_none() && left.is_zero() && !self.profile().root.is_empty() {
            self.probed_at = Some(Instant::now());
            let request = json!({"cmd":"probe","root":self.profile().root,"sources":self.profile().sources,
                "exclude":exclusions(&self.profiles, self.idx),"retry":std::mem::take(&mut self.activity)});
            self.probe = Some(engine(request, ctx.clone()));
        }
    }
    /// Collects the minute check's reply; an error just waits for the next minute.
    fn receive_probe(&mut self, ctx: &Context) {
        let Some(t) = self.probe.as_mut() else { return };
        let mut done = false;
        while let Ok(msg) = t.rx.try_recv() {
            match msg["kind"].as_str().unwrap_or("") {
                "probe" => t.progress = msg,
                "error" => t.error = "failed".into(),
                "exit" => {
                    done = true;
                    break;
                }
                _ => {}
            }
        }
        if !done {
            return;
        }
        let t = self.probe.take().unwrap();
        // A probe for a profile the user has since left says nothing about the current one.
        if t.request["root"] != json!(self.profile().root) {
            return;
        }
        if !t.error.is_empty() {
            self.offline = unplugged(&self.profile().root);
            return;
        }
        self.probed(ctx, &t)
    }
    /// Forgets profile `target` (nothing on disk changes). The last one gives way to the default list.
    fn forget_profile(&mut self, ctx: &Context, target: usize) {
        if target >= self.profiles.len() {
            return;
        }
        let (idx, current) = index_after_remove(self.idx, target, self.profiles.len());
        self.profiles.remove(target);
        if self.profiles.is_empty() {
            self.profiles = default_profiles();
        }
        self.idx = idx.min(self.profiles.len() - 1);
        self.store();
        if current {
            self.watch = None;
            self.set_view(View::Folders, "General");
            self.collect = false;
            self.load(ctx)
        }
    }
    fn add_source(&mut self, ctx: &Context, path: String) {
        let p = &mut self.profiles[self.idx];
        if !p.sources.iter().any(|x| x.eq_ignore_ascii_case(&path)) {
            p.sources.push(path);
        }
        self.store();
        self.scan(ctx)
    }
    fn pick(&mut self, ctx: &Context, action: &str) {
        self.picked.clear();
        self.picker = action.into();
        self.launch(ctx, json!({"cmd":"pick"}))
    }
    fn receive(&mut self, ctx: &Context) {
        let Some(t) = self.task.as_mut() else { return };
        let mut exit = false;
        while let Ok(mut msg) = t.rx.try_recv() {
            match msg["kind"].as_str().unwrap_or("") {
                "entry" => match serde_json::from_value(msg["data"].take()) {
                    Ok(f) => t.result.push(f),
                    Err(e) => t.error = e.to_string(),
                },
                "folder" => t
                    .folders
                    .push(msg["name"].as_str().unwrap_or_default().into()),
                "progress" | "done" => t.progress = msg,
                "picked" => self.picked = msg["path"].as_str().unwrap_or_default().to_string(),
                "cleancheck" | "cleaned" => self.clean = msg,
                "copied" | "restored" => self.report = msg,
                "error" => {
                    t.error = msg["message"]
                        .as_str()
                        .unwrap_or("Operation failed")
                        .to_owned()
                }
                "thumbnail" => {
                    if self.current.as_ref().is_some_and(|r| r.key == msg["path"])
                        && let Some(s) = msg["png"].as_str()
                        && let Ok(data) = base64::engine::general_purpose::STANDARD.decode(s)
                        && let Ok(img) = image::load_from_memory(&data)
                    {
                        let mut pixels = img.to_rgba8();
                        if t.request["restricted"] == true && !self.reveal {
                            pixels = image::imageops::blur(&pixels, 26.0)
                        }
                        self.thumb = Some(ctx.load_texture(
                            "item",
                            ColorImage::from_rgba_unmultiplied(
                                [pixels.width() as usize, pixels.height() as usize],
                                pixels.as_raw(),
                            ),
                            TextureOptions::LINEAR,
                        ));
                    }
                }
                "exit" => {
                    if t.error.is_empty()
                        && let Some(err) = msg["error"].as_str()
                    {
                        t.error = err.into()
                    }
                    exit = true;
                    break;
                }
                _ => {}
            }
        }
        if !exit {
            ctx.request_repaint_after(std::time::Duration::from_millis(100));
            return;
        }
        let t = self.task.take().unwrap();
        if t.cmd == "thumb" {
            if self.current.as_ref().is_some_and(|r| t.request["path"] == r.key.as_str()) {
                self.thumb_error = t.error
            }
            return;
        }
        if !t.error.is_empty() {
            self.offline = unplugged(&self.profile().root)
        } else if t.cmd != "pick" {
            self.offline = false
        }
        // A restore always reports; a backup only when something was left out.
        if matches!(t.cmd.as_str(), "copy" | "restore")
            && !self.report.is_null()
            && (t.cmd == "restore" || report_failed(&self.report))
        {
            self.dialog = "Report".into()
        }
        if t.cmd == "cleancheck" {
            if t.error.is_empty() {
                self.agree = false;
                self.dialog = "Delete source files".into();
            } else {
                self.status = t.error;
            }
            return;
        }
        if t.cmd == "retire" {
            let root = self.retiring.take().unwrap_or_default();
            if !t.error.is_empty() {
                self.status = format!("The burrow was not removed: {}", t.error);
                return;
            }
            let name = self
                .profiles
                .iter()
                .find(|p| p.root.eq_ignore_ascii_case(&root))
                .map_or(String::new(), |p| p.name.clone());
            if let Some(i) = self.profiles.iter().position(|p| p.root.eq_ignore_ascii_case(&root)) {
                self.forget_profile(ctx, i);
            }
            let kept = t.progress["kept"].as_str().unwrap_or_default();
            self.status = if kept.is_empty() {
                format!("Removed {name}. There were no copies to keep.")
            } else {
                format!("Removed {name}. Your copies are kept in {kept}.")
            };
            return;
        }
        let noted = t.cmd == "copy" && std::mem::take(&mut self.noted_backup);
        if noted && self.away(ctx) && let Some(w) = &self.watch {
            let text = if t.error.is_empty() { backup_note(&self.report) } else { "The backup stopped. Open BitBurrow to see why.".into() };
            let _ = w.tx.send(format!("say {text}"));
        }
        if !t.error.is_empty() {
            // A failed automatic scan is tried again at the next check, one the user cancelled is not.
            if std::mem::take(&mut self.auto_scan) && !t.error.starts_with("Cancelled") {
                self.probe_seen.clear()
            }
            self.status = t.error;
            self.picked.clear();
            if t.cmd == "edit" {
                self.undo = None;
            }
            if t.cmd == "clean" && self.clean["kind"] != "cleaned" {
                self.clean = json!({"kind":"cleaned","unknown":true,"stopped":self.status});
            }
            if t.cmd == "copy" || t.cmd == "clean" {
                let message = self.status.clone();
                self.load(ctx);
                self.status = message;
            }
            return;
        }
        if t.cmd == "pick" {
            if self.picked.is_empty() {
                return;
            }
            let path = std::mem::take(&mut self.picked);
            match self.picker.as_str() {
                "source" => self.add_source(ctx, path),
                "destination" => {
                    let pos = self
                        .profiles
                        .iter()
                        .position(|p| p.root.eq_ignore_ascii_case(&path));
                    self.idx = pos.unwrap_or_else(|| {
                        self.profiles.push(Profile {
                            name: leaf(&path).to_string(),
                            root: path,
                            ..Default::default()
                        });
                        self.profiles.len() - 1
                    });
                    self.store();
                    self.set_view(View::Folders, "General");
                    self.load(ctx)
                }
                "restore" => self.submit_restore(ctx, path),
                "export" => {
                    self.picked = path;
                    self.dialog = "Copy to".into()
                }
                _ => {}
            }
            return;
        }
        if t.cmd != "edit" {
            // A scan, copy or load replaces the catalog, so an older snapshot must not overwrite it.
            self.undo = None;
        }
        let prior = self.current.as_ref().map(|r| r.key.clone());
        let skipped = t.progress["skips"].as_u64().unwrap_or(0);
        let errors = t.progress["errors"].as_u64().unwrap_or(0);
        if matches!(t.cmd.as_str(), "scan" | "standalone" | "untrack") {
            self.scan_errors = errors;
            self.missing = t.progress["missing"]
                .as_array()
                .into_iter()
                .flatten()
                .filter_map(|p| p.as_str().map(String::from))
                .collect();
        }
        let auto = t.cmd == "scan" && std::mem::take(&mut self.auto_scan);
        let fresh = auto && self.changes.add(&self.files, &t.result);
        self.files = t.result;
        self.changes.prune(&self.files);
        self.folders = t.folders;
        self.choices = choices(&self.files, &self.folders);
        let old_held = self.profile().held;
        self.profiles[self.idx].stats(&self.files);
        self.store();
        self.links.publish(self.profile(), &self.files);
        if matches!(t.cmd.as_str(), "standalone" | "scan" | "untrack")
            || t.cmd == "load" && !self.files.is_empty()
        {
            self.ensure_watch(ctx);
            if !auto
                && self.profile().held > old_held
                && let Some(w) = &self.watch
            {
                let _ = w.tx.send("notify".into());
            }
        }
        if self.profile().held == 0
            && let Some(w) = &self.watch
        {
            let _ = w.tx.send("clear".into());
        }
        self.rebuild();
        if let Some(key) = prior
            && let Some(n) = self.rows.iter().find(|r| r.key == key)
        {
            self.current = Some(n.clone());
            if let Some(i) = n.file {
                self.selected.insert(i);
            }
        }
        // In front, the banner says the same.
        if fresh && self.away(ctx) && let Some(w) = &self.watch {
            let tally = self.changes.tally(&self.files);
            let _ = w.tx.send(format!("{} {}", if tally.ready > 0 { "ready" } else { "changes" }, tally.text()));
        }
        if t.cmd == "restore" && t.request["destination"] == "" {
            // The files are back in their sources: scan so they are listed as originals again.
            self.dirty = true
        }
        self.status = match t.cmd.as_str() {
            "scan" if auto => format!(
                "Changes scanned    ·    {} files    ·    {} on hold",
                num(self.files.len()),
                self.profile().held
            ),
            "untrack" => format!("Stopped tracking the folder    ·    {} files", num(self.files.len())),
            "scan" | "standalone" => format!(
                "Scan complete    ·    {} files    ·    {} on hold    ·    {skipped} skipped    ·    {errors} errors",
                num(self.files.len()),
                self.profile().held
            ),
            "copy" | "restore" => report_status(&self.report),
            "edit" => "Changes saved to the local catalog.".into(),
            "clean" => format!(
                "{} originals deleted after verification. Copies kept in the backup folder.",
                num(self.clean["deleted"].as_u64().unwrap_or(0) as usize)
            ),
            _ => std::mem::take(&mut self.status),
        };
    }
    /// The minute check came back: scan the changes only when they aren't the ones it reported last time.
    fn probed(&mut self, ctx: &Context, t: &Task) {
        let print = t.progress["print"].as_str().unwrap_or_default();
        // Nothing found: the same change later is a new one.
        if print.is_empty() {
            self.probe_seen.clear()
        } else if print != self.probe_seen {
            self.probe_seen = print.into();
            if self.task.is_some() || self.builder.is_some() || !self.dialog.is_empty() {
                // Busy: the next idle frame scans.
                self.dirty = true;
                return;
            }
            self.quick_scan(ctx)
        }
    }
    fn edit(&mut self, ctx: &Context, items: Vec<FileItem>, folders: Vec<String>) {
        // A newer edit makes the older snapshot stale; callers that are undoable set a fresh one after this.
        self.undo = None;
        self.launch(ctx, json!({"cmd":"edit","files":items,"folders":folders}))
    }
    fn copy_dialog(&mut self, ctx: &Context, only: bool, export: bool) {
        if self.task.is_some() {
            return;
        }
        self.output = self
            .files
            .iter()
            .enumerate()
            .filter(|(i, f)| {
                !f.held()
                    && !f.removed
                    && f.parts(self.view, &self.filter).is_some()
                    && (!only || self.selected.contains(i))
                    && (export
                        || !f.verified
                        || !f.group.is_empty()
                        || !f.alias.is_empty()
                        || self.view == View::Collections
                        || only)
            })
            .map(|(i, _)| i)
            .collect();
        if self.output.is_empty() {
            self.status = if self.offline {
                "Connect the backup drive first.".into()
            } else if self.selected.iter().any(|&i| self.files[i].removed) {
                "The originals are gone, so there is nothing new to copy. Use Restore to get them back.".into()
            } else {
                "No ready files in this selection. Check Review or scan your sources.".into()
            };
            return;
        }
        self.picked.clear();
        if export {
            self.pick(ctx, "export")
        } else {
            self.dialog = "Back up".into()
        }
    }
    fn submit_copy(&mut self, ctx: &Context) {
        let entries: Vec<_> = self
            .output
            .iter()
            .map(|&i| {
                let f = &self.files[i];
                json!({"path":f.path,"hash":f.hash,"placement":f.output(self.view,&self.filter)})
            })
            .collect();
        self.report = Value::Null;
        self.launch(ctx,json!({"cmd":"copy","files":entries,"destination":self.picked,"restricted":self.view==View::Explicit}));
        self.picked.clear()
    }
    /// Asks where to restore the selected files that have a backup copy.
    fn restore_dialog(&mut self) {
        self.output = self.selected.iter().copied().filter(|&i| self.files[i].restorable()).collect();
        if self.output.is_empty() {
            self.status = "Nothing to restore: this selection has no backup copies.".into()
        } else {
            self.dialog = "Restore".into()
        }
    }
    /// Restores `output` below `destination`, or to the original folders when it is empty.
    fn submit_restore(&mut self, ctx: &Context, destination: String) {
        let files: Vec<_> = self
            .output
            .iter()
            .filter_map(|&i| self.files.get(i))
            .map(|f| json!({"path":f.path,"hash":f.hash}))
            .collect();
        self.report = Value::Null;
        self.launch(ctx, json!({"cmd":"restore","files":files,"destination":destination,"restricted":self.view==View::Explicit}))
    }
    fn selection(&self) -> Vec<FileItem> {
        self.selected
            .iter()
            .map(|&i| self.files[i].clone())
            .collect()
    }
    fn say(&mut self, text: &str) {
        self.notice = (!text.is_empty()).then(|| (text.into(), Instant::now()))
    }
    /// The file on disk behind an entry and whether it is a protected backup copy, or None after saying why.
    /// A backup copy is made read-only before anything else gets to it: a changed one can't be restored.
    fn locate(&mut self, id: usize) -> Option<(std::path::PathBuf, bool)> {
        let f = self.files.get(id)?;
        if f.private() && !self.reveal {
            self.say("Switch on Explicit previews with the eye in File details first, then try again.");
            return None;
        }
        let Some(path) = f.location(&self.profile().root) else {
            self.say("Neither the original nor a backup copy can be found. Is the drive connected?");
            return None;
        };
        let protected = path != std::path::Path::new(&f.path) && protect(&path);
        Some((path, protected))
    }
    /// Double-click or Open File: the original, or the backup copy when the original is gone.
    /// Works during a scan or backup too: it changes nothing in the catalog.
    fn open_file(&mut self, id: usize) {
        let Some((path, protected)) = self.locate(id) else { return };
        let (start, note) = opening(&path, &self.files[id].path, protected);
        let done = if start { open_with_windows(&path) } else { show_in_explorer(&path) };
        self.say(if done { note } else { "Windows couldn't open this file." })
    }
    fn show_file(&mut self, id: usize) {
        if let Some((path, _)) = self.locate(id)
            && !show_in_explorer(&path)
        {
            self.say("Explorer couldn't be opened.")
        }
    }
    /// The paths of the selected files, one per line. A single one is the file that Open File would open.
    fn selected_paths(&self) -> String {
        let root = &self.profile().root;
        if self.selected.len() == 1
            && let Some(path) = self.selected.first().and_then(|&i| self.files[i].location(root))
        {
            return path.to_string_lossy().into_owned();
        }
        self.selected.iter().map(|&i| self.files[i].listed_path(root)).collect::<Vec<_>>().join("\r\n")
    }
    fn apply_action(&mut self, ctx: &Context) {
        let action = std::mem::take(&mut self.action);
        if action.is_empty() || self.task.is_some() {
            return;
        }
        let mut files = self.selection();
        match action.as_str() {
            "Backup" => self.copy_dialog(ctx, true, false),
            "Copy to" => self.copy_dialog(ctx, true, true),
            "Restore" => self.restore_dialog(),
            "Standalone" | "Remove Standalone" | "Stop tracking" => {
                if let Some(r) = &self.current {
                    self.value = r.key.replace("\\\\", "\\");
                    self.dialog = action;
                }
            }
            "Rename" | "Create subfolder" | "New tag" | "Mark as Explicit"
            | "Unmark as Explicit" => {
                self.value = if action == "Rename" {
                    files.first().map_or(String::new(), |x| x.name().to_owned())
                } else {
                    String::new()
                };
                self.dialog = action;
            }
            _ => {
                let before = files.clone();
                let n = files.len();
                let plural = if n == 1 { "" } else { "s" };
                let text;
                let mut undoable = true;
                if action == "clear-tags" {
                    text = format!("Cleared tags on {n} file{plural}");
                    for f in &mut files {
                        f.tags.clear()
                    }
                } else if let Some(tag) = action.strip_prefix("tag:") {
                    let remove = files.iter().all(|f| f.tags.split(", ").any(|s| s == tag));
                    text = if remove {
                        format!("Removed tag “{tag}” from {n} file{plural}")
                    } else {
                        format!("Tagged {n} file{plural} “{tag}”")
                    };
                    for f in &mut files {
                        let mut tags: BTreeSet<String> = f
                            .tags
                            .split(", ")
                            .filter(|s| !s.is_empty())
                            .map(String::from)
                            .collect();
                        if remove {
                            tags.remove(tag);
                        } else {
                            tags.insert(tag.to_string());
                        }
                        f.tags = tags.into_iter().collect::<Vec<_>>().join(", ");
                    }
                } else if let Some(reason) = action.strip_prefix("reason:") {
                    // Flagging as explicit isolates the files in the engine; like Mark as Explicit, it is not undoable.
                    undoable = reason != "Possible explicit";
                    text = format!("Flagged {n} file{plural} as {reason}");
                    for f in &mut files {
                        f.reason = reason.into();
                        f.placement.clear();
                        f.category = match reason {
                            "ID or contract" | "Duplicate" | "Incomplete scan" => "Review",
                            "Possible explicit" => "Explicit",
                            other => {
                                f.withheld = false;
                                other
                            }
                        }
                        .into()
                    }
                } else if let Some(path) = action.strip_prefix("drop:") {
                    text = format!("Moved {n} file{plural} to {}", leaf(path));
                    for f in &mut files {
                        if f.held() || f.private() {
                            return;
                        }
                        if under(path, "Content") {
                            f.placement = path.into()
                        } else if under(path, "Timeline") {
                            f.timeline = path.into()
                        } else {
                            f.collections.retain(|p| !under(p, &self.filter));
                            f.collections.push(path.into())
                        }
                    }
                } else if let Some(name) = action.strip_prefix("include:") {
                    // Same rule as tags: ticked for all → remove from all, otherwise add the rest.
                    let remove = files.iter().all(|f| f.collections.iter().any(|x| x == name));
                    text = if remove {
                        format!("Removed {n} file{plural} from {name}")
                    } else {
                        format!("Added {n} file{plural} to {name}")
                    };
                    for f in &mut files {
                        let has = f.collections.iter().any(|x| x == name);
                        if remove {
                            f.collections.retain(|x| x != name)
                        } else if !has {
                            f.collections.push(name.into())
                        }
                    }
                } else {
                    return;
                }
                if files.is_empty() {
                    return;
                }
                self.edit(ctx, files, vec![]);
                if undoable {
                    self.undo = Some(Undo {
                        text,
                        files: before,
                        at: ctx.input(|i| i.time),
                    });
                }
            }
        }
    }
    fn check_cleanup(&mut self, ctx: &Context) {
        self.clean = Value::Null;
        self.launch(ctx, json!({"cmd":"cleancheck"}))
    }
    fn clean_dialog(&mut self, ui: &mut Ui) -> (bool, bool) {
        let c = &self.clean;
        let n = |k: &str| c[k].as_u64().unwrap_or(0) as usize;
        let running = self.task.as_ref().is_some_and(|t| t.cmd == "clean");
        if running {
            let pr = &self.task.as_ref().unwrap().progress;
            ui.heading("Deleting verified originals…");
            ui.label(format!(
                "{} / {}   ·   {}",
                num(pr["index"].as_u64().unwrap_or(0) as usize),
                num(n("ready")),
                pr["file"].as_str().unwrap_or("Checking…")
            ));
            ui.label("Each original and its copy are checked again right before deletion.");
            ui.add_space(12.);
            if ui.button("Stop").clicked()
                && let Some(t) = &self.task
            {
                let _ = t.tx.send("cancel".into());
            }
            return (false, false);
        }
        if c["kind"] == "cleaned" {
            let stopped = c["stopped"].as_str().unwrap_or("");
            ui.heading(if stopped.is_empty() { "Originals deleted" } else { "Cleanup stopped" });
            if c["unknown"] != true {
                ui.label(format!(
                    "{} originals deleted   ·   {} freed",
                    num(n("deleted")),
                    size(c["bytes"].as_u64().unwrap_or(0))
                ));
            }
            if !stopped.is_empty() {
                ui.colored_label(RED, stopped);
                ui.label(if c["unknown"] == true {
                    "Scan again to see which originals remain."
                } else {
                    "The run stopped at the first problem. Originals not deleted are still in place."
                });
            }
            ui.label("Copies stay in the backup folder. Folders are never removed.");
            ui.add_space(12.);
            return (ui.button("Close").clicked(), false);
        }
        let blocked = n("blockedCount");
        if blocked > 0 {
            ui.heading(format!("{} files block cleanup", num(blocked)));
            ui.label("Nothing will be deleted until every original has a verified, intact copy.");
            ScrollArea::vertical().max_height(180.).show(ui, |ui| {
                for b in c["blocked"].as_array().into_iter().flatten() {
                    ui.label(format!(
                        "{}  ·  {}",
                        b["name"].as_str().unwrap_or(""),
                        b["reason"].as_str().unwrap_or("")
                    ));
                }
            });
            ui.add_space(12.);
            return (ui.button("Close").clicked(), false);
        }
        if n("ready") == 0 {
            ui.label("No originals left to delete in these sources.");
            ui.add_space(12.);
            return (ui.button("Close").clicked(), false);
        }
        ui.heading(format!(
            "Delete {} originals   ·   {}",
            num(n("ready")),
            size(c["bytes"].as_u64().unwrap_or(0))
        ));
        ui.label("Checked just now: every copy exists, matches its original by SHA-256 and is a separate file.");
        ui.label("Each file is checked again right before it is deleted. Folders, excluded files and the backup folder are never touched.");
        for s in &self.profile().sources {
            ui.label(format!("Source  ·  {s}"));
        }
        if n("hidden") > 0 {
            ui.label(format!("Includes {} protected files (names hidden).", num(n("hidden"))));
        }
        if n("kept") > 0 {
            ui.label(format!("{} files you excluded stay in place.", num(n("kept"))));
        }
        if c["same"] == true {
            ui.colored_label(RED, "Copies are on the same drive as some originals. After deletion, a drive failure loses the only copy.");
        }
        ui.separator();
        ui.checkbox(&mut self.agree, "I understand these originals will be permanently deleted. Deleted files do not go to the Recycle Bin.");
        ui.add_space(12.);
        let mut keep = false;
        let mut go = false;
        ui.horizontal(|ui| {
            keep = ui.button("Keep originals").clicked();
            go = ui
                .add_enabled(
                    self.agree,
                    Button::new(RichText::new(format!("Delete {} originals", num(n("ready")))).color(WHITE)).fill(RED),
                )
                .clicked();
        });
        (keep, go)
    }
    /// Reverts the last catalog edit (toast "Undo" button or Ctrl+Z).
    pub(crate) fn undo_last(&mut self, ctx: &Context) {
        if self.task.is_some() {
            return;
        }
        if let Some(u) = self.undo.take() {
            self.edit(ctx, u.files, vec![]);
        }
    }
    /// Number of catalog files that come from `source` (the folder itself or anything below it).
    pub(crate) fn files_in(&self, source: &str) -> usize {
        let s = source.trim_end_matches('\\').to_lowercase();
        self.files
            .iter()
            .filter(|f| {
                let p = f.path.to_lowercase();
                p == s || p.starts_with(&format!("{s}\\"))
            })
            .count()
    }
    /// What a backup, copy or restore did, and which files it couldn't handle.
    fn report_dialog(&mut self, ctx: &Context) {
        let r = &self.report;
        let failed = r["failedCount"].as_u64().unwrap_or(0) as usize;
        let stopped = r["stopped"].as_str().unwrap_or("");
        let restore = r["kind"] == "restored";
        let word = |n: usize| if n == 1 { "file" } else { "files" };
        let heading = if failed > 0 {
            format!("{} {} {} not {}", num(failed), word(failed), if failed == 1 { "was" } else { "were" }, if restore { "restored" } else { "copied" })
        } else {
            "Restore complete".into()
        };
        let mut close = false;
        let modal = Modal::new(Id::unique("bitburrow-report"))
            .frame(
                Frame::new()
                    .fill(WHITE)
                    .stroke(Stroke::new(1., Color32::from_rgb(185, 201, 211)))
                    .inner_margin(Margin::same(22)),
            )
            .backdrop_color(Color32::from_rgba_unmultiplied(17, 43, 59, 107))
            .show(ctx, |ui| {
                ui.set_width(470.);
                ui.spacing_mut().item_spacing.y = 8.;
                ui.add(Label::new(RichText::new(heading).font(FontId::new(18., FontFamily::Name("heading".into()))).color(INK)).wrap());
                ui.add(Label::new(RichText::new(report_status(r)).size(13.5).color(MUTED)).wrap());
                if !stopped.is_empty() {
                    ui.add(Label::new(RichText::new(format!("Stopped early: {stopped}")).size(13.5).color(RED)).wrap());
                }
                let list = r["failed"].as_array().map_or(&[][..], |x| x.as_slice());
                if !list.is_empty() {
                    ScrollArea::vertical().max_height(220.).show(ui, |ui| {
                        ui.set_width(ui.available_width());
                        for f in list {
                            ui.add(Label::new(RichText::new(f["name"].as_str().unwrap_or("")).size(13.5).color(INK)).wrap());
                            ui.add(Label::new(RichText::new(f["reason"].as_str().unwrap_or("")).size(12.).color(MUTED)).wrap());
                        }
                    });
                }
                if failed > 0 {
                    let next = if restore {
                        "The backup copies are untouched. Fix the cause, then restore these files again."
                    } else {
                        "The originals are untouched. Fix the cause, scan again, then back up the rest."
                    };
                    ui.add(Label::new(RichText::new(next).size(13.5).color(MUTED)).wrap());
                }
                ui.add_space(10.);
                ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                    close = ui.add(Button::new(RichText::new("Close (Esc)").color(WHITE)).fill(TEAL)).clicked();
                });
            });
        if close || modal.should_close() {
            self.dialog.clear();
            self.shown.clear();
        }
    }
    fn dialog(&mut self, ctx: &Context) {
        let title = self.dialog.clone();
        if title.is_empty() {
            return;
        }
        if title == "Delete source files" {
            let mut done = false;
            Window::new(title.clone()).id(Id::unique("prompt")).collapsible(false).resizable(false).anchor(Align2::CENTER_CENTER,Vec2::ZERO).default_width(470.).show(ctx,|ui|{
                ui.set_min_width(420.);
                let (close, go) = self.clean_dialog(ui);
                if go && self.task.is_none() {
                    let files = self.clean["files"].clone();
                    self.launch(ctx, json!({"cmd":"clean","files":files}));
                }
                done = close;
            });
            if done {
                self.dialog.clear();
                self.clean = Value::Null;
            }
            return;
        }
        if title == "Report" {
            return self.report_dialog(ctx);
        }
        let idle = self.task.is_none();
        let n = self.selected.len();
        let word = |n: usize| if n == 1 { "file" } else { "files" };
        let profile = self.profile().name.clone();
        // (heading, confirm label, destructive)
        let (heading, yes, danger) = match title.as_str() {
            "Back up" => (
                format!("Back up {} {} to {profile}", num(self.output.len()), word(self.output.len())),
                format!("Back up {} {} (Enter)", num(self.output.len()), word(self.output.len())),
                false,
            ),
            "Copy to" => (
                format!("Copy {} {} to {}", num(self.output.len()), word(self.output.len()), leaf(&self.picked)),
                format!("Copy {} {} (Enter)", num(self.output.len()), word(self.output.len())),
                false,
            ),
            "Restore" => (
                format!("Restore {} {} from {profile}", num(self.output.len()), word(self.output.len())),
                "Put back (Enter)".into(),
                false,
            ),
            "Standalone" => ("Treat this folder as one item?".into(), "Apply and scan (Enter)".into(), false),
            "Remove Standalone" => ("Scan this folder file by file again?".into(), "Apply and scan (Enter)".into(), false),
            "Mark as Explicit" => (format!("Mark {} {} as Explicit?", num(n), word(n)), "Mark as Explicit".into(), true),
            "Unmark as Explicit" => (format!("Move {} {} back to Review?", num(n), word(n)), "Move to Review (Enter)".into(), false),
            "Remove source" => (format!("Stop watching {}?", self.value), "Remove source (Enter)".into(), false),
            "Stop tracking" => (format!("Stop tracking {}?", leaf(&self.value)), "Stop tracking (Enter)".into(), false),
            "Close BitBurrow" => ("Close BitBurrow or keep it running?".into(), "Keep running in the tray (Enter)".into(), false),
            "Discard collection" => ("Discard this collection?".into(), "Discard".into(), true),
            "Rename location" => ("Rename backup location".into(), "Rename (Enter)".into(), false),
            "Remove location" => (
                format!("Remove backup location “{}”?", self.profiles.get(self.target).map_or("", |p| p.name.as_str())),
                if self.tidy { "Remove burrow".into() } else { "Remove location".into() },
                true,
            ),
            "Rename" => ("Rename the copy".into(), "Save (Enter)".into(), false),
            "New tag" => (format!("New tag for {} {}", num(n), word(n)), "Add tag (Enter)".into(), false),
            other => (other.to_string(), "Save (Enter)".into(), false),
        };
        let amber_bg = Color32::from_rgb(253, 246, 232);
        let amber_line = Color32::from_rgb(232, 201, 140);
        let amber_ink = Color32::from_rgb(122, 78, 6);
        let mut ok = idle || matches!(title.as_str(), "Discard collection" | "Rename location" | "Close BitBurrow");
        let mut confirm = false;
        let mut cancel = false;
        let mut quit = false;
        let mut elsewhere = false;
        let modal = Modal::new(Id::unique("bitburrow-dialog"))
            .frame(
                Frame::new()
                    .fill(WHITE)
                    .stroke(Stroke::new(1., Color32::from_rgb(185, 201, 211)))
                    .inner_margin(Margin::same(22)),
            )
            .backdrop_color(Color32::from_rgba_unmultiplied(17, 43, 59, 107))
            .show(ctx, |ui| {
                ui.set_width(470.);
                ui.spacing_mut().item_spacing.y = 8.;
                ui.add(
                    Label::new(RichText::new(&heading).font(FontId::new(18., FontFamily::Name("heading".into()))).color(INK))
                        .wrap(),
                );
                ui.add_space(4.);
                let muted = |ui: &mut Ui, s: &str| {
                    ui.add(Label::new(RichText::new(s).size(13.5).color(MUTED)).wrap());
                };
                let file_list = |ui: &mut Ui, names: Vec<String>, total: usize| {
                    Frame::new()
                        .fill(Color32::from_rgb(246, 249, 251))
                        .stroke(Stroke::new(1., LINE))
                        .inner_margin(Margin::symmetric(12, 8))
                        .show(ui, |ui| {
                            ui.set_width(ui.available_width());
                            for s in &names {
                                ui.add(Label::new(RichText::new(s).size(13.).color(INK)).truncate());
                            }
                            if total > names.len() {
                                ui.label(
                                    RichText::new(format!("and {} more {}", num(total - names.len()), word(total - names.len())))
                                        .size(13.)
                                        .color(MUTED),
                                );
                            }
                        });
                };
                let text_field = |ui: &mut Ui, value: &mut String, hint: &str| {
                    let r = ui.add(TextEdit::singleline(value).hint_text(hint).desired_width(f32::INFINITY));
                    if ui.memory(|m| m.focused().is_none()) {
                        r.request_focus()
                    }
                };
                match title.as_str() {
                    "Back up" | "Copy to" => {
                        let dest = if self.picked.is_empty() {
                            format!(
                                "{}  /  .bitburrow  /  Backup{}",
                                self.profile().root,
                                if self.view == View::Explicit { "  /  Explicit" } else { "" }
                            )
                        } else {
                            self.picked.clone()
                        };
                        let bytes: u64 = self.output.iter().map(|&i| self.files[i].bytes).sum();
                        Grid::new("copy-facts").num_columns(2).spacing(vec2(16., 6.)).show(ui, |ui| {
                            for (k, v) in [
                                ("Size", size(bytes)),
                                ("Destination", dest),
                                ("Originals", "Stay in place; every copy is verified".into()),
                            ] {
                                ui.label(RichText::new(k).size(13.).color(MUTED));
                                ui.add(Label::new(RichText::new(v).size(13.5)).wrap());
                                ui.end_row();
                            }
                        });
                        let names = self
                            .output
                            .iter()
                            .take(5)
                            .map(|&i| {
                                let f = &self.files[i];
                                format!(
                                    "{}  /  {}",
                                    f.output(self.view, &self.filter),
                                    if f.private() || !f.group.is_empty() { "Protected file" } else { f.name() }
                                )
                            })
                            .collect();
                        file_list(ui, names, self.output.len());
                        if !self.search.is_empty() {
                            muted(ui, "The search only filters the display. Check the file count above.");
                        }
                        let target = if self.picked.is_empty() { &self.profile().root } else { &self.picked };
                        let drive = |p: &str| p.get(..2).filter(|d| d.ends_with(':')).map(|d| d.to_uppercase());
                        if let Some(d) = drive(target)
                            && self.output.iter().any(|&i| drive(&self.files[i].path).as_ref() == Some(&d))
                        {
                            let name = if self.picked.is_empty() { profile.clone() } else { leaf(&self.picked).to_string() };
                            Frame::new()
                                .fill(amber_bg)
                                .stroke(Stroke::new(1., amber_line))
                                .inner_margin(Margin::symmetric(12, 8))
                                .show(ui, |ui| {
                                    ui.set_width(ui.available_width());
                                    ui.label(
                                        RichText::new(format!("{name} is on the same drive as the originals ({d})"))
                                            .strong()
                                            .size(13.5)
                                            .color(amber_ink),
                                    );
                                    ui.add(
                                        Label::new(
                                            RichText::new("If that drive fails, you lose the originals and the copies together.")
                                                .size(13.)
                                                .color(amber_ink),
                                        )
                                        .wrap(),
                                    );
                                });
                        }
                    }
                    "Restore" => {
                        let bytes: u64 = self.output.iter().map(|&i| self.files[i].bytes).sum();
                        muted(
                            ui,
                            &format!(
                                "{}. Put {} back in the original folder, or choose another folder and BitBurrow recreates the subfolders there.",
                                size(bytes),
                                if self.output.len() == 1 { "it" } else { "them" }
                            ),
                        );
                        let names = self
                            .output
                            .iter()
                            .take(5)
                            .map(|&i| {
                                let f = &self.files[i];
                                if f.private() || !f.group.is_empty() { "Protected file".into() } else { f.path.clone() }
                            })
                            .collect();
                        file_list(ui, names, self.output.len());
                        muted(ui, "Each copy is checked before it is written. Nothing is overwritten: if a different file is in the way, the restored one gets a numbered name.");
                    }
                    "Standalone" | "Remove Standalone" => {
                        ui.add(Label::new(RichText::new(&self.value).size(13.5)).wrap());
                        muted(
                            ui,
                            if title == "Standalone" {
                                "BitBurrow adds a .burrowstandalone marker, rescans the folder and keeps it together as one unit."
                            } else {
                                "BitBurrow removes the .burrowstandalone marker and rescans, so each file is sorted on its own again."
                            },
                        );
                    }
                    "Mark as Explicit" => {
                        muted(
                            ui,
                            &format!(
                                "They move to the Explicit tab and leave every collection. They're only copied to {profile}'s separate Explicit folder, never next to ordinary files."
                            ),
                        );
                        let names = self.selected.iter().take(5).map(|&i| self.files[i].name().to_string()).collect();
                        file_list(ui, names, n);
                        muted(ui, "Copies that already exist are not moved.");
                    }
                    "Unmark as Explicit" => {
                        muted(ui, "They return to Review. Their original names become visible; previews stay hidden.");
                    }
                    "Remove source" => {
                        let count = self.files_in(&self.value);
                        let drive = if self.value.starts_with("\\\\") {
                            "the network share".to_string()
                        } else {
                            self.value.get(..2).unwrap_or("this drive").to_uppercase()
                        };
                        muted(
                            ui,
                            &format!(
                                "BitBurrow stops watching this folder, and the {} {} collected from it leave the list. Their collections and decisions are remembered in case you add the folder again.",
                                num(count),
                                word(count)
                            ),
                        );
                        muted(
                            ui,
                            &format!(
                                "Nothing is deleted: the files on {drive} and the copies already on {profile} stay where they are. You can add the folder again later."
                            ),
                        );
                    }
                    "Discard collection" => {
                        let (count, name) = self
                            .builder
                            .as_ref()
                            .map_or((0, String::new()), |b| (b.selected.len(), b.name.trim().to_string()));
                        let name = if name.is_empty() { "this collection".to_string() } else { format!("“{name}”") };
                        muted(
                            ui,
                            &format!(
                                "You've ticked {} {} for {name}. Leaving now throws that selection away.",
                                num(count),
                                word(count)
                            ),
                        );
                    }
                    "Rename location" => {
                        muted(ui, "Only the name shown in BitBurrow changes. The folder on disk keeps its name.");
                        text_field(ui, &mut self.value, "Backup name");
                        ok = !self.value.trim().is_empty();
                    }
                    "Remove location" => {
                        let root = self.profiles.get(self.target).map_or(String::new(), |p| p.root.clone());
                        let present = !root.is_empty() && std::path::Path::new(&root).join(".bitburrow").is_dir();
                        if !present {
                            self.tidy = false
                        }
                        muted(ui, "BitBurrow forgets this backup location and stops showing it on the dashboard.");
                        ui.add_enabled(
                            present,
                            Checkbox::new(&mut self.tidy, "Also remove the burrow from the drive and keep only the files"),
                        )
                        .on_disabled_hover_text("The drive isn't connected or holds no burrow, so only the entry goes.");
                        if self.tidy {
                            muted(
                                ui,
                                &format!(
                                    "Your copies (and older versions) move out of the hidden .bitburrow folder into “{}\\BitBurrow files” as plain folders. Then the catalog, drive ID, snapshots, saved standalone structures and index links are deleted. Files BitBurrow doesn't know stay.",
                                    root.trim_end_matches('\\')
                                ),
                            );
                            muted(
                                ui,
                                "Older versions keep their content-hash names, since the catalog that maps them to file names goes. Explicit copies become ordinary folders too. Your source folders are never touched.",
                            );
                        } else {
                            muted(
                                ui,
                                &format!("Nothing on the drive changes: everything in {root} stays where it is."),
                            );
                        }
                    }
                    "Stop tracking" => {
                        let count = self.files_in(&self.value);
                        let inside = self.profile().sources.iter().any(|s| same_or_under(&self.value, s));
                        ui.add(Label::new(RichText::new(&self.value).size(13.5)).wrap());
                        muted(
                            ui,
                            &if inside {
                                format!(
                                    "BitBurrow puts a .burrowignore file in this folder so scans skip it from now on, and its {} {} leave the list. Delete that file to track the folder again.",
                                    num(count),
                                    word(count)
                                )
                            } else {
                                format!("Its {} {}, left over from a removed source, leave the list.", num(count), word(count))
                            },
                        );
                        muted(ui, &format!("Nothing is deleted: the originals and the copies on {profile} stay where they are."));
                    }
                    "Close BitBurrow" => {
                        muted(
                            ui,
                            "In the tray, BitBurrow keeps watching your sources, checks them for new files every minute and tells you when it finds some.",
                        );
                        ui.checkbox(&mut self.remember, "Remember my choice (hold Shift while closing to see this again)");
                    }
                    _ => {
                        muted(
                            ui,
                            match title.as_str() {
                                "Rename" => "Name used for exported copies. The original keeps its name.",
                                "New tag" => "Tags are your own labels. They never change the files.",
                                _ => "Name",
                            },
                        );
                        text_field(ui, &mut self.value, "Name");
                        ok &= valid(&self.value);
                        if title == "New tag" {
                            // Tags are stored comma-separated, so a comma would split one tag into two.
                            ok &= !self.value.contains(',');
                        }
                    }
                }
                ui.add_space(10.);
                ui.horizontal(|ui| {
                    ui.with_layout(Layout::right_to_left(Align::Center), |ui| {
                        let discard = title == "Discard collection";
                        let fill = if danger { RED } else { TEAL };
                        if ui
                            .add_enabled(ok, Button::new(RichText::new(&yes).color(if discard { RED } else { WHITE })).fill(if discard { WHITE } else { fill }))
                            .clicked()
                        {
                            confirm = true
                        }
                        if title == "Close BitBurrow" && ui.button("Quit BitBurrow").clicked() {
                            quit = true
                        }
                        if title == "Restore" && ui.add_enabled(ok, Button::new("Choose a folder…")).clicked() {
                            elsewhere = true
                        }
                        let cancel_label = if discard { "Keep editing (Esc)" } else { "Cancel (Esc)" };
                        let b = if discard {
                            Button::new(RichText::new(cancel_label).color(WHITE)).fill(TEAL)
                        } else {
                            Button::new(cancel_label)
                        };
                        if ui.add(b).clicked() {
                            cancel = true
                        }
                    });
                });
            });
        if modal.should_close() {
            cancel = true
        }
        // Enter confirms safe dialogs only; destructive ones need a click. The Enter that opened
        // a dialog (a focused button) must not also confirm it on the same frame.
        let fresh = self.shown != title;
        self.shown = title.clone();
        if enter_confirms(danger, fresh, ok, cancel) && ctx.input(|i| i.key_pressed(Key::Enter)) {
            confirm = true
        }
        if quit {
            if self.remember {
                self.prefs.on_close = "quit".into();
                store_prefs(&self.prefs)
            }
            self.dialog.clear();
            self.quit(ctx)
        } else if elsewhere {
            self.dialog.clear();
            self.pick(ctx, "restore")
        } else if confirm {
            self.confirm_dialog(ctx, &title);
            self.dialog.clear()
        } else if cancel {
            self.picked.clear();
            self.nav_to = None;
            self.dialog.clear()
        }
        if self.dialog.is_empty() {
            self.shown.clear()
        }
    }
    /// Stops watching the source in `value`; its items leave the list (decisions are kept).
    fn remove_source(&mut self, ctx: &Context) {
        let value = self.value.clone();
        let p = &mut self.profiles[self.idx];
        p.sources.retain(|s| !s.trim_end_matches('\\').eq_ignore_ascii_case(value.trim_end_matches('\\')));
        self.store();
        self.scan_dropping(ctx, &[value])
    }
    fn confirm_dialog(&mut self, ctx: &Context, title: &str) {
        let mut files = self.selection();
        match title {
            "Back up" | "Copy to" => self.submit_copy(ctx),
            "Restore" => self.submit_restore(ctx, String::new()),
            "Standalone" | "Remove Standalone" => self.launch(
                ctx,
                json!({"cmd":"standalone","path":self.value,"enable":title=="Standalone"}),
            ),
            "Create subfolder" => {
                if let Some(n) = &self.current {
                    let path = format!("{}\\{}", n.key, self.value);
                    self.fold.insert(n.key.clone(), true);
                    self.edit(ctx, vec![], vec![path])
                }
            }
            "Remove source" => self.remove_source(ctx),
            "Stop tracking" => {
                let value = self.value.clone();
                if self.profile().sources.iter().any(|s| s.trim_end_matches('\\').eq_ignore_ascii_case(value.trim_end_matches('\\'))) {
                    self.remove_source(ctx)
                } else {
                    self.status.clear();
                    self.launch(ctx, json!({"cmd":"untrack","paths":[value]}))
                }
            }
            "Close BitBurrow" => {
                if self.remember {
                    self.prefs.on_close = "tray".into();
                    store_prefs(&self.prefs)
                }
                self.to_tray(ctx)
            }
            "Discard collection" => {
                self.builder = None;
                if let Some(page) = self.nav_to.take() {
                    self.go(page)
                }
            }
            "Rename location" => {
                if let Some(p) = self.profiles.get_mut(self.target) {
                    p.name = self.value.trim().to_string();
                    self.store()
                }
            }
            "Remove location" => {
                let Some(root) = self.profiles.get(self.target).map(|p| p.root.clone()) else { return };
                if !self.tidy {
                    // Only the profile entry goes; nothing on disk is touched.
                    return self.forget_profile(ctx, self.target);
                }
                // The engine clears the drive first; the entry goes only once that succeeded.
                if self.profile().root.eq_ignore_ascii_case(&root) {
                    self.watch = None;
                    self.probe = None;
                }
                self.links.pause();
                self.retiring = Some(root.clone());
                self.status = "Removing the burrow from the drive…".into();
                self.launch(ctx, json!({"cmd":"retire","root":root}))
            }
            _ => {
                let before = files.clone();
                for f in &mut files {
                    match title {
                        "Rename" => {
                            f.alias = if self.value == leaf(&f.path) {
                                String::new()
                            } else {
                                self.value.clone()
                            }
                        }
                        "New tag" => {
                            if !f.tags.split(", ").any(|t| t == self.value) {
                                if !f.tags.is_empty() {
                                    f.tags.push_str(", ")
                                }
                                f.tags.push_str(&self.value)
                            }
                        }
                        "Mark as Explicit" => {
                            f.category = "Explicit".into();
                            f.reason = "Explicit".into()
                        }
                        "Unmark as Explicit" => {
                            f.category = "Review".into();
                            f.reason = "Manual review".into()
                        }
                        _ => {}
                    }
                }
                if files.is_empty() {
                    return;
                }
                let n = files.len();
                let text = match title {
                    "Rename" => Some("Renamed the copy".to_string()),
                    "New tag" => Some(format!("Tagged {n} file{} “{}”", if n == 1 { "" } else { "s" }, self.value)),
                    _ => None,
                };
                self.edit(ctx, files, vec![]);
                // Explicit changes are not undoable: the engine isolates those files.
                self.undo = text.map(|text| Undo { text, files: before, at: ctx.input(|i| i.time) });
            }
        }
    }
}
fn setup(ctx: &Context) {
    ctx.set_theme(Theme::Light);
    ctx.options_mut(|o| o.input_options.max_double_click_delay = double_click_time());
    let mut fonts = FontDefinitions::default();
    let folder = known_folder(&windows_sys::Win32::UI::Shell::FOLDERID_Fonts);
    if let Some(dir) = &folder
        && let Ok(data) = std::fs::read(dir.join("segoeui.ttf"))
    {
        fonts
            .font_data
            .insert("segoe".into(), FontData::from_owned(data).into());
        fonts
            .families
            .entry(FontFamily::Proportional)
            .or_default()
            .insert(0, "segoe".into());
    }
    if let Some(dir) = &folder
        && let Ok(data) = std::fs::read(dir.join("segoeuib.ttf"))
    {
        fonts
            .font_data
            .insert("segoe-bold".into(), FontData::from_owned(data).into());
        let mut family = fonts.families[&FontFamily::Proportional].clone();
        family.insert(0, "segoe-bold".into());
        fonts
            .families
            .insert(FontFamily::Name("heading".into()), family);
    }
    let fallback = fonts.families[&FontFamily::Proportional].clone();
    fonts
        .families
        .entry(FontFamily::Name("heading".into()))
        .or_insert(fallback);
    ctx.set_fonts(fonts);
    ctx.global_style_mut(|s| {
        s.spacing.button_padding = vec2(12., 7.);
        s.spacing.interact_size.y = 30.;
        s.spacing.item_spacing = vec2(7., 6.);
        s.visuals.override_text_color = Some(INK);
        s.visuals.window_corner_radius = CornerRadius::ZERO;
        s.visuals.menu_corner_radius = CornerRadius::ZERO;
        s.visuals.widgets.inactive.weak_bg_fill = WHITE;
        s.visuals.widgets.inactive.bg_stroke = Stroke::new(1., LINE);
        s.visuals.widgets.hovered.weak_bg_fill = Color32::from_rgb(224, 243, 239);
        for w in [
            &mut s.visuals.widgets.inactive,
            &mut s.visuals.widgets.noninteractive,
            &mut s.visuals.widgets.hovered,
            &mut s.visuals.widgets.active,
            &mut s.visuals.widgets.open,
        ] {
            w.corner_radius = CornerRadius::ZERO
        }
        s.text_styles
            .insert(TextStyle::Body, FontId::proportional(14.));
        s.text_styles
            .insert(TextStyle::Button, FontId::proportional(14.));
    });
}
impl eframe::App for Desktop {
    /// Runs every frame, also while the window is hidden in the tray (then `ui` is skipped).
    fn logic(&mut self, ctx: &Context, _: &mut eframe::Frame) {
        self.receive(ctx);
        self.receive_probe(ctx);
        self.monitor(ctx);
        self.close_requests(ctx);
    }
    fn ui(&mut self, ui: &mut Ui, _: &mut eframe::Frame) {
        self.draw(ui)
    }
}
fn main() -> eframe::Result {
    #[cfg(feature = "render")]
    if std::env::args().nth(1).as_deref() == Some("--render") {
        render::run();
        return Ok(());
    }
    let icon = image::load_from_memory(include_bytes!("../assets/launcher-icon.png"))
        .expect("embedded BitBurrow icon")
        .into_rgba8();
    let opts = eframe::NativeOptions {
        viewport: ViewportBuilder::default()
            .with_icon(IconData { width: icon.width(), height: icon.height(), rgba: icon.into_raw() })
            .with_inner_size([1210., 830.])
            .with_min_inner_size([940., 680.])
            // The app bar is the title bar (GitForge style): no Windows caption above it.
            .with_decorations(false)
            .with_maximized(true),
        ..Default::default()
    };
    eframe::run_native(
        "BitBurrow",
        opts,
        Box::new(|cc| {
            setup(&cc.egui_ctx);
            let mut app = Desktop::new();
            app.load(&cc.egui_ctx);
            Ok(Box::new(app))
        }),
    )
}
#[cfg(test)]
mod tests {
    use super::*;
    fn desk(paths: &[&str]) -> Desktop {
        Desktop {
            files: paths
                .iter()
                .map(|p| FileItem { path: (*p).into(), ..Default::default() })
                .collect(),
            ..Default::default()
        }
    }
    #[test]
    fn files_in_counts_files_under_folder() {
        let d = desk(&["C:\\Photos\\a.jpg", "C:\\Photos\\sub\\b.jpg", "C:\\Other\\c.jpg"]);
        assert_eq!(d.files_in("C:\\Photos"), 2);
    }
    #[test]
    fn files_in_is_case_insensitive() {
        let d = desk(&["C:\\Photos\\a.jpg"]);
        assert_eq!(d.files_in("c:\\PHOTOS"), 1);
    }
    #[test]
    fn files_in_ignores_trailing_backslash() {
        let d = desk(&["C:\\Photos\\a.jpg"]);
        assert_eq!(d.files_in("C:\\Photos\\"), 1);
        assert_eq!(d.files_in("C:\\Photos\\\\"), 1);
    }
    #[test]
    fn files_in_does_not_match_sibling_with_same_prefix() {
        let d = desk(&["C:\\Photos2\\a.jpg", "C:\\Photos\\b.jpg"]);
        assert_eq!(d.files_in("C:\\Photos"), 1);
    }
    #[test]
    fn files_in_counts_exact_path_match() {
        let d = desk(&["C:\\Photos\\a.jpg"]);
        assert_eq!(d.files_in("C:\\Photos\\a.jpg"), 1);
    }
    #[test]
    fn files_in_drive_root() {
        let d = desk(&["C:\\a.jpg", "D:\\b.jpg"]);
        assert_eq!(d.files_in("C:\\"), 1);
    }
    #[test]
    fn files_in_empty_catalog_or_no_match_is_zero() {
        assert_eq!(desk(&[]).files_in("C:\\x"), 0);
        assert_eq!(desk(&["C:\\a"]).files_in("E:\\x"), 0);
    }
    #[test]
    fn files_in_empty_source_matches_nothing_rooted() {
        // "" -> prefix "\\": no catalog path starts with a backslash
        assert_eq!(desk(&["C:\\a.jpg"]).files_in(""), 0);
    }
    #[test]
    fn files_in_forward_slash_source_does_not_match() {
        // documents current behaviour: only backslashes are understood
        assert_eq!(desk(&["C:\\Photos\\a.jpg"]).files_in("C:/Photos"), 0);
    }

    // --- Settings page: navigation, and the sampling setting sent to the engine.
    #[test]
    fn go_opens_settings_over_the_page_in_use() {
        for collect in [false, true] {
            let mut d = Desktop { collect, ..Default::default() };
            d.go("Settings");
            assert!(d.settings);
            assert_eq!(d.collect, collect);
        }
    }
    #[test]
    fn go_to_another_page_closes_settings() {
        for (page, collect) in [("Dashboard", false), ("Collect files", true)] {
            let mut d = Desktop { settings: true, collect: !collect, ..Default::default() };
            d.go(page);
            assert!(!d.settings, "{page}");
            assert_eq!(d.collect, collect, "{page}");
        }
    }
    #[test]
    fn set_view_closes_settings() {
        let mut d = Desktop { settings: true, ..Default::default() };
        d.set_view(View::default(), "");
        assert!(!d.settings);
        assert!(d.collect);
    }
    #[test]
    fn discard_collection_goes_to_the_page_that_was_clicked() {
        for (page, settings, collect) in [("Settings", true, true), ("Dashboard", false, false), ("Collect files", false, true)] {
            let mut d = Desktop { collect: true, builder: Some(Default::default()), nav_to: Some(page), ..Default::default() };
            d.confirm_dialog(&eframe::egui::Context::default(), "Discard collection");
            assert!(d.builder.is_none(), "{page}");
            assert_eq!((d.settings, d.collect), (settings, collect), "{page}");
            assert!(d.nav_to.is_none(), "{page}");
        }
    }
    /// What `launch` sends. No engine is beside the test binary, so nothing runs.
    fn launched(check: Option<VideoCheck>) -> serde_json::Value {
        let mut d = Desktop { profiles: vec![Profile::default()], ..Default::default() };
        if let Some(check) = check {
            d.prefs.video_check = check;
        }
        d.launch(&eframe::egui::Context::default(), serde_json::json!({"cmd":"scan"}));
        d.task.expect("nothing was sent").request
    }
    #[test]
    fn launch_sends_the_balanced_video_check_by_default() {
        let request = launched(None);
        assert_eq!(request["check"], "balanced");
        assert!(request.get("sample").is_none(), "{request}");
    }
    #[test]
    fn launch_sends_the_chosen_video_check() {
        for (check, name) in VideoCheck::ALL.into_iter().zip(["quick", "balanced", "thorough"]) {
            assert_eq!(launched(Some(check))["check"], name);
        }
    }

    mod tour {
        use crate::screens::help::Tour;
        const NI: f64 = f64::NEG_INFINITY;
        fn on(t: &Tour) -> [bool; 4] {
            [t.stages[0].0, t.stages[1].0, t.stages[2].0, t.stages[3].0]
        }
        #[test]
        fn default_is_step_one_playing_all_off() {
            let t = Tour::default();
            assert_eq!(t.step, 1);
            assert!(t.playing);
            assert!(!t.opened);
            assert_eq!(t.stages, [(false, NI); 4]);
        }
        #[test]
        fn duration_per_step() {
            assert_eq!(Tour::duration(5), 6.5);
            assert_eq!(Tour::duration(4), 4.2);
            for s in [1, 2, 3] {
                assert_eq!(Tour::duration(s), 3.4);
            }
        }
        #[test]
        fn show_turns_on_stages_up_to_n() {
            let mut t = Tour::default();
            for (n, exp) in [
                (1, [false; 4]),
                (2, [true, false, false, false]),
                (3, [true, true, false, false]),
                (5, [true; 4]),
            ] {
                t.show(n, 1.);
                assert_eq!(on(&t), exp, "step {n}");
                assert_eq!(t.step, n);
            }
        }
        #[test]
        fn show_clamps_out_of_range() {
            let mut t = Tour::default();
            t.show(0, 1.);
            assert_eq!(t.step, 1);
            t.show(99, 2.);
            assert_eq!(t.step, 5);
            assert_eq!(on(&t), [true; 4]);
        }
        #[test]
        fn show_sets_since() {
            let mut t = Tour::default();
            t.show(3, 7.5);
            assert_eq!(t.since, 7.5);
        }
        #[test]
        fn show_keeps_timestamp_when_stage_does_not_flip() {
            let mut t = Tour::default();
            t.show(2, 1.);
            t.show(3, 5.);
            assert_eq!(t.stages[0], (true, 1.));
            assert_eq!(t.stages[1], (true, 5.));
            assert_eq!(t.stages[2], (false, NI));
        }
        #[test]
        fn show_going_back_turns_stages_off_with_now() {
            let mut t = Tour::default();
            t.show(4, 1.);
            t.show(2, 9.);
            assert_eq!(t.stages[0], (true, 1.));
            assert_eq!(t.stages[1], (false, 9.));
            assert_eq!(t.stages[2], (false, 9.));
        }
        #[test]
        fn pick_other_step_just_shows_it() {
            let mut t = Tour::default();
            t.show(2, 1.);
            t.pick(4, 3.);
            assert_eq!(t.step, 4);
            assert_eq!(t.stages[0], (true, 1.));
            assert_eq!(t.stages[2], (true, 3.));
        }
        #[test]
        fn pick_current_step_restarts_stages() {
            let mut t = Tour::default();
            t.show(3, 1.);
            t.pick(3, 10.);
            assert_eq!(t.step, 3);
            assert_eq!(t.since, 10.);
            assert_eq!(on(&t), [true, true, false, false]);
            assert_eq!(t.stages[0], (true, 10.));
            assert_eq!(t.stages[1], (true, 10.));
        }
        #[test]
        fn pick_current_step_one_stays_one() {
            let mut t = Tour::default();
            t.pick(1, 2.);
            assert_eq!(t.step, 1);
            assert_eq!(on(&t), [false; 4]);
        }
        #[test]
        fn tick_does_not_advance_before_duration() {
            let mut t = Tour::default();
            t.show(1, 0.);
            t.tick(3.39);
            assert_eq!(t.step, 1);
        }
        #[test]
        fn tick_advances_at_duration() {
            let mut t = Tour::default();
            t.show(1, 0.);
            t.tick(3.4);
            assert_eq!(t.step, 2);
            assert_eq!(t.since, 3.4);
        }
        #[test]
        fn tick_uses_longer_duration_for_steps_4_and_5() {
            let mut t = Tour::default();
            t.show(4, 0.);
            t.tick(4.1);
            assert_eq!(t.step, 4);
            t.tick(4.2);
            assert_eq!(t.step, 5);
            t.tick(4.2 + 6.4);
            assert_eq!(t.step, 5);
            t.tick(4.2 + 6.6);
            assert_eq!(t.step, 1);
        }
        #[test]
        fn tick_wraps_five_to_one_and_clears_stages() {
            let mut t = Tour::default();
            t.show(5, 0.);
            t.tick(6.5);
            assert_eq!(t.step, 1);
            assert_eq!(on(&t), [false; 4]);
            assert_eq!(t.stages[3], (false, 6.5));
        }
        #[test]
        fn tick_paused_never_advances() {
            let mut t = Tour::default();
            t.playing = false;
            t.show(1, 0.);
            t.tick(1000.);
            assert_eq!(t.step, 1);
        }
        #[test]
        fn tick_advances_only_one_step_per_call() {
            let mut t = Tour::default();
            t.show(1, 0.);
            t.tick(1000.);
            assert_eq!(t.step, 2);
        }
        #[test]
        fn stage_never_on_is_zero() {
            let t = Tour::default();
            assert_eq!(t.stage(2, 0., 0., 1.), 0.);
            assert_eq!(t.stage(5, 100., 0.3, 1.), 0.);
        }
        #[test]
        fn stage_eases_in_with_delay() {
            let mut t = Tour::default();
            t.show(2, 10.);
            assert_eq!(t.stage(2, 10., 0.5, 1.), 0.);
            assert_eq!(t.stage(2, 10.5, 0.5, 1.), 0.);
            assert!((t.stage(2, 11., 0.5, 1.) - 0.5).abs() < 1e-6); // smoothstep(0.5)
            assert_eq!(t.stage(2, 11.5, 0.5, 1.), 1.);
            assert_eq!(t.stage(2, 500., 0.5, 1.), 1.);
        }
        #[test]
        fn stage_is_smoothstep_not_linear() {
            let mut t = Tour::default();
            t.show(2, 0.);
            let v = t.stage(2, 0.25, 0., 1.);
            assert!((v - 0.15625).abs() < 1e-6, "{v}");
        }
        #[test]
        fn stage_fades_out_when_turned_off() {
            let mut t = Tour::default();
            t.show(2, 0.);
            t.show(1, 10.);
            assert_eq!(t.stage(2, 10., 0., 1.), 1.);
            assert!((t.stage(2, 10.5, 0., 1.) - 0.5).abs() < 1e-6);
            assert_eq!(t.stage(2, 11., 0., 1.), 0.);
        }
        #[test]
        fn stage_output_always_within_unit_range() {
            let mut t = Tour::default();
            t.show(3, 2.);
            t.show(1, 4.);
            for k in 2..=5 {
                for i in -20..200 {
                    let v = t.stage(k, i as f64 * 0.1, 0.2, 0.7);
                    assert!((0. ..=1.).contains(&v), "k={k} i={i} v={v}");
                }
            }
        }
        #[test]
        fn stage_k_out_of_range_is_clamped_not_panicking() {
            let t = Tour::default();
            let _ = t.stage(0, 0., 0., 1.);
            let _ = t.stage(9, 0., 0., 1.);
        }
    }
    /// A desktop with `key` selected and a finished engine task for `path` waiting to be received.
    fn finished(cmd: &str, key: &str, path: &str, messages: &[serde_json::Value]) -> Desktop {
        let (tx, _controls) = std::sync::mpsc::channel();
        let (send, rx) = std::sync::mpsc::channel();
        for m in messages {
            send.send(m.clone()).unwrap();
        }
        Desktop {
            current: Some(Row {
                name: key.into(),
                key: key.into(),
                depth: 0,
                file: None,
                count: 0,
                done: 0,
                bytes: 0,
                standalone: false,
                open: false,
            }),
            status: "before".into(),
            task: Some(Task {
                cmd: cmd.into(),
                tx,
                rx,
                request: serde_json::json!({"cmd": cmd, "path": path}),
                result: vec![],
                folders: vec![],
                error: String::new(),
                paused: false,
                progress: serde_json::Value::Null,
            }),
            ..Default::default()
        }
    }
    fn failed(message: &str) -> [serde_json::Value; 2] {
        [
            serde_json::json!({"kind": "error", "message": message}),
            serde_json::json!({"kind": "exit"}),
        ]
    }
    #[test]
    fn thumb_error_is_kept_for_the_selected_file() {
        let mut d = finished("thumb", "C:\\a.jpg", "C:\\a.jpg", &failed("The file changed. Scan again."));
        d.receive(&eframe::egui::Context::default());
        assert_eq!(d.thumb_error, "The file changed. Scan again.");
        assert!(d.task.is_none());
        assert_eq!(d.status, "before", "a failed preview is not a status message");
    }
    #[test]
    fn thumb_error_of_a_file_no_longer_selected_is_dropped() {
        let mut d = finished("thumb", "C:\\b.jpg", "C:\\a.jpg", &failed("The file changed. Scan again."));
        d.receive(&eframe::egui::Context::default());
        assert_eq!(d.thumb_error, "");
        assert!(d.task.is_none());
    }
    #[test]
    fn thumb_error_is_dropped_when_nothing_is_selected() {
        let mut d = finished("thumb", "C:\\a.jpg", "C:\\a.jpg", &failed("boom"));
        d.current = None;
        d.receive(&eframe::egui::Context::default());
        assert_eq!(d.thumb_error, "");
    }
    #[test]
    fn thumb_error_takes_the_exit_error_of_a_stopped_engine() {
        let exit = [serde_json::json!({"kind": "exit", "error": "BitBurrow.Engine.exe: not found"})];
        let mut d = finished("thumb", "C:\\a.jpg", "C:\\a.jpg", &exit);
        d.receive(&eframe::egui::Context::default());
        assert_eq!(d.thumb_error, "BitBurrow.Engine.exe: not found");
    }
    #[test]
    fn thumb_without_an_error_leaves_no_note() {
        let done = [serde_json::json!({"kind": "done"}), serde_json::json!({"kind": "exit"})];
        let mut d = finished("thumb", "C:\\a.jpg", "C:\\a.jpg", &done);
        d.receive(&eframe::egui::Context::default());
        assert_eq!(d.thumb_error, "");
    }
    #[test]
    fn rebuild_clears_thumb_error() {
        let mut d = desk(&[]);
        d.thumb_error = "The file changed. Scan again.".into();
        d.rebuild();
        assert_eq!(d.thumb_error, "");
    }

    // `withheld` (no preview): only approving a real category clears it. These read the request the
    // desktop sends; no engine is beside the test binary, so nothing runs.
    fn withheld_desk() -> Desktop {
        Desktop {
            profiles: vec![Profile::default()],
            files: vec![FileItem {
                path: "C:\\s\\a.jpg".into(),
                category: "Images".into(),
                reason: "Images".into(),
                tags: "old".into(),
                removed: true,
                withheld: true,
                ..Default::default()
            }],
            selected: [0].into_iter().collect(),
            ..Default::default()
        }
    }
    fn sent(d: &Desktop) -> serde_json::Value {
        let request = &d.task.as_ref().expect("no edit was sent").request;
        assert_eq!(request["cmd"], "edit");
        request["files"][0].clone()
    }
    fn acted(action: &str) -> serde_json::Value {
        let mut d = withheld_desk();
        d.action = action.into();
        d.apply_action(&eframe::egui::Context::default());
        sent(&d)
    }
    fn confirmed(dialog: &str, value: &str) -> serde_json::Value {
        let ctx = eframe::egui::Context::default();
        setup(&ctx);
        let mut d = withheld_desk();
        d.dialog = dialog.into();
        d.shown = dialog.into(); // not the frame that opened it, so Enter confirms
        d.value = value.into();
        let enter = eframe::egui::Event::Key {
            key: Key::Enter,
            physical_key: None,
            pressed: true,
            repeat: false,
            modifiers: Default::default(),
        };
        let input = eframe::egui::RawInput { events: vec![enter], ..Default::default() };
        ctx.begin_pass(input);
        d.dialog(&ctx);
        ctx.end_pass().textures_delta.clear();
        sent(&d)
    }
    #[test]
    fn approving_a_category_clears_withheld() {
        for name in ["Images", "Videos", "Documents", "Software", "Generic", "Motorcycles"] {
            let f = acted(&format!("reason:{name}"));
            assert_eq!((f["category"].as_str(), f["withheld"].as_bool()), (Some(name), Some(false)), "{name}");
        }
    }
    #[test]
    fn review_reasons_keep_withheld() {
        for name in ["ID or contract", "Duplicate", "Incomplete scan"] {
            let f = acted(&format!("reason:{name}"));
            assert_eq!((f["category"].as_str(), f["withheld"].as_bool()), (Some("Review"), Some(true)), "{name}");
        }
    }
    #[test]
    fn tag_edits_keep_withheld() {
        for action in ["tag:new", "tag:old", "clear-tags"] {
            assert_eq!(acted(action)["withheld"], true, "{action}");
        }
    }
    #[test]
    fn moving_keeps_withheld() {
        for action in ["drop:Content\\Trips", "drop:Timeline\\2020", "drop:Mine", "include:Mine"] {
            assert_eq!(acted(action)["withheld"], true, "{action}");
        }
    }
    #[test]
    fn rename_and_new_tag_dialogs_keep_withheld() {
        let f = confirmed("Rename", "b.jpg");
        assert_eq!((f["alias"].as_str(), f["withheld"].as_bool()), (Some("b.jpg"), Some(true)));
        let f = confirmed("New tag", "new");
        assert_eq!((f["tags"].as_str(), f["withheld"].as_bool()), (Some("old, new"), Some(true)));
    }
    #[test]
    fn unmark_dialog_sends_review_and_keeps_withheld() {
        let f = confirmed("Unmark as Explicit", "");
        assert_eq!((f["category"].as_str(), f["withheld"].as_bool()), (Some("Review"), Some(true)));
    }

    // --- Automatic scans: the minute check, the watcher, and what they found. Engine tasks are built
    // here but no engine is beside the test binary; replies are fed in by hand.

    /// `receive` saves the profile list: point it at a throwaway folder, never the user's settings.
    fn sandbox() {
        static ONCE: std::sync::Once = std::sync::Once::new();
        ONCE.call_once(|| {
            let dir = std::env::temp_dir().join(format!("bitburrow-test-{}", std::process::id()));
            // Windows allows this with other threads running; no test wants the real value.
            unsafe { std::env::set_var("LOCALAPPDATA", dir) };
        });
        assert!(config().is_some_and(|c| c.starts_with(std::env::temp_dir())));
    }
    const ROOT: &str = "C:\\bitburrow-test-no-such-root";
    fn auto_desk() -> Desktop {
        sandbox();
        Desktop {
            profiles: vec![Profile { root: ROOT.into(), ..Default::default() }],
            changes: Changes::of(ROOT),
            ..Default::default()
        }
    }
    type Pipe = std::sync::mpsc::Sender<serde_json::Value>;
    type Sent = std::sync::mpsc::Receiver<String>;
    /// A task for `request` whose replies come from `Pipe` and whose stdin is read from `Sent`.
    fn fake(request: serde_json::Value) -> (Task, Pipe, Sent) {
        let (tx, controls) = std::sync::mpsc::channel();
        let (send, rx) = std::sync::mpsc::channel();
        let task = Task {
            cmd: request["cmd"].as_str().unwrap().into(),
            tx,
            rx,
            request,
            result: vec![],
            folders: vec![],
            error: String::new(),
            paused: false,
            progress: serde_json::Value::Null,
        };
        (task, send, controls)
    }
    /// A watcher the desktop keeps (its request is the current one).
    fn watched(d: &mut Desktop) -> (Pipe, Sent) {
        let (task, events, sent) = fake(d.watch_request());
        d.watch = Some(task);
        (events, sent)
    }
    fn exit() -> serde_json::Value {
        serde_json::json!({"kind":"exit"})
    }
    fn found(path: &str, hash: &str, category: &str) -> FileItem {
        FileItem {
            path: path.into(),
            hash: hash.into(),
            identity: path.into(),
            category: category.into(),
            ..Default::default()
        }
    }
    /// Finishes a task of `cmd` with `result`, as `receive` sees it.
    fn finish(d: &mut Desktop, cmd: &str, result: Vec<FileItem>) {
        let (mut task, replies, _) = fake(serde_json::json!({"cmd":cmd}));
        task.result = result;
        replies.send(exit()).unwrap();
        d.task = Some(task);
        d.receive(&eframe::egui::Context::default());
    }
    fn auto_finish(d: &mut Desktop, result: Vec<FileItem>) {
        d.auto_scan = true;
        finish(d, "scan", result)
    }
    fn lines(sent: &Sent) -> Vec<String> {
        sent.try_iter().filter(|l| l != "clear").collect()
    }
    fn request(d: &Desktop) -> serde_json::Value {
        d.task.as_ref().expect("nothing was sent").request.clone()
    }

    #[test]
    fn quick_scan_sends_a_quick_scan_and_marks_it_automatic() {
        let mut d = auto_desk();
        d.dirty = true;
        d.quick_scan(&eframe::egui::Context::default());
        let r = request(&d);
        assert_eq!((r["cmd"].as_str(), r["quick"].as_bool(), r["check"].as_str()), (Some("scan"), Some(true), Some("balanced")));
        assert!(d.auto_scan);
        assert!(!d.dirty);
    }
    #[test]
    fn the_users_own_scan_reads_everything() {
        let mut d = auto_desk();
        d.auto_scan = true;
        d.scan(&eframe::egui::Context::default());
        assert!(request(&d).get("quick").is_none());
        assert!(!d.auto_scan);
    }

    fn probe_reply(d: &mut Desktop, print: &str) {
        let (mut t, _, _) = fake(serde_json::json!({"cmd":"probe","root":ROOT}));
        t.progress = serde_json::json!({"kind":"probe","print":print});
        d.probed(&eframe::egui::Context::default(), &t);
    }
    #[test]
    fn probed_starts_a_quick_scan_for_a_new_print() {
        let mut d = auto_desk();
        probe_reply(&mut d, "abc");
        assert_eq!(request(&d)["quick"], true);
        assert!(d.auto_scan);
        assert_eq!(d.probe_seen, "abc");
    }
    #[test]
    fn probed_does_not_scan_again_for_the_same_print() {
        let mut d = auto_desk();
        d.probe_seen = "abc".into();
        probe_reply(&mut d, "abc");
        assert!(d.task.is_none() && !d.dirty);
    }
    #[test]
    fn probed_does_nothing_for_an_empty_print() {
        let mut d = auto_desk();
        d.probe_seen = "abc".into();
        probe_reply(&mut d, "");
        assert!(d.task.is_none() && !d.dirty);
        assert!(d.probe_seen.is_empty());
    }
    #[test]
    fn probed_scans_again_when_a_print_comes_back_after_an_empty_one() {
        let mut d = auto_desk();
        d.probe_seen = "abc".into();
        probe_reply(&mut d, "");
        probe_reply(&mut d, "abc");
        assert_eq!(request(&d)["quick"], true);
    }
    /// Ends a scan with the error `message`, as `receive` sees it.
    fn scan_fails(d: &mut Desktop, automatic: bool, message: &str) {
        d.probe_seen = "abc".into();
        d.auto_scan = automatic;
        let (task, replies, _) = fake(serde_json::json!({"cmd":"scan"}));
        replies.send(serde_json::json!({"kind":"error","message":message})).unwrap();
        replies.send(exit()).unwrap();
        d.task = Some(task);
        d.receive(&eframe::egui::Context::default());
    }
    #[test]
    fn a_failed_automatic_scan_is_tried_again_at_the_next_check() {
        let mut d = auto_desk();
        scan_fails(&mut d, true, "The drive is full.");
        assert!(d.probe_seen.is_empty() && !d.auto_scan);
        probe_reply(&mut d, "abc");
        assert_eq!(request(&d)["quick"], true);
    }
    #[test]
    fn a_cancelled_automatic_scan_is_not_started_again() {
        let mut d = auto_desk();
        scan_fails(&mut d, true, "Cancelled. No changes were published.");
        assert_eq!(d.probe_seen, "abc");
        probe_reply(&mut d, "abc");
        assert!(d.task.is_none() && !d.dirty);
    }
    #[test]
    fn a_failed_scan_of_the_users_own_keeps_the_print() {
        let mut d = auto_desk();
        scan_fails(&mut d, false, "The drive is full.");
        assert_eq!(d.probe_seen, "abc");
    }
    #[test]
    fn probed_waits_for_the_next_idle_frame_when_a_dialog_is_open() {
        let mut d = auto_desk();
        d.dialog = "Report".into();
        probe_reply(&mut d, "abc");
        assert!(d.task.is_none());
        assert!(d.dirty);
    }
    #[test]
    fn probed_leaves_a_running_task_alone_and_marks_dirty() {
        let mut d = auto_desk();
        d.task = Some(fake(serde_json::json!({"cmd":"copy"})).0);
        probe_reply(&mut d, "abc");
        assert_eq!(request(&d)["cmd"], "copy");
        assert!(d.dirty);
    }

    #[test]
    fn watcher_change_only_notes_activity() {
        let mut d = auto_desk();
        d.probed_at = Some(Instant::now()); // no check due, so nothing consumes it
        let (events, _) = watched(&mut d);
        events.send(serde_json::json!({"kind":"changed"})).unwrap();
        d.monitor(&eframe::egui::Context::default());
        assert!(d.activity);
        assert!(!d.dirty && d.task.is_none() && d.probe.is_none());
    }
    #[test]
    fn next_probe_retries_once_after_watcher_activity() {
        let ctx = eframe::egui::Context::default();
        let mut d = auto_desk();
        d.activity = true;
        for expected in [true, false] {
            d.probe = None;
            d.probed_at = None;
            d.monitor(&ctx);
            let r = &d.probe.as_ref().expect("no probe").request;
            assert_eq!((r["cmd"].as_str(), r["retry"].as_bool()), (Some("probe"), Some(expected)));
        }
    }
    #[test]
    fn notification_backup_button_backs_up_the_ready_files() {
        let mut d = auto_desk();
        let (events, _) = watched(&mut d);
        auto_finish(&mut d, vec![found("C:\\s\\a.txt", "h1", "Documents")]);
        events.send(serde_json::json!({"kind":"backup"})).unwrap();
        d.monitor(&eframe::egui::Context::default());
        assert_eq!(request(&d)["cmd"], "copy");
        assert!(d.noted_backup && !d.backup_changes);
    }
    #[test]
    fn backup_waits_while_a_dialog_is_open() {
        let ctx = eframe::egui::Context::default();
        let mut d = auto_desk();
        auto_finish(&mut d, vec![found("C:\\s\\a.txt", "h1", "Documents")]);
        d.backup_changes = true;
        d.dialog = "Report".into();
        d.monitor(&ctx);
        assert!(d.task.is_none() && d.backup_changes);
        d.dialog.clear();
        d.monitor(&ctx);
        assert_eq!(request(&d)["cmd"], "copy");
    }
    #[test]
    fn backup_waits_while_a_task_is_running() {
        let mut d = auto_desk();
        auto_finish(&mut d, vec![found("C:\\s\\a.txt", "h1", "Documents")]);
        d.backup_changes = true;
        d.task = Some(fake(serde_json::json!({"cmd":"load"})).0);
        d.monitor(&eframe::egui::Context::default());
        assert_eq!(request(&d)["cmd"], "load");
        assert!(d.backup_changes);
    }
    #[test]
    fn notification_results_button_shows_a_hidden_window() {
        for kind in ["results", "show"] {
            let mut d = auto_desk();
            d.hidden = true;
            let (events, _) = watched(&mut d);
            events.send(serde_json::json!({ "kind": kind })).unwrap();
            d.monitor(&eframe::egui::Context::default());
            assert!(!d.hidden, "{kind}");
        }
    }

    #[test]
    fn submit_changes_copies_only_the_ready_changed_files() {
        let mut d = auto_desk();
        let old = found("C:\\s\\old.txt", "h0", "Documents");
        d.files = vec![old.clone()];
        auto_finish(&mut d, vec![
            old,
            found("C:\\s\\a.txt", "h1", "Documents"),
            found("C:\\s\\id.jpg", "h2", "Review"),
            found("C:\\s\\x.jpg", "h3", "Explicit"),
        ]);
        d.report = serde_json::json!({"kind":"copied"});
        d.submit_changes(&eframe::egui::Context::default());
        let r = request(&d);
        assert_eq!((r["cmd"].as_str(), r["destination"].as_str(), r["restricted"].as_bool()), (Some("copy"), Some(""), Some(false)));
        let placement = d.files[1].output(View::Folders, "General");
        assert_eq!(r["files"], serde_json::json!([{"path":"C:\\s\\a.txt","hash":"h1","placement":placement}]));
        assert!(d.noted_backup);
        assert!(d.report.is_null());
    }
    #[test]
    fn submit_changes_with_nothing_ready_only_says_so() {
        let mut d = auto_desk();
        auto_finish(&mut d, vec![found("C:\\s\\id.jpg", "h2", "Review")]);
        d.backup_changes = true;
        d.submit_changes(&eframe::egui::Context::default());
        assert!(d.task.is_none() && !d.noted_backup && !d.backup_changes);
        assert_eq!(d.status, "The changed files are already backed up, or wait in Review.");
    }

    #[test]
    fn automatic_scan_while_away_sends_a_ready_notification() {
        let mut d = auto_desk();
        d.hidden = true;
        let (_, sent) = watched(&mut d);
        auto_finish(&mut d, vec![found("C:\\s\\a.txt", "h1", "Documents")]);
        assert_eq!(lines(&sent), vec!["ready 1 new file. 1 ready to back up."]);
        assert!(!d.auto_scan);
        assert_eq!(d.status, "Changes scanned    \u{b7}    1 files    \u{b7}    0 on hold");
    }
    #[test]
    fn automatic_scan_with_only_held_files_sends_changes_and_no_review_notice() {
        let mut d = auto_desk();
        d.hidden = true;
        let (_, sent) = watched(&mut d);
        auto_finish(&mut d, vec![found("C:\\s\\id.jpg", "h1", "Review")]);
        assert_eq!(lines(&sent), vec!["changes 1 new file. 1 needs your attention."]);
    }
    #[test]
    fn automatic_scan_in_front_records_changes_without_a_notification() {
        let mut d = auto_desk();
        let (_, sent) = watched(&mut d);
        auto_finish(&mut d, vec![found("C:\\s\\a.txt", "h1", "Documents")]);
        assert_eq!(lines(&sent), Vec::<String>::new());
        assert_eq!(d.changes.tally(&d.files).new, 1);
    }
    #[test]
    fn automatic_scan_that_found_nothing_stays_quiet() {
        let mut d = auto_desk();
        d.hidden = true;
        let (_, sent) = watched(&mut d);
        d.files = vec![found("C:\\s\\a.txt", "h1", "Documents")];
        let same = d.files.clone();
        auto_finish(&mut d, same);
        assert_eq!(lines(&sent), Vec::<String>::new());
    }
    #[test]
    fn a_second_automatic_scan_adds_to_the_first() {
        let mut d = auto_desk();
        d.hidden = true;
        let (_, sent) = watched(&mut d);
        let a = found("C:\\s\\a.txt", "h1", "Documents");
        auto_finish(&mut d, vec![a.clone()]);
        auto_finish(&mut d, vec![a, found("C:\\s\\b.txt", "h2", "Documents")]);
        assert_eq!(lines(&sent).last().unwrap(), "ready 2 new files. 2 ready to back up.");
    }
    #[test]
    fn the_users_own_scan_records_no_changes_and_still_announces_new_holds() {
        let mut d = auto_desk();
        d.hidden = true;
        let (_, sent) = watched(&mut d);
        finish(&mut d, "scan", vec![found("C:\\s\\id.jpg", "h1", "Review")]);
        assert_eq!(lines(&sent), vec!["notify"]);
        assert_eq!(d.changes.tally(&d.files), Tally::default());
    }
    #[test]
    fn a_later_listing_forgets_changes_that_are_backed_up() {
        let mut d = auto_desk();
        auto_finish(&mut d, vec![found("C:\\s\\a.txt", "h1", "Documents")]);
        let backed_up = FileItem { verified: true, ..d.files[0].clone() };
        finish(&mut d, "load", vec![backed_up]);
        assert_eq!(d.changes.tally(&d.files), Tally::default());
    }
    #[test]
    fn a_failed_automatic_scan_is_no_longer_marked_automatic() {
        let mut d = auto_desk();
        d.auto_scan = true;
        let (task, replies, _) = fake(serde_json::json!({"cmd":"scan"}));
        d.task = Some(task);
        replies.send(serde_json::json!({"kind":"error","message":"boom"})).unwrap();
        replies.send(exit()).unwrap();
        d.receive(&eframe::egui::Context::default());
        assert!(!d.auto_scan);
    }

    /// Finishes a "copy" started from a notification (`noted`), away or not.
    fn copied(noted: bool, away: bool, replies: &[serde_json::Value]) -> Vec<String> {
        let mut d = auto_desk();
        d.hidden = away;
        d.noted_backup = noted;
        let (_, sent) = watched(&mut d);
        let (task, pipe, _) = fake(serde_json::json!({"cmd":"copy"}));
        d.task = Some(task);
        for r in replies {
            pipe.send(r.clone()).unwrap();
        }
        pipe.send(exit()).unwrap();
        d.receive(&eframe::egui::Context::default());
        assert!(!d.noted_backup);
        lines(&sent)
    }
    fn report() -> serde_json::Value {
        serde_json::json!({"kind":"copied","copied":2,"failedCount":0,"stopped":""})
    }
    #[test]
    fn backup_from_a_notification_reports_back_there() {
        assert_eq!(copied(true, true, &[report()]), vec!["say 2 files backed up."]);
    }
    #[test]
    fn stopped_backup_from_a_notification_says_so_without_details() {
        let error = serde_json::json!({"kind":"error","message":"C:\\s\\secret.jpg is locked"});
        assert_eq!(copied(true, true, &[error]), vec!["say The backup stopped. Open BitBurrow to see why."]);
    }
    #[test]
    fn backup_result_is_not_repeated_as_a_notification() {
        assert!(copied(true, false, &[report()]).is_empty(), "in front");
        assert!(copied(false, true, &[report()]).is_empty(), "not started from a notification");
    }
    #[test]
    fn restore_to_the_sources_asks_for_a_scan() {
        for (destination, dirty) in [("", true), ("D:\\out", false)] {
            let mut d = auto_desk();
            let (task, pipe, _) = fake(serde_json::json!({"cmd":"restore","destination":destination}));
            d.task = Some(task);
            pipe.send(exit()).unwrap();
            d.receive(&eframe::egui::Context::default());
            assert_eq!(d.dirty, dirty, "{destination}");
        }
    }
    #[test]
    fn reloading_the_same_burrow_keeps_the_changes_and_resets_the_rest() {
        let mut d = auto_desk();
        auto_finish(&mut d, vec![found("C:\\s\\a.txt", "h1", "Documents")]);
        d.probe_seen = "abc".into();
        (d.activity, d.backup_changes, d.noted_backup) = (true, true, true);
        d.load(&eframe::egui::Context::default());
        assert!(d.probe_seen.is_empty());
        assert!(!d.activity && !d.backup_changes && !d.noted_backup);
        assert_eq!(d.changes.tally(&[found("C:\\s\\a.txt", "h1", "Documents")]).new, 1);
    }
    #[test]
    fn loading_another_burrow_drops_the_changes() {
        let mut d = auto_desk();
        auto_finish(&mut d, vec![found("C:\\s\\a.txt", "h1", "Documents")]);
        d.profiles[0].root = "C:\\another-no-such-root".into();
        d.load(&eframe::egui::Context::default());
        assert_eq!(d.changes.tally(&[found("C:\\s\\a.txt", "h1", "Documents")]), Tally::default());
        assert_eq!(d.changes.root, "C:\\another-no-such-root");
    }

    // --- Double-click, Open File, Show file in Explorer, Copy path.
    // open_file and show_file only get files that are not there or are refused: anything else would open on screen.
    const NEITHER: &str = "Neither the original nor a backup copy can be found. Is the drive connected?";
    /// The notice over the page, or nothing.
    fn said(d: &Desktop) -> &str {
        d.notice.as_ref().map_or("", |n| n.0.as_str())
    }
    #[test]
    fn open_and_show_ignore_an_id_that_is_not_listed() {
        let mut d = auto_desk();
        d.say("before");
        d.open_file(0);
        d.show_file(0);
        d.files = vec![found("C:\\bitburrow-test-no-such-root\\a.jpg", "h", "Images")];
        d.open_file(1);
        d.show_file(1);
        assert_eq!(said(&d), "before");
    }
    #[test]
    fn open_and_show_say_when_neither_file_can_be_found() {
        let mut d = auto_desk();
        d.files = vec![
            found("C:\\bitburrow-test-no-such-root\\a.jpg", "a", "Images"),
            found("C:\\bitburrow-test-no-such-root\\b.exe", "b", "Software"),
        ];
        for id in [0, 1] {
            d.say("");
            d.open_file(id);
            assert_eq!(said(&d), NEITHER);
            d.say("");
            d.show_file(id);
            assert_eq!((said(&d), d.status.as_str()), (NEITHER, ""));
        }
    }
    #[test]
    fn open_file_does_not_open_a_folder() {
        let mut d = auto_desk();
        d.files = vec![found(&std::env::temp_dir().to_string_lossy(), "a", "Generic")];
        d.open_file(0);
        assert_eq!(said(&d), NEITHER);
    }
    #[test]
    fn open_and_show_refuse_an_explicit_file_without_naming_it() {
        let mut d = auto_desk();
        d.files = vec![found("C:\\bitburrow-test-no-such-root\\secretname.mp4", "a", "Explicit")];
        for act in [Desktop::open_file, Desktop::show_file] {
            d.say("");
            act(&mut d, 0);
            assert!(said(&d).contains("Explicit previews") && !said(&d).contains("secretname"), "{}", said(&d));
        }
        d.reveal = true;
        d.open_file(0);
        assert_eq!((said(&d), d.status.as_str()), (NEITHER, ""));
    }
    #[test]
    fn say_with_no_text_clears_the_notice() {
        let mut d = auto_desk();
        d.say("before");
        d.say("");
        assert!(d.notice.is_none());
    }
    #[test]
    fn locate_gives_an_explicit_file_only_with_previews_on() {
        let tmp = Scratch::new();
        let path = tmp.file("secretname.mp4");
        let mut d = auto_desk();
        d.files = vec![found(&path, "a", "Explicit")];
        assert_eq!(d.locate(0), None);
        d.reveal = true;
        assert_eq!(d.locate(0), Some((path.into(), false)));
    }
    #[test]
    fn locate_finds_the_backup_copy_inside_the_current_burrow() {
        let tmp = Scratch::new();
        let copy = tmp.file(".bitburrow\\Backup\\a.txt");
        let mut d = auto_desk();
        d.profiles[0].root = tmp.0.to_string_lossy().into_owned();
        let mut file = found("C:\\bitburrow-test-no-such-root\\a.txt", "a", "Documents");
        (file.target, file.verified, file.removed) = (".bitburrow\\Backup\\a.txt".into(), true, true);
        d.files = vec![file];
        assert_eq!(d.locate(0), Some((copy.into(), true)));
    }
    fn read_only(path: &str) -> bool {
        std::fs::metadata(path).unwrap().permissions().readonly()
    }
    /// A listed file with its original and its backup copy in `tmp`, which is also the burrow.
    fn with_copy(tmp: &Scratch, category: &str) -> (Desktop, String, String) {
        let original = tmp.file("source\\a.txt");
        let copy = tmp.file(".bitburrow\\Backup\\a.txt");
        let mut d = auto_desk();
        d.profiles[0].root = tmp.0.to_string_lossy().into_owned();
        let mut file = found(&original, "a", category);
        (file.target, file.verified) = (".bitburrow\\Backup\\a.txt".into(), true);
        d.files = vec![file];
        (d, original, copy)
    }
    #[test]
    fn locate_never_makes_an_original_read_only() {
        let tmp = Scratch::new();
        let (mut d, original, copy) = with_copy(&tmp, "Documents");
        assert_eq!(d.locate(0), Some((original.clone().into(), false)));
        assert!(!read_only(&original) && !read_only(&copy));
    }
    #[test]
    fn locate_makes_the_backup_copy_read_only_each_time_without_changing_it() {
        for removed in [false, true] {
            let tmp = Scratch::new();
            let (mut d, original, copy) = with_copy(&tmp, "Documents");
            d.files[0].removed = removed;
            if !removed {
                std::fs::remove_file(&original).unwrap();
            }
            let date = std::time::UNIX_EPOCH + std::time::Duration::from_secs(981_173_106);
            std::fs::File::options().write(true).open(&copy).unwrap().set_modified(date).unwrap();
            for _ in 0..2 {
                assert_eq!(d.locate(0), Some((copy.clone().into(), true)), "removed {removed}");
                assert!(read_only(&copy));
            }
            assert!(std::fs::write(&copy, b"changed").is_err());
            assert_eq!(std::fs::read(&copy).unwrap(), b"test");
            assert_eq!(std::fs::metadata(&copy).unwrap().modified().unwrap(), date);
            // A removed file's old path may hold another file by now: it stays as it is.
            assert!(!removed || !read_only(&original));
        }
    }
    #[test]
    fn a_refused_explicit_file_keeps_its_backup_copy_as_it_was() {
        let tmp = Scratch::new();
        let (mut d, original, copy) = with_copy(&tmp, "Explicit");
        std::fs::remove_file(original).unwrap();
        assert_eq!(d.locate(0), None);
        d.open_file(0); // refused: nothing opens
        d.show_file(0);
        assert!(!read_only(&copy));
        d.reveal = true;
        assert_eq!(d.locate(0), Some((copy.clone().into(), true)));
        assert!(read_only(&copy));
    }
    #[test]
    fn copy_path_changes_no_read_only_setting() {
        let tmp = Scratch::new();
        let (mut d, original, copy) = with_copy(&tmp, "Documents");
        d.selected = [0].into();
        assert_eq!(d.selected_paths(), original);
        std::fs::remove_file(&original).unwrap();
        assert_eq!(d.selected_paths(), copy);
        d.files[0].removed = true;
        assert_eq!(d.selected_paths(), copy);
        assert!(!read_only(&copy));
    }

    #[test]
    fn selected_paths_puts_each_selected_file_on_its_own_line() {
        let mut d = auto_desk();
        let mut gone = found("C:\\bitburrow-test-no-such-root\\s\\b.mp4", "b", "Explicit");
        (gone.target, gone.verified, gone.removed) = (".bitburrow\\Backup\\b.mp4".into(), true, true);
        d.files = vec![
            found("C:\\bitburrow-test-no-such-root\\s\\a.txt", "a", "Documents"),
            gone,
            found("C:\\bitburrow-test-no-such-root\\s\\not-selected.txt", "c", "Documents"),
        ];
        assert_eq!(d.selected_paths(), "");
        d.selected = [0, 1].into();
        assert_eq!(d.selected_paths(), format!("C:\\bitburrow-test-no-such-root\\s\\a.txt\r\n{ROOT}\\.bitburrow\\Backup\\b.mp4"));
    }

    #[test]
    fn a_single_selected_file_copies_the_path_that_open_file_would_use() {
        let tmp = Scratch::new();
        let copy = tmp.file(".bitburrow\\Backup\\a.txt");
        let mut d = auto_desk();
        d.profiles[0].root = tmp.0.to_string_lossy().into_owned();
        let mut file = found("C:\\bitburrow-test-no-such-root\\a.txt", "a", "Documents");
        (file.target, file.verified) = (".bitburrow\\Backup\\a.txt".into(), true); // missing, not marked removed
        d.files = vec![file];
        d.selected = [0].into();
        assert_eq!(d.selected_paths(), copy);
        std::fs::remove_file(&copy).unwrap();
        assert_eq!(d.selected_paths(), "C:\\bitburrow-test-no-such-root\\a.txt");
    }

    // --- Rows, as pointer events into a drawn page. No file listed here exists, so nothing can open.
    use eframe::egui::{Modifiers, OutputCommand, PointerButton, Pos2};
    /// Draws one frame at `time` with `events`; returns where `name` is written, and what went to the system.
    fn draw_frame(ctx: &Context, d: &mut Desktop, time: f64, events: Vec<eframe::egui::Event>, name: &str) -> (Option<Pos2>, Vec<OutputCommand>) {
        use eframe::egui::{RawInput, Rect, Shape, vec2};
        fn find(s: &Shape, name: &str) -> Option<Rect> {
            match s {
                Shape::Text(t) if t.galley.text() == name => Some(t.galley.rect.translate(t.pos.to_vec2())),
                Shape::Vec(v) => v.iter().find_map(|s| find(s, name)),
                _ => None,
            }
        }
        let input = RawInput {
            screen_rect: Some(Rect::from_min_size(Pos2::ZERO, vec2(1210., 830.))),
            time: Some(time),
            events,
            ..Default::default()
        };
        let mut out = ctx.run_ui(input, |ui| d.draw(ui));
        out.textures_delta.set.clear();
        out.textures_delta.free.clear();
        let at = out.shapes.iter().find_map(|c| find(&c.shape, name)).map(|r| r.center());
        (at, out.platform_output.commands)
    }
    fn frame(ctx: &Context, d: &mut Desktop, time: f64, events: Vec<eframe::egui::Event>, name: &str) -> Option<Pos2> {
        draw_frame(ctx, d, time, events, name).0
    }
    const ROW: &str = "C:\\bitburrow-test-no-such-root\\row-folder\\gone-row.txt";
    const FOLDER: &str = "row-folder";
    const OTHER: &str = "C:\\bitburrow-test-no-such-root\\row-folder\\other-row.txt";
    /// Collect files listing these removed files, and where the row or folder `name` is.
    fn page(paths: &[&str], busy: bool, name: &str) -> (Context, Desktop, Pos2) {
        let ctx = Context::default();
        setup(&ctx);
        let mut d = auto_desk();
        d.collect = true;
        d.filter = "General".into();
        d.files = paths
            .iter()
            .map(|p| {
                let mut file = found(p, p, "Documents");
                (file.removed, file.verified) = (true, true);
                file.root = ROOT.into();
                file
            })
            .collect();
        d.choices = choices(&d.files, &[]);
        d.reset_tree();
        d.tree.expand("", &mut d.fold, true);
        d.refresh_rows();
        if busy {
            d.task = Some(fake(serde_json::json!({"cmd":"scan"})).0);
        }
        let mut at = None;
        for pass in 0..3 {
            at = frame(&ctx, &mut d, 1. + 0.05 * pass as f64, vec![], name);
        }
        (ctx, d, at.expect("the row is drawn"))
    }
    fn row_page() -> (Context, Desktop, Pos2) {
        page(&[ROW], false, "gone-row.txt")
    }
    fn press(ctx: &Context, d: &mut Desktop, at: Pos2, time: f64, button: PointerButton, modifiers: Modifiers) -> Vec<OutputCommand> {
        use eframe::egui::Event;
        let event = |pressed| Event::PointerButton { pos: at, button, pressed, modifiers };
        (d.status, d.notice) = ("before".into(), None);
        let steps = [Event::ModifiersChanged(modifiers), Event::PointerMoved(at), event(true), event(false)];
        let out = steps.into_iter().enumerate().flat_map(|(step, e)| draw_frame(ctx, d, time + 0.02 * step as f64, vec![e], "").1).collect();
        assert_eq!(d.status, "before", "these messages stay out of the status bar");
        out
    }
    fn click(ctx: &Context, d: &mut Desktop, at: Pos2, time: f64, modifiers: Modifiers) {
        press(ctx, d, at, time, PointerButton::Primary, modifiers);
    }
    /// Right-clicks at `at`, then says where each of `names` is written in the menu.
    fn right_click<const N: usize>(ctx: &Context, d: &mut Desktop, at: Pos2, names: [&str; N]) -> [Option<Pos2>; N] {
        press(ctx, d, at, 5., PointerButton::Secondary, Modifiers::NONE);
        frame(ctx, d, 5.2, vec![], "");
        let mut pass = 0.;
        names.map(|name| {
            pass += 1.;
            frame(ctx, d, 5.2 + 0.05 * pass, vec![], name)
        })
    }
    #[test]
    fn double_clicking_a_file_row_tries_to_open_it() {
        let (ctx, mut d, at) = row_page();
        click(&ctx, &mut d, at, 5., Modifiers::NONE);
        assert!(d.selected.contains(&0), "the first click reaches the row");
        assert_eq!(said(&d), "", "a single click opens nothing");
        click(&ctx, &mut d, at, 5.1, Modifiers::NONE);
        assert_eq!(said(&d), NEITHER);
    }
    #[test]
    fn two_slow_clicks_on_a_row_are_not_a_double_click() {
        let (ctx, mut d, at) = row_page();
        ctx.options_mut(|o| o.input_options.max_double_click_delay = 0.48);
        for time in [5., 7.] {
            click(&ctx, &mut d, at, time, Modifiers::NONE);
            assert_eq!(said(&d), "");
        }
    }
    #[test]
    fn the_double_click_delay_setting_decides_how_slow_a_double_click_may_be() {
        for (delay, message) in [(0.3, ""), (0.48, NEITHER)] {
            let (ctx, mut d, at) = row_page();
            ctx.options_mut(|o| o.input_options.max_double_click_delay = delay);
            click(&ctx, &mut d, at, 5., Modifiers::NONE);
            click(&ctx, &mut d, at, 5.4, Modifiers::NONE);
            assert_eq!(said(&d), message, "{delay}");
        }
    }
    #[test]
    fn setup_takes_the_double_click_delay_from_windows() {
        let ctx = Context::default();
        setup(&ctx);
        assert_eq!(ctx.options(|o| o.input_options.max_double_click_delay), double_click_time());
    }
    #[test]
    fn double_clicking_a_row_with_ctrl_or_shift_only_selects() {
        for modifiers in [Modifiers::CTRL, Modifiers::SHIFT] {
            let (ctx, mut d, at) = row_page();
            for time in [5., 5.1] {
                click(&ctx, &mut d, at, time, modifiers);
                assert_eq!(said(&d), "", "{modifiers:?}");
            }
        }
    }
    #[test]
    fn open_and_show_in_the_menu_of_a_file_row_act_on_that_file() {
        for entry in ["Open File", "Show file in Explorer"] {
            let (ctx, mut d, at) = row_page();
            let [item] = right_click(&ctx, &mut d, at, [entry]);
            click(&ctx, &mut d, item.expect(entry), 6., Modifiers::NONE);
            assert_eq!(said(&d), NEITHER, "{entry}");
        }
    }
    #[test]
    fn copy_path_in_the_menu_puts_the_path_on_the_clipboard() {
        let (ctx, mut d, at) = row_page();
        let [item] = right_click(&ctx, &mut d, at, ["Copy path"]);
        let out = press(&ctx, &mut d, item.expect("Copy path"), 6., PointerButton::Primary, Modifiers::NONE);
        assert_eq!(out, [OutputCommand::CopyText(ROW.into())]);
        assert_eq!(said(&d), "Path copied.");
    }
    #[test]
    fn with_two_files_selected_open_and_show_are_disabled_and_both_paths_are_copied() {
        for entry in ["Open File", "Show file in Explorer", "Copy 2 paths"] {
            let (ctx, mut d, at) = page(&[ROW, OTHER], false, "gone-row.txt");
            d.selected = [0, 1].into();
            let [item] = right_click(&ctx, &mut d, at, [entry]);
            let out = press(&ctx, &mut d, item.expect(entry), 6., PointerButton::Primary, Modifiers::NONE);
            if entry == "Copy 2 paths" {
                assert_eq!(out, [OutputCommand::CopyText(format!("{ROW}\r\n{OTHER}"))]);
                assert_eq!(said(&d), "Paths copied.");
            } else {
                assert_eq!((said(&d), out.len()), ("", 0), "{entry}");
            }
        }
    }
    #[test]
    fn the_file_entries_stay_in_the_menu_while_a_task_runs() {
        for entry in ["Open File", "Show file in Explorer", "Copy path"] {
            let (ctx, mut d, at) = page(&[ROW], true, "gone-row.txt");
            let [item, busy, backup] = right_click(&ctx, &mut d, at, [entry, "Operation in progress", "Back up 1 file"]);
            assert!(busy.is_some() && backup.is_none(), "{entry}");
            click(&ctx, &mut d, item.expect(entry), 6., Modifiers::NONE);
            assert_eq!(said(&d), if entry == "Copy path" { "Path copied." } else { NEITHER }, "{entry}");
        }
    }
    #[test]
    fn a_folder_row_has_no_file_entries_in_its_menu() {
        let (ctx, mut d, at) = page(&[ROW], false, FOLDER);
        let [open, show, copy, own] = right_click(&ctx, &mut d, at, ["Open File", "Show file in Explorer", "Copy path", "Copy to"]);
        assert!(own.is_some(), "the folder menu is open");
        assert_eq!((open, show, copy), (None, None, None));
    }
    #[test]
    fn the_menu_acts_on_the_selected_file_after_a_scan_moves_another_into_its_row() {
        const NEW: &str = "C:\\bitburrow-test-no-such-root\\row-folder\\aaa-new.txt";
        for entry in ["Open File", "Show file in Explorer"] {
            let (ctx, mut d, at) = row_page();
            right_click(&ctx, &mut d, at, [entry]);
            let listed: Vec<FileItem> = [NEW, ROW]
                .map(|p| {
                    let mut file = found(p, p, "Documents");
                    (file.root, file.removed, file.verified) = (ROOT.into(), true, true);
                    file
                })
                .into();
            let (mut task, replies, _) = fake(serde_json::json!({"cmd":"scan"}));
            task.result = listed;
            replies.send(exit()).unwrap();
            d.task = Some(task);
            d.receive(&ctx);
            d.task = None; // whatever follows a scan: no engine is beside the test binary
            assert_eq!(frame(&ctx, &mut d, 5.6, vec![], "aaa-new.txt").map(|p| p.y), Some(at.y), "the new file took the row");
            assert_eq!(d.selected, [1].into(), "the selection followed the file");
            // Both files are missing; this tells them apart: the new one would be refused as Explicit.
            d.files[0].category = "Explicit".into();
            let item = frame(&ctx, &mut d, 5.7, vec![], entry).expect("the menu is still open");
            click(&ctx, &mut d, item, 6., Modifiers::NONE);
            assert_eq!(said(&d), NEITHER, "{entry}");
        }
    }

    // --- The notice over the page.
    #[test]
    fn the_notice_is_drawn_while_a_task_runs_and_outlasts_its_end() {
        let (ctx, mut d, at) = page(&[ROW], true, "gone-row.txt");
        click(&ctx, &mut d, at, 5., Modifiers::NONE);
        click(&ctx, &mut d, at, 5.1, Modifiers::NONE);
        assert!(d.task.is_some());
        assert!(frame(&ctx, &mut d, 5.3, vec![], NEITHER).is_some(), "drawn during the task");
        let (mut task, replies, _) = fake(serde_json::json!({"cmd":"scan"}));
        replies.send(exit()).unwrap();
        task.result = d.files.clone();
        d.task = Some(task);
        d.receive(&ctx);
        d.task = None;
        assert!(frame(&ctx, &mut d, 5.4, vec![], NEITHER).is_some(), "still drawn after the scan");
    }
    #[test]
    fn the_notice_sits_above_the_undo_toast() {
        let (ctx, mut d, _) = row_page();
        d.say("note");
        let low = frame(&ctx, &mut d, 2., vec![], "note").expect("drawn");
        d.undo = Some(Undo { text: "Renamed".into(), files: vec![], at: 2. });
        let high = frame(&ctx, &mut d, 2.1, vec![], "note").expect("drawn");
        assert!(high.y < low.y - 40., "{high:?} {low:?}");
    }
    /// Draws a frame with the notice said `age` seconds ago; says whether it is still drawn and how old it now is.
    fn aged(age: u64, focused: bool) -> (bool, Option<u64>) {
        let (ctx, mut d, _) = row_page();
        d.notice = Some(("note".into(), seconds_ago(age).unwrap()));
        let input = eframe::egui::RawInput {
            screen_rect: Some(eframe::egui::Rect::from_min_size(Pos2::ZERO, eframe::egui::vec2(1210., 830.))),
            time: Some(2.),
            focused,
            ..Default::default()
        };
        let mut out = ctx.run_ui(input, |ui| d.draw(ui));
        out.textures_delta.set.clear();
        out.textures_delta.free.clear();
        let drawn = out.shapes.iter().any(|c| matches!(&c.shape, eframe::egui::Shape::Text(t) if t.galley.text() == "note"));
        (drawn, d.notice.map(|n| n.1.elapsed().as_secs()))
    }
    #[test]
    fn the_notice_goes_after_8_seconds_in_front() {
        assert_eq!(aged(7, true), (true, Some(7)));
        assert_eq!(aged(8, true), (false, None));
    }
    #[test]
    fn the_notice_is_kept_and_its_time_restarts_while_the_window_is_not_in_front() {
        assert_eq!(aged(60, false), (true, Some(0)));
    }

    // --- The minute check's clock. A context that runs no frames: its time never moves, as in the tray.
    fn due(probed_at: Option<Instant>) -> bool {
        let ctx = Context::default();
        let before = ctx.input(|i| i.time);
        let mut d = auto_desk();
        d.probed_at = probed_at;
        d.monitor(&ctx);
        assert_eq!(ctx.input(|i| i.time), before);
        d.probe.is_some()
    }
    fn seconds_ago(n: u64) -> Option<Instant> {
        Some(Instant::now().checked_sub(Duration::from_secs(n)).expect("the machine has not been up that long"))
    }
    #[test]
    fn minute_check_runs_at_once_after_start() {
        assert!(due(None));
    }
    #[test]
    fn minute_check_runs_after_a_minute_while_egui_time_stands_still() {
        assert!(due(seconds_ago(60)));
        assert!(due(seconds_ago(3600)));
    }
    #[test]
    fn minute_check_waits_out_the_minute() {
        assert!(!due(Some(Instant::now())));
        assert!(!due(seconds_ago(50)));
    }
    #[test]
    fn minute_check_restarts_the_clock() {
        let ctx = Context::default();
        let mut d = auto_desk();
        d.probed_at = seconds_ago(120);
        d.monitor(&ctx);
        assert!(d.probed_at.is_some_and(|at| at.elapsed() < Duration::from_secs(5)));
        d.probe = None;
        d.monitor(&ctx);
        assert!(d.probe.is_none());
    }

    // --- `.burrowlink` status files, written and taken back by the desktop. links.rs has the file rules.
    const LINK_ID: &str = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";
    const OTHER_ID: &str = "9b1deb4d-3b7d-4bad-9bdd-2b0d7b3dcb6d";
    /// A backup location in `tmp` with the drive number `id`.
    fn link_location(tmp: &Scratch, name: &str, id: &str) -> String {
        std::fs::write(tmp.file(&format!("{name}\\.bitburrow\\drive.id")), id).unwrap();
        tmp.0.join(name).to_string_lossy().into_owned()
    }
    /// A folder in `tmp` with a link folder that scans ignore.
    fn link_source(tmp: &Scratch, name: &str) -> String {
        tmp.file(&format!("{name}\\.burrowlink\\.burrowignore"));
        tmp.0.join(name).to_string_lossy().into_owned()
    }
    fn statuses(source: &str) -> Vec<std::path::PathBuf> {
        let mut found: Vec<_> = std::fs::read_dir(std::path::Path::new(source).join(".burrowlink"))
            .unwrap()
            .map(|e| e.unwrap().path())
            .filter(|p| !p.ends_with(".burrowignore"))
            .collect();
        found.sort();
        found
    }
    fn status_of(source: &str, id: &str) -> std::path::PathBuf {
        std::path::Path::new(source).join(".burrowlink").join(format!("status-{}.json", id.replace('-', "")))
    }
    fn states(source: &str) -> serde_json::Value {
        let found = statuses(source);
        assert_eq!(found.len(), 1, "{found:?}");
        serde_json::from_str::<serde_json::Value>(&std::fs::read_to_string(&found[0]).unwrap()).unwrap()["files"].clone()
    }
    fn link_profile(root: &str, sources: &[&str]) -> Profile {
        Profile { root: root.into(), sources: sources.iter().map(|s| s.to_string()).collect(), ..Default::default() }
    }
    /// A desktop whose burrow, "burrow" in `tmp`, watches `sources`.
    fn link_desk(tmp: &Scratch, sources: &[&str]) -> Desktop {
        let mut d = auto_desk();
        d.profiles[0] = link_profile(&link_location(tmp, "burrow", LINK_ID), sources);
        d
    }
    /// Finishes a task and waits for the status files.
    fn link_finish(d: &mut Desktop, cmd: &str, result: Vec<FileItem>) {
        finish(d, cmd, result);
        d.links.finish();
    }
    #[test]
    fn every_successful_task_that_lists_files_writes_the_status_file() {
        let tmp = Scratch::new();
        let source = link_source(&tmp, "src");
        for cmd in ["load", "scan", "copy", "restore", "edit", "clean", "standalone", "untrack"] {
            let mut d = link_desk(&tmp, &[&source]);
            link_finish(&mut d, cmd, vec![found(&format!("{source}\\a.txt"), "h1", "Documents")]);
            assert_eq!(states(&source), serde_json::json!({"h1":"ready"}), "{cmd}");
            std::fs::remove_file(&statuses(&source)[0]).unwrap();
        }
    }
    #[test]
    fn an_edit_and_a_backup_refresh_the_status_file() {
        let tmp = Scratch::new();
        let source = link_source(&tmp, "src");
        let mut d = link_desk(&tmp, &[&source]);
        let file = found(&format!("{source}\\a.txt"), "h1", "Documents");
        link_finish(&mut d, "scan", vec![file.clone()]);
        assert_eq!(states(&source)["h1"], "ready");
        link_finish(&mut d, "edit", vec![FileItem { category: "Review".into(), ..file.clone() }]);
        assert_eq!(states(&source)["h1"], "attention");
        tmp.file("burrow\\.bitburrow\\Backup\\a.txt");
        link_finish(&mut d, "copy", vec![FileItem { verified: true, target: ".bitburrow\\Backup\\a.txt".into(), bytes: 4, ..file }]);
        assert_eq!(states(&source)["h1"], "backed_up");
    }
    #[test]
    fn a_task_that_ends_in_an_error_writes_no_status_file() {
        let tmp = Scratch::new();
        let source = link_source(&tmp, "src");
        for cmd in ["load", "scan", "copy", "restore", "edit", "clean", "standalone", "untrack"] {
            let mut d = link_desk(&tmp, &[&source]);
            d.files = vec![found(&format!("{source}\\a.txt"), "h1", "Documents")];
            d.links.watching(&d.profiles);
            let (task, replies, _) = fake(serde_json::json!({"cmd":cmd}));
            d.task = Some(task);
            replies.send(serde_json::json!({"kind":"error","message":"boom"})).unwrap();
            replies.send(exit()).unwrap();
            d.receive(&eframe::egui::Context::default());
            d.links.finish();
            assert!(statuses(&source).is_empty(), "{cmd}");
        }
    }
    #[test]
    fn a_task_that_lists_nothing_writes_no_status_file() {
        let tmp = Scratch::new();
        let source = link_source(&tmp, "src");
        for cmd in ["pick", "thumb", "cleancheck"] {
            let mut d = link_desk(&tmp, &[&source]);
            d.links.watching(&d.profiles);
            link_finish(&mut d, cmd, vec![]);
            assert!(statuses(&source).is_empty(), "{cmd}");
        }
    }
    #[test]
    fn a_status_file_that_cannot_be_written_does_not_change_the_scan_result() {
        let tmp = Scratch::new();
        let source = link_source(&tmp, "src");
        let mut d = link_desk(&tmp, &[&source]);
        let file = found(&format!("{source}\\a.txt"), "h1", "Documents");
        std::fs::create_dir(status_of(&source, LINK_ID)).unwrap();
        link_finish(&mut d, "scan", vec![file]);
        assert_eq!(d.status, "Scan complete    \u{b7}    1 files    \u{b7}    0 on hold    \u{b7}    0 skipped    \u{b7}    0 errors");
        assert_eq!((d.files.len(), d.files[0].verified), (1, false));
        assert_eq!(statuses(&source), vec![status_of(&source, LINK_ID)]);
    }
    #[test]
    fn the_status_goes_out_for_the_open_location() {
        let tmp = Scratch::new();
        let source = link_source(&tmp, "src");
        let mut d = link_desk(&tmp, &[&source]);
        d.profiles.push(link_profile(&link_location(&tmp, "second", OTHER_ID), &[&source]));
        d.idx = 1;
        link_finish(&mut d, "scan", vec![found(&format!("{source}\\a.txt"), "h1", "Documents")]);
        assert_eq!(statuses(&source), vec![status_of(&source, OTHER_ID)]);
    }
    /// Profiles "burrow" (sources a, b) and "second" (source a), each with its status files written.
    fn two_linked(tmp: &Scratch, a: &str, b: &str) -> Desktop {
        let mut d = link_desk(tmp, &[a, b]);
        d.profiles.push(link_profile(&link_location(tmp, "second", OTHER_ID), &[a]));
        d.links.watching(&d.profiles);
        for p in &d.profiles {
            d.links.publish(p, &[]);
        }
        d.links.finish();
        assert_eq!((statuses(a).len(), statuses(b).len()), (2, 1));
        d
    }
    #[test]
    fn removing_a_source_takes_back_only_this_burrows_status_file_there() {
        let tmp = Scratch::new();
        let (a, b) = (link_source(&tmp, "a"), link_source(&tmp, "b"));
        let mut d = two_linked(&tmp, &a, &b);
        d.value = format!("{}\\", a.to_uppercase());
        d.remove_source(&eframe::egui::Context::default());
        d.links.finish();
        assert_eq!(statuses(&a), vec![status_of(&a, OTHER_ID)]);
        assert_eq!(statuses(&b), vec![status_of(&b, LINK_ID)]);
    }
    #[test]
    fn forgetting_a_location_takes_back_its_status_files_in_every_source() {
        let tmp = Scratch::new();
        let (a, b) = (link_source(&tmp, "a"), link_source(&tmp, "b"));
        let mut d = two_linked(&tmp, &a, &b);
        d.idx = 1; // another burrow is open: nothing to reload
        d.forget_profile(&eframe::egui::Context::default(), 0);
        d.links.finish();
        assert_eq!(statuses(&a), vec![status_of(&a, OTHER_ID)]);
        assert!(statuses(&b).is_empty());
    }
    #[test]
    fn a_burrow_removed_from_the_drive_takes_back_its_status_files() {
        let tmp = Scratch::new();
        let (a, b) = (link_source(&tmp, "a"), link_source(&tmp, "b"));
        let mut d = two_linked(&tmp, &a, &b);
        d.idx = 1;
        d.retiring = Some(d.profiles[0].root.clone());
        link_finish(&mut d, "retire", vec![]);
        assert_eq!(d.profiles.len(), 1);
        assert_eq!(statuses(&a), vec![status_of(&a, OTHER_ID)]);
        assert!(statuses(&b).is_empty());
    }
    #[test]
    fn adding_a_first_source_takes_back_the_status_file_in_the_location() {
        let tmp = Scratch::new();
        let source = link_source(&tmp, "src");
        let mut d = link_desk(&tmp, &[]);
        let root = link_source(&tmp, "burrow");
        link_finish(&mut d, "scan", vec![]);
        assert_eq!(statuses(&root).len(), 1);
        d.task = None;
        d.add_source(&eframe::egui::Context::default(), source);
        d.links.finish();
        assert!(statuses(&root).is_empty());
    }
    #[test]
    fn removing_a_location_from_the_drive_lets_go_of_the_backup_first() {
        let tmp = Scratch::new();
        let source = link_source(&tmp, "src");
        let mut d = link_desk(&tmp, &[&source]);
        tmp.file("burrow\\.bitburrow\\Backup\\a");
        // Checking these takes far longer than the click below: unless it is stopped, the old file is still there.
        let files: Vec<_> = (0..20_000)
            .map(|i| FileItem { verified: true, target: ".bitburrow\\Backup\\a".into(), bytes: 4, ..found(&format!("{source}\\{i}"), &format!("{i}"), "Documents") })
            .collect();
        d.links.watching(&d.profiles);
        d.links.publish(d.profile(), &files[..1]);
        d.links.finish();
        assert_eq!(statuses(&source).len(), 1);
        d.links.publish(d.profile(), &files);
        (d.target, d.tidy) = (0, true);
        d.confirm_dialog(&eframe::egui::Context::default(), "Remove location");
        assert!(statuses(&source).is_empty());
        assert!(d.retiring.is_some());
    }
    #[test]
    fn after_a_restart_the_desktop_still_takes_back_what_it_wrote() {
        sandbox();
        let tmp = Scratch::new();
        let source = link_source(&tmp, "src");
        let root = link_location(&tmp, "burrow", LINK_ID);
        // The only test that uses the list in the settings folder: `watching` deletes what it does not know.
        let mut d = Desktop::new();
        d.profiles = vec![link_profile(&root, &[&source])];
        d.links.watching(&d.profiles);
        d.links.publish(d.profile(), &[]);
        d.links.finish();
        drop(d);
        assert_eq!(statuses(&source).len(), 1);
        let d = Desktop::new();
        d.links.watching(&[]);
        d.links.finish();
        assert!(statuses(&source).is_empty());
    }
    #[test]
    fn the_first_task_after_a_start_writes_the_status_file() {
        let tmp = Scratch::new();
        let source = link_source(&tmp, "src");
        let mut d = link_desk(&tmp, &[&source]);
        // Announcing this many takes a moment: a list sent ahead of it would be dropped as not watched.
        let many: Vec<_> = (0..20_000).map(|i| format!("{ROOT}\\{i}")).collect();
        d.profiles.push(link_profile(ROOT, &many.iter().map(String::as_str).collect::<Vec<_>>()));
        // The thread is up, so it takes what is sent at once. It has not been told what is watched.
        d.links.watching(&[]);
        d.links.finish();
        // A load that lists nothing: with files it would also start a watcher over all those folders.
        link_finish(&mut d, "load", vec![]);
        assert_eq!(statuses(&source), vec![status_of(&source, LINK_ID)]);
    }
    #[test]
    fn a_missing_source_folder_does_not_stop_removing_or_forgetting() {
        let tmp = Scratch::new();
        let gone = "C:\\bitburrow-test-no-such-root\\source";
        let mut d = link_desk(&tmp, &[gone]);
        d.value = gone.into();
        d.remove_source(&eframe::egui::Context::default());
        assert!(d.profiles[0].sources.is_empty());
        d.profiles[0].sources = vec![gone.into()];
        d.profiles.push(link_profile(ROOT, &[]));
        d.idx = 1;
        d.forget_profile(&eframe::egui::Context::default(), 0);
        d.links.finish();
        assert_eq!(d.profiles.len(), 1);
    }
}
