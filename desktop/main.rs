#![cfg_attr(not(feature = "render"), windows_subsystem = "windows")]
mod model;
#[cfg(feature = "render")]
mod render;
mod screens;
use base64::Engine as _;
use eframe::egui::*;
use model::*;
use serde_json::{Value, json};
use std::collections::{BTreeMap, BTreeSet};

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
    clean: Value,
    agree: bool,
}
impl Desktop {
    fn new() -> Self {
        Self {
            profiles: profiles(),
            filter: "General".into(),
            preview: true,
            ..Default::default()
        }
    }
    fn profile(&self) -> &Profile {
        &self.profiles[self.idx]
    }
    fn store(&self) {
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
        self.dirty = false;
        self.open_review = false;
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
        v["root"] = json!(self.profile().root);
        v["sources"] = json!(self.profile().sources);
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
    fn set_view(&mut self, v: View, filter: &str) {
        self.collect = true;
        self.builder = None;
        self.view = v;
        self.filter = filter.into();
        self.reset_tree()
    }
    fn scan(&mut self, ctx: &Context) {
        self.status.clear();
        self.dirty = false;
        self.launch(ctx, json!({"cmd":"scan"}))
    }
    fn monitor(&mut self, ctx: &Context) {
        if let Some(t) = &self.watch {
            while let Ok(event) = t.rx.try_recv() {
                match event["kind"].as_str() {
                    Some("changed") => self.dirty = true,
                    Some("review") => self.open_review = true,
                    Some("exit") => {
                        self.watch = None;
                        self.status =
                            "Monitoring stopped. Check source access and scan again.".into();
                        return;
                    }
                    _ => {}
                }
            }
        }
        if self.task.is_some() || self.builder.is_some() || !self.dialog.is_empty() {
            return;
        }
        if self.open_review {
            self.open_review = false;
            self.set_view(View::Folders, "Review");
            ctx.send_viewport_cmd(ViewportCommand::Minimized(false));
            ctx.send_viewport_cmd(ViewportCommand::Focus);
        }
        if self.dirty {
            self.scan(ctx)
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
            return;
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
        if !t.error.is_empty() {
            self.status = t.error;
            self.picked.clear();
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
                "export" => {
                    self.picked = path;
                    self.dialog = "Copy to".into()
                }
                _ => {}
            }
            return;
        }
        let prior = self.current.as_ref().map(|r| r.key.clone());
        let skipped = t.progress["skips"].as_u64().unwrap_or(0);
        let errors = t.progress["errors"].as_u64().unwrap_or(0);
        self.files = t.result;
        self.folders = t.folders;
        self.choices = choices(&self.files, &self.folders);
        let old_held = self.profile().held;
        self.profiles[self.idx].stats(&self.files);
        self.store();
        if matches!(t.cmd.as_str(), "standalone" | "scan")
            || t.cmd == "load" && !self.files.is_empty()
        {
            let request =
                json!({"cmd":"watch","root":self.profile().root,"sources":self.profile().sources});
            if self
                .watch
                .as_ref()
                .is_none_or(|watch| watch.request != request)
            {
                self.watch = Some(engine(request, ctx.clone()));
            }
            if self.profile().held > old_held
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
        self.status = match t.cmd.as_str() {
            "scan" | "standalone" => format!(
                "Scan complete    ·    {} files    ·    {} on hold    ·    {skipped} skipped    ·    {errors} errors",
                num(self.files.len()),
                self.profile().held
            ),
            "copy" => format!(
                "{} copies verified. Originals retained.",
                t.request["files"].as_array().map_or(0, |x| x.len())
            ),
            "edit" => "Changes saved to the local catalog.".into(),
            "clean" => format!(
                "{} originals deleted after verification. Copies kept in the backup folder.",
                num(self.clean["deleted"].as_u64().unwrap_or(0) as usize)
            ),
            _ => std::mem::take(&mut self.status),
        };
    }
    fn edit(&mut self, ctx: &Context, items: Vec<FileItem>, folders: Vec<String>) {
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
            self.status =
                "No ready files in this selection. Check Review or scan your sources.".into();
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
        self.launch(ctx,json!({"cmd":"copy","files":entries,"destination":self.picked,"restricted":self.view==View::Explicit}));
        self.picked.clear()
    }
    fn selection(&self) -> Vec<FileItem> {
        self.selected
            .iter()
            .map(|&i| self.files[i].clone())
            .collect()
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
            "Standalone" | "Remove Standalone" => {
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
                if action == "clear-tags" {
                    for f in &mut files {
                        f.tags.clear()
                    }
                } else if let Some(tag) = action.strip_prefix("tag:") {
                    let remove = files.iter().all(|f| f.tags.split(", ").any(|s| s == tag));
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
                    for f in &mut files {
                        f.reason = reason.into();
                        f.placement.clear();
                        f.category = match reason {
                            "ID or contract" | "Duplicate" | "Incomplete scan" => "Review",
                            "Possible explicit" => "Explicit",
                            other => other,
                        }
                        .into()
                    }
                } else if let Some(path) = action.strip_prefix("drop:") {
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
                    for f in &mut files {
                        if f.collections.iter().any(|x| x == name) {
                            f.collections.retain(|x| x != name)
                        } else {
                            f.collections.push(name.into())
                        }
                    }
                } else {
                    return;
                }
                self.edit(ctx, files, vec![])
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
    fn dialog(&mut self, ctx: &Context) {
        let title = self.dialog.clone();
        if title.is_empty() {
            return;
        }
        let mut done = false;
        if title == "Delete source files" {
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
        Window::new(title.clone()).id(Id::unique("prompt")).collapsible(false).resizable(false).anchor(Align2::CENTER_CENTER,Vec2::ZERO).default_width(430.).show(ctx,|ui|{
 ui.set_min_width(360.);
 let mut ok=true;
 let mut yes="Save";
 match title.as_str(){
 "Back up"|"Copy to"=>{
 yes="Copy and verify";
 ui.heading(format!("{} files",num(self.output.len())));
 ui.label(if self.picked.is_empty(){format!("{}  /  .bitburrow / Backup",self.profile().root)}else{self.picked.clone()});
 for &i in self.output.iter().take(4){let f=&self.files[i];ui.label(format!("{}  /  {}",f.output(self.view,&self.filter),if f.private(){"Protected file"}else{f.name()}));}
 ui.separator();ui.label("Originals stay in place. Conflicting files are never overwritten.");
 if !self.search.is_empty(){ui.label("The search only filters the display. Check the file count above.");}
 let dest=if self.picked.is_empty(){&self.profile().root}else{&self.picked};
 if self.output.iter().any(|&i|self.files[i].path.get(..2).is_some_and(|drive|dest.get(..2).is_some_and(|d|d.eq_ignore_ascii_case(drive)))){
 ui.colored_label(RED,"Same drive for some originals and copies. Drive failure could lose both.");}
 },
 "Standalone"|"Remove Standalone"=>{ui.label(&self.value);ui.label("Change the .burrowstandalone marker and rescan this folder as a unit or restore individual scanning.");yes="Apply and scan"},
 "Mark as Explicit"=>{ui.label("Remove the selection from all ordinary views and collections? Existing physical copies are not moved.");yes="Isolate"},
 "Unmark as Explicit"=>{ui.label("Return these files to Review? Their original names will become visible. Previews will remain hidden.");yes="Move to Review"},
 _=>{
 ui.label(if title=="Rename"{"Virtual alias for exported copies. The original keeps its name."}else{"Name"});
 ui.text_edit_singleline(&mut self.value);ok=valid(&self.value);
 }
 }
 ui.add_space(12.);
 ui.horizontal(|ui|{
 if ui.button("Cancel").clicked(){done=true;self.picked.clear()}
 if ui.add_enabled(ok,Button::new(RichText::new(yes).color(WHITE)).fill(TEAL)).clicked(){
 done=true;let mut files=self.selection();
 match title.as_str(){
 "Back up"|"Copy to"=>self.submit_copy(ctx),
 "Standalone"|"Remove Standalone"=>self.launch(ctx,json!({"cmd":"standalone","path":self.value,"enable":title=="Standalone"})),
 "Create subfolder"=>{if let Some(n)=&self.current{let path=format!("{}\\{}",n.key,self.value);self.fold.insert(n.key.clone(),true);self.edit(ctx,vec![],vec![path])}},
 _=>{for f in &mut files{match title.as_str(){
 "Rename"=>f.alias=if self.value==leaf(&f.path){String::new()}else{self.value.clone()},
 "New tag"=>{if !f.tags.is_empty(){f.tags.push_str(", ")}f.tags.push_str(&self.value)},
 "Mark as Explicit"=>{f.category="Explicit".into();f.reason="Explicit".into()},
 "Unmark as Explicit"=>{f.category="Review".into();f.reason="Manual review".into()},
 _=>{}
 }}self.edit(ctx,files,vec![])}
 }
 }
 });
 });
        if done {
            self.dialog.clear()
        }
    }
}
fn setup(ctx: &Context) {
    ctx.set_theme(Theme::Light);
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
            .with_min_inner_size([940., 680.]),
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
