use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::{
    collections::{BTreeMap, BTreeSet},
    io::{BufRead, BufReader, Write},
    os::windows::process::CommandExt,
    path::{Component, Path, PathBuf},
    process::{Command, Stdio},
    sync::mpsc::{Receiver, Sender, channel},
    thread,
};
#[derive(Clone, Default, Deserialize, Serialize, Debug)]
#[serde(default)]
pub struct FileItem {
    pub timeline: String,
    pub path: String,
    pub root: String,
    pub hash: String,
    pub identity: String,
    pub category: String,
    pub reason: String,
    pub tags: String,
    pub alias: String,
    pub target: String,
    pub group: String,
    pub year: String,
    pub placement: String,
    pub bytes: u64,
    pub verified: bool,
    pub manual: bool,
    /// The original is gone (deleted by the user or by source cleanup); only its backup copy remains.
    pub removed: bool,
    /// No preview until the user approves a category.
    pub withheld: bool,
    pub collections: Vec<String>,
}
pub fn leaf(s: &str) -> &str {
    Path::new(s)
        .file_name()
        .and_then(|x| x.to_str())
        .unwrap_or(s)
}
pub fn under(s: &str, root: &str) -> bool {
    s == root || s.strip_prefix(root).is_some_and(|x| x.starts_with('\\'))
}
pub fn valid(s: &str) -> bool {
    !s.is_empty()
        && s.trim() == s
        && !s.ends_with('.')
        && !s.contains(['\\', '/', ':', '?', '*', '"', '<', '>', '|'])
        && !s.starts_with(".bitburrow")
        && s.len() < 190
}
/// Normalises a new collection name ("A / B" → "A\B") or says why it can't be used.
pub fn collection_name(raw: &str, existing: &[String]) -> Result<String, String> {
    let name = raw
        .replace('/', "\\")
        .split('\\')
        .map(str::trim)
        .collect::<Vec<_>>()
        .join("\\");
    if name.is_empty() {
        return Err("Add a name to create the collection".into());
    }
    for part in name.split('\\') {
        if part.is_empty() {
            return Err("A level of the name is empty · remove the extra “/”".into());
        }
        if let Some(c) = part.chars().find(|c| ":?*\"<>|".contains(*c)) {
            let fixed = name
                .replace([':', '?', '*', '"', '<', '>', '|'], " ")
                .split_whitespace()
                .collect::<Vec<_>>()
                .join(" ");
            return Err(format!("Can't contain “{c}” · try “{fixed}”"));
        }
        let stem = part.split('.').next().unwrap_or("").trim_end().to_ascii_lowercase();
        let numbered = |p: &str| {
            stem.strip_prefix(p)
                .is_some_and(|d| d.len() == 1 && d.chars().all(|c| c.is_ascii_digit()))
        };
        if ["con", "prn", "aux", "nul"].contains(&stem.as_str()) || numbered("com") || numbered("lpt")
        {
            return Err(format!("“{part}” is a name Windows reserves"));
        }
        if part.ends_with('.') {
            return Err("Can't end with “.”".into());
        }
        if part.to_ascii_lowercase().starts_with(".bitburrow") {
            return Err("Names starting with “.bitburrow” are kept for BitBurrow itself".into());
        }
        if part.len() >= 190 {
            return Err("Too long · keep each level under 190 characters".into());
        }
    }
    let first = name.split('\\').next().unwrap_or("");
    if ["default", "content", "timeline", "explicit"].contains(&first.to_lowercase().as_str()) {
        return Err(format!("“{first}” is a built-in view · choose another name"));
    }
    if existing.iter().any(|c| c.eq_ignore_ascii_case(&name)) {
        return Err(format!("You already have a collection called “{name}”"));
    }
    Ok(name)
}
pub fn size(n: u64) -> String {
    let mut v = n as f64;
    for unit in ["B", "KB", "MB", "GB", "TB"] {
        if v < 1024.0 || unit == "TB" {
            return if unit == "B" {
                format!("{n} B")
            } else {
                format!("{v:.1} {unit}")
            };
        }
        v /= 1024.0
    }
    String::new()
}
pub fn num(n: usize) -> String {
    let s = n.to_string();
    let mut out = String::new();
    for (i, c) in s.chars().enumerate() {
        if i > 0 && (s.len() - i) % 3 == 0 {
            out.push(',')
        }
        out.push(c)
    }
    out
}
#[derive(Clone, Copy, PartialEq, Eq, Default)]
pub enum View {
    #[default]
    Folders,
    Collections,
    Explicit,
}
/// File types that Windows runs, installs or follows somewhere else instead of showing them.
const RUNS: &[&str] = &[
    "appinstaller", "application", "appref-ms", "appx", "appxbundle", "bat", "chm", "cmd", "com", "cpl", "diagcab", "dll", "exe", "gadget", "hta", "inf",
    "jar", "jnlp", "js", "jse", "lnk", "msc", "msi", "msix", "msixbundle", "msp", "msu", "pif", "ps1", "psm1", "py", "pyw", "pyz", "pyzw", "rb", "reg", "scf", "scr", "sct", "sh",
    "settingcontent-ms", "url", "vbe", "vbs", "vsto", "website", "ws", "wsf", "wsh", "xbap", "xll",
];
/// Whether opening `path` would run or install something instead of showing it.
pub fn runs(path: &Path) -> bool {
    RUNS.contains(&path.extension().and_then(|e| e.to_str()).unwrap_or_default().to_lowercase().as_str())
}
/// Marks a file as read-only, so that most programs can't save into it. Returns whether it is.
pub fn protect(path: &Path) -> bool {
    let Ok(meta) = std::fs::metadata(path) else { return false };
    let mut permissions = meta.permissions();
    if permissions.readonly() {
        return true;
    }
    permissions.set_readonly(true);
    std::fs::set_permissions(path, permissions).is_ok()
}
/// What opening `path` for an entry whose original is `source` does: whether to start its program
/// (otherwise it is only selected in Explorer), and what to tell the user.
/// `protected`: it is a backup copy that is read-only.
pub fn opening(path: &Path, source: &str, protected: bool) -> (bool, &'static str) {
    if runs(path) {
        (false, "Programs and scripts aren't started from here. The file is selected in Explorer.")
    } else if path == Path::new(source) {
        (true, "")
    } else if protected {
        (true, "This is the backup copy, opened as read-only. To change it, save it under a new name in another folder.")
    } else {
        (true, "This is the backup copy. Don't save changes in it: a changed copy can't be restored.")
    }
}
/// The longest pause between the clicks of a double-click, in seconds, as set in Windows.
pub fn double_click_time() -> f64 {
    unsafe { windows_sys::Win32::UI::Input::KeyboardAndMouse::GetDoubleClickTime() as f64 / 1000. }
}
/// Opens a file with its default program, or lets the user pick one when there is none.
pub fn open_with_windows(path: &Path) -> bool {
    use std::os::windows::ffi::OsStrExt;
    use windows_sys::Win32::UI::{Shell::ShellExecuteW, WindowsAndMessaging::SW_SHOWNORMAL};
    let file: Vec<u16> = path.as_os_str().encode_wide().chain([0]).collect();
    let run = |verb: &[u16]| unsafe {
        let verb = if verb.is_empty() { std::ptr::null() } else { verb.as_ptr() };
        ShellExecuteW(std::ptr::null_mut(), verb, file.as_ptr(), std::ptr::null(), std::ptr::null(), SW_SHOWNORMAL) as isize
    };
    match run(&[]) {
        31 => run(&"openas\0".encode_utf16().collect::<Vec<_>>()) > 32, // no program for this type
        code => code > 32,
    }
}
pub fn show_in_explorer(path: &Path) -> bool {
    Command::new("explorer").raw_arg(format!("/select,\"{}\"", path.display())).spawn().is_ok()
}
impl FileItem {
    pub fn private(&self) -> bool {
        self.category == "Explicit"
    }
    pub fn held(&self) -> bool {
        self.category == "Review"
    }
    /// Held only because the detection models are missing or can't be loaded.
    pub fn undetected(&self) -> bool {
        self.held() && self.reason.contains("Detection is off")
    }
    /// The verified backup copy, inside the backup location `burrow`. It isn't checked on disk.
    pub fn copy(&self, burrow: &str) -> Option<PathBuf> {
        let inside = Path::new(&self.target).components().all(|c| matches!(c, Component::Normal(_)));
        (self.restorable() && inside).then(|| Path::new(burrow).join(&self.target))
    }
    /// The file to open or show: the original, or its backup copy when the original can't be reached.
    pub fn location(&self, burrow: &str) -> Option<PathBuf> {
        // A removed file's old path may hold another file by now.
        let original = (!self.removed).then(|| PathBuf::from(&self.path));
        original.into_iter().chain(self.copy(burrow)).find(|p| p.is_file())
    }
    /// The path for the clipboard, without looking on the disk: a selection can hold thousands of files.
    pub fn listed_path(&self, burrow: &str) -> String {
        match self.copy(burrow) {
            Some(copy) if self.removed => copy.to_string_lossy().into_owned(),
            _ => self.path.clone(),
        }
    }
    pub fn restorable(&self) -> bool {
        self.verified && !self.target.is_empty()
    }
    pub fn name(&self) -> &str {
        if self.alias.is_empty() {
            leaf(&self.path)
        } else {
            &self.alias
        }
    }
    pub fn source_parts(&self) -> Vec<String> {
        let path = if self.group.is_empty() {
            &self.path
        } else {
            &self.group
        };
        let mut parts = vec![self.root.clone()];
        if let Ok(rel) = Path::new(path).strip_prefix(&self.root) {
            let mut sub = rel
                .iter()
                .map(|x| x.to_string_lossy().to_string())
                .collect::<Vec<_>>();
            if self.group.is_empty() {
                sub.pop();
            }
            parts.extend(sub);
        }
        parts
    }
    pub fn source_branch(&self) -> String {
        self.source_parts().join("\\")
    }
    pub fn content(&self) -> String {
        if self.placement.is_empty() {
            format!("Content\\{}", self.category)
        } else {
            self.placement.clone()
        }
    }
    pub fn timeline(&self) -> String {
        if self.timeline.is_empty() {
            format!("Timeline\\{}", self.year)
        } else {
            self.timeline.clone()
        }
    }
    pub fn virtual_path(&self, choice: &str) -> Option<Vec<String>> {
        if self.private() {
            return None;
        }
        if choice == "Default" {
            return Some(self.source_parts());
        }
        if self.held() || !self.group.is_empty() {
            return None;
        }
        [self.content(), self.timeline()]
            .iter()
            .chain(self.collections.iter())
            .find(|x| under(x, choice))
            .map(|s| s.split('\\').map(String::from).collect())
    }
    pub fn parts(&self, v: View, filter: &str) -> Option<Vec<String>> {
        match v {
            View::Explicit => self.private().then(|| {
                if self.group.is_empty() {
                    vec!["Explicit".into()]
                } else {
                    vec!["Explicit".into(), self.group.clone()]
                }
            }),
            View::Folders => (!self.private() && (filter == "General" || filter == self.category))
                .then(|| self.source_parts()),
            View::Collections => self.virtual_path(filter),
        }
    }
    pub fn output(&self, v: View, filter: &str) -> String {
        if self.private() {
            return "Explicit".into();
        }
        if v == View::Collections {
            if filter == "Default" {
                let mut p = self.source_parts();
                p[0] = p[0]
                    .trim_end_matches('\\')
                    .replace(':', "")
                    .replace('\\', "_");
                return p.join("\\");
            }
            return self.virtual_path(filter).unwrap_or_default().join("\\");
        }
        self.content()
    }
}
#[derive(Clone, Serialize, Deserialize, Default)]
#[serde(default)]
pub struct Profile {
    pub name: String,
    pub root: String,
    pub sources: Vec<String>,
    pub total: usize,
    pub copied: usize,
    pub held: usize,
    pub private: usize,
    pub bytes: u64,
    pub stored: u64,
    pub removed: usize,
}
impl Profile {
    /// The folders it watches: its sources, or the backup location itself when it has none.
    pub fn watched(&self) -> impl Iterator<Item = &str> {
        let own = self.sources.is_empty().then_some(&self.root);
        self.sources.iter().chain(own).map(String::as_str)
    }
    /// Source cleanup is offered only when every file still on disk has a verified copy.
    pub fn cleanable(&self) -> bool {
        self.total > self.removed && self.copied == self.total && self.held == 0
    }
    pub fn stats(&mut self, files: &[FileItem]) {
        self.total = files.len();
        self.copied = 0;
        self.held = 0;
        self.private = 0;
        self.bytes = 0;
        self.stored = 0;
        self.removed = 0;
        for f in files {
            self.bytes += f.bytes;
            if f.removed {
                self.removed += 1
            }
            if f.verified {
                self.copied += 1;
                self.stored += f.bytes
            } else if f.private() {
                self.private += 1
            } else if f.held() {
                self.held += 1
            }
        }
    }
}
pub fn config() -> Option<PathBuf> {
    let base = std::env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .filter(|p| p.is_absolute())
        .or_else(|| known_folder(&windows_sys::Win32::UI::Shell::FOLDERID_LocalAppData))?;
    let path = base.join("BitBurrow").join("desktop-v3.json");
    let exe = std::env::current_exe().ok()?;
    let install = exe.parent()?;
    if !path.is_absolute()
        || path
            .ancestors()
            .any(|dir| dir.as_os_str().eq_ignore_ascii_case(install.as_os_str()))
    {
        return None;
    }
    Some(path)
}
pub fn known_folder(id: &windows_sys::core::GUID) -> Option<PathBuf> {
    use windows_sys::Win32::{System::Com::CoTaskMemFree, UI::Shell::SHGetKnownFolderPath};
    let mut path = std::ptr::null_mut();
    // The shell allocates a terminated UTF-16 string that the caller must free.
    unsafe {
        let result = SHGetKnownFolderPath(id, 0, std::ptr::null_mut(), &mut path);
        if !path.is_null() {
            let value = if result >= 0 {
                let mut len = 0;
                while *path.add(len) != 0 {
                    len += 1
                }
                Some(PathBuf::from(String::from_utf16_lossy(
                    std::slice::from_raw_parts(path, len),
                )))
            } else {
                None
            };
            CoTaskMemFree(path.cast());
            return value.filter(|p| p.is_absolute());
        }
    }
    None
}
pub fn profiles() -> Vec<Profile> {
    if let Some(settings) = config()
        && let Ok(data) = std::fs::read(settings)
        && let Ok(p) = serde_json::from_slice::<Vec<Profile>>(&data)
        && !p.is_empty()
    {
        return p;
    }
    default_profiles()
}
/// The starting list when no backup location is saved, or after the last one is removed.
pub fn default_profiles() -> Vec<Profile> {
    use windows_sys::Win32::UI::Shell::{FOLDERID_Downloads, FOLDERID_Profile};
    // An empty root prompts the user to select a location. Never default to the CWD.
    let root = known_folder(&FOLDERID_Downloads)
        .or_else(|| known_folder(&FOLDERID_Profile).map(|p| p.join("Downloads")))
        .unwrap_or_default();
    vec![Profile {
        name: "Downloads".into(),
        root: root.to_string_lossy().to_string(),
        ..Default::default()
    }]
}
#[derive(Default)]
pub struct Branch {
    pub kids: BTreeMap<String, Branch>,
    pub direct: Vec<usize>,
    pub ids: Vec<usize>,
    pub bytes: u64,
    pub done: usize,
    pub standalone: bool,
}
#[derive(Clone, Default)]
pub struct Row {
    pub name: String,
    pub key: String,
    pub depth: usize,
    pub file: Option<usize>,
    pub count: usize,
    pub done: usize,
    pub bytes: u64,
    pub standalone: bool,
    pub open: bool,
}
impl Branch {
    pub fn insert(&mut self, parts: &[String], file: Option<(usize, &FileItem)>) {
        let mut node = self;
        for name in parts {
            node = node.kids.entry(name.clone()).or_default();
            if let Some((i, f)) = file {
                node.ids.push(i);
                node.done += f.verified as usize;
                node.bytes += f.bytes;
            }
        }
        if let Some((i, f)) = file {
            if f.group.is_empty() {
                node.direct.push(i)
            } else {
                node.standalone = true
            }
        }
    }
    pub fn flatten(
        &self,
        files: &[FileItem],
        out: &mut Vec<Row>,
        key: &str,
        depth: usize,
        fold: &BTreeMap<String, bool>,
        search: bool,
    ) {
        for (name, node) in &self.kids {
            let path = if key.is_empty() {
                name.clone()
            } else {
                format!("{key}\\{name}")
            };
            let open = !node.standalone
                && *fold.get(&path).unwrap_or(
                    &(search
                        || depth == 0 && self.kids.len() == 1
                        || depth > 0 && node.ids.len() <= 12),
                );
            out.push(Row {
                name: name.clone(),
                key: path.clone(),
                depth,
                count: node.ids.len(),
                bytes: node.bytes,
                done: node.done,
                open,
                standalone: node.standalone,
                file: None,
            });
            if open {
                node.flatten(files, out, &path, depth + 1, fold, search)
            }
        }
        for &i in &self.direct {
            let f = &files[i];
            out.push(Row {
                name: f.name().into(),
                key: f.path.clone(),
                file: Some(i),
                depth,
                bytes: f.bytes,
                ..Default::default()
            })
        }
    }
    pub fn get(&self, key: &str) -> Option<&Branch> {
        for (name, n) in &self.kids {
            if name == key {
                return Some(n);
            }
            if let Some(rest) = key.strip_prefix(name).and_then(|s| s.strip_prefix('\\')) {
                return n.get(rest);
            }
        }
        None
    }
    pub fn expand(&self, key: &str, fold: &mut BTreeMap<String, bool>, open: bool) {
        for (name, n) in &self.kids {
            let path = if key.is_empty() {
                name.clone()
            } else {
                format!("{key}\\{name}")
            };
            fold.insert(path.clone(), open);
            n.expand(&path, fold, open)
        }
    }
}
#[derive(Default)]
pub struct Builder {
    pub name: String,
    pub source: String,
    pub active: String,
    pub selected: BTreeMap<usize, String>,
    pub paths: Vec<(String, Vec<usize>)>,
    pub text: String,
}
impl Builder {
    pub fn browse(&mut self, files: &[FileItem], source: &str) {
        self.source = source.into();
        self.active.clear();
        let mut map: BTreeMap<String, Vec<usize>> = BTreeMap::new();
        for (i, f) in files.iter().enumerate() {
            if f.private() || f.held() || !f.group.is_empty() {
                continue;
            }
            if let Some(p) = f.virtual_path(source) {
                let mut path = String::new();
                map.entry(String::new()).or_default().push(i);
                for part in p {
                    if !path.is_empty() {
                        path.push('\\')
                    }
                    path.push_str(&part);
                    map.entry(path.clone()).or_default().push(i)
                }
            }
        }
        self.paths = map.into_iter().collect();
    }
    pub fn select(&mut self, files: &[FileItem], i: usize, add: bool) {
        if !add {
            self.selected.remove(&i);
            return;
        }
        let parts = files[i].virtual_path(&self.source).unwrap_or_default();
        let p = if self.source == "Default" {
            parts.join("\\").replace(":", "").replace("\\\\", "\\")
        } else {
            parts
                .into_iter()
                .skip(self.source.split('\\').count())
                .collect::<Vec<_>>()
                .join("\\")
        };
        self.selected
            .entry(i)
            .or_insert(p.trim_end_matches('\\').to_owned());
    }
}
pub fn choices(files: &[FileItem], folders: &[String]) -> Vec<String> {
    let mut paths = BTreeSet::new();
    for f in files
        .iter()
        .filter(|x| !x.private() && !x.held() && x.group.is_empty())
    {
        paths.insert(f.content());
        paths.insert(f.timeline());
        paths.extend(f.collections.iter().cloned())
    }
    paths.extend(folders.iter().cloned());
    let mut visible = BTreeSet::new();
    for p in paths {
        if let Some(top) = p.split('\\').next() {
            visible.insert(top.to_string());
        }
        if p.starts_with("Content\\") || p.starts_with("Timeline\\") || folders.contains(&p) {
            visible.insert(p);
        }
    }
    let mut result = vec!["Default".into()];
    result.extend(visible);
    result
}
pub struct Task {
    pub cmd: String,
    pub tx: Sender<String>,
    pub rx: Receiver<Value>,
    pub request: Value,
    pub result: Vec<FileItem>,
    pub folders: Vec<String>,
    pub error: String,
    pub paused: bool,
    pub progress: Value,
}
pub fn engine(request: Value, ctx: eframe::egui::Context) -> Task {
    let (send, rx) = channel();
    let (tx, controls) = channel::<String>();
    let cmd = request["cmd"].as_str().unwrap_or_default().to_string();
    let data = request.to_string();
    thread::spawn(move || {
        let run = || -> Result<(), String> {
            let exe = std::env::current_exe()
                .map_err(|e| e.to_string())?
                .with_file_name("BitBurrow.Engine.exe");
            let mut proc = Command::new(exe)
                .creation_flags(0x08000000)
                .stdin(Stdio::piped())
                .stdout(Stdio::piped())
                .spawn()
                .map_err(|e| format!("BitBurrow.Engine.exe: {e}"))?;
            let mut stdin = proc.stdin.take().unwrap();
            writeln!(stdin, "{data}").map_err(|e| e.to_string())?;
            thread::spawn(move || {
                for m in controls {
                    if writeln!(stdin, "{m}").is_err() {
                        break;
                    }
                }
            });
            for line in BufReader::new(proc.stdout.take().unwrap()).lines() {
                let v: Value = serde_json::from_str(&line.map_err(|e| e.to_string())?)
                    .map_err(|e| e.to_string())?;
                let paint = v["kind"] != "entry" && v["kind"] != "folder";
                if send.send(v).is_err() {
                    let _ = proc.kill();
                    let _ = proc.wait();
                    return Ok(());
                }
                if paint {
                    ctx.request_repaint()
                }
            }
            let status = proc.wait().map_err(|e| e.to_string())?;
            if !status.success() {
                return Err(format!("Engine stopped ({status})"));
            }
            Ok(())
        };
        let error = run().err();
        let _ = send.send(serde_json::json!({"kind":"exit","error":error}));
        ctx.request_repaint();
    });
    Task {
        cmd,
        tx,
        rx,
        request,
        result: vec![],
        folders: vec![],
        error: String::new(),
        paused: false,
        progress: Value::Null,
    }
}
/// Whether a backup location is set but can't be found right now, as when its drive is unplugged.
pub fn unplugged(root: &str) -> bool {
    !root.is_empty() && !Path::new(root).is_dir()
}
/// Whether a "copied" / "restored" report says something was left out.
pub fn report_failed(r: &Value) -> bool {
    r["failedCount"].as_u64().unwrap_or(0) > 0 || r["stopped"].as_str().is_some_and(|s| !s.is_empty())
}
/// One line for a "copied" / "restored" report.
pub fn report_status(r: &Value) -> String {
    let n = |k: &str| r[k].as_u64().unwrap_or(0) as usize;
    let files = |k: usize| format!("{} {}", num(k), if k == 1 { "file" } else { "files" });
    let mut s = if r["kind"] == "restored" {
        let mut s = format!("{} restored and checked", files(n("restored")));
        if n("already") > 0 {
            s += &format!("  ·  {} already in place", num(n("already")))
        }
        s
    } else {
        format!("{} copied and verified  ·  originals stay in place", files(n("copied")))
    };
    if n("failedCount") > 0 {
        s += &format!("  ·  {} failed", num(n("failedCount")))
    }
    s
}
/// Tags offered in the file menu: the defaults, then every tag already used on a
/// non-Explicit file. Explicit files never contribute, so their tags can't leak into ordinary views.
pub fn tag_choices(files: &[FileItem]) -> Vec<String> {
    let mut tags: Vec<String> = ["Favorites", "Personal", "Work", "Travel"].iter().map(|s| s.to_string()).collect();
    for f in files.iter().filter(|f| !f.private()) {
        for t in f.tags.split(", ").filter(|t| !t.is_empty()) {
            if !tags.iter().any(|x| x == t) {
                tags.push(t.to_owned())
            }
        }
    }
    tags
}
/// Bytes still to copy: files not yet verified, leaving out Explicit and held (to-review) files.
pub fn ready_bytes(files: &[FileItem]) -> u64 {
    files.iter().filter(|f| !f.verified && !f.private() && !f.held()).map(|f| f.bytes).sum()
}
/// Current profile index after removing profile `target` from a list of `len` (len >= 1).
/// Returns (new index, whether the removed profile was the current one). Removing the only
/// profile gives index 0; the caller then refills the list with `default_profiles()`.
pub fn index_after_remove(idx: usize, target: usize, len: usize) -> (usize, bool) {
    let current = target == idx;
    let idx = if target < idx { idx - 1 } else { idx };
    (idx.min(len.saturating_sub(2)), current)
}
/// Folders the engine must leave out when scanning or watching profile `idx`: every other
/// burrow's root and sources. The engine keeps only those inside this burrow's sources.
pub fn exclusions(profiles: &[Profile], idx: usize) -> Vec<String> {
    let own = profiles.get(idx).map(|p| p.root.trim_end_matches('\\').to_lowercase());
    let mut out: Vec<String> = Vec::new();
    for (i, p) in profiles.iter().enumerate() {
        if i == idx {
            continue;
        }
        for path in std::iter::once(&p.root).chain(p.sources.iter()) {
            let key = path.trim_end_matches('\\').to_lowercase();
            if key.is_empty() || Some(&key) == own.as_ref() {
                continue;
            }
            if !out.iter().any(|x| x.trim_end_matches('\\').to_lowercase() == key) {
                out.push(path.clone())
            }
        }
    }
    out
}
/// Files that automatic scans found new or edited, until the user backs them up or dismisses them.
/// Not kept after a restart: the files themselves stay listed.
#[derive(Default)]
pub struct Changes {
    /// The burrow they belong to.
    pub root: String,
    /// Lower-case paths, with whether the file is new (else edited).
    paths: BTreeMap<String, bool>,
}
/// How many of the changed files are where.
#[derive(Default, Debug, PartialEq, Eq)]
pub struct Tally {
    pub new: usize,
    pub edited: usize,
    pub ready: usize,
    pub review: usize,
    pub explicit: usize,
}
impl Changes {
    pub fn of(root: &str) -> Self {
        Self { root: root.into(), ..Default::default() }
    }
    /// Adds what a scan changed from `old` to `now`. Returns whether that was anything still to back up or sort.
    pub fn add(&mut self, old: &[FileItem], now: &[FileItem]) -> bool {
        let known: std::collections::HashMap<String, &FileItem> = old.iter().map(|f| (f.path.to_lowercase(), f)).collect();
        let here: std::collections::HashSet<String> = now.iter().map(|f| f.path.to_lowercase()).collect();
        // A renamed or moved file is the same file, not a new one.
        let left: std::collections::HashSet<(&str, &str)> = old
            .iter()
            .filter(|f| !f.identity.is_empty() && !here.contains(&f.path.to_lowercase()))
            .map(|f| (f.identity.as_str(), f.hash.as_str()))
            .collect();
        let mut any = false;
        for f in now.iter().filter(|f| pending(f)) {
            let path = f.path.to_lowercase();
            let new = match known.get(&path) {
                Some(was) if was.hash == f.hash => continue,
                Some(_) => false,
                None if left.contains(&(f.identity.as_str(), f.hash.as_str())) => continue,
                None => true,
            };
            any = true;
            self.paths.entry(path).or_insert(new);
        }
        any
    }
    /// Forgets files that are backed up or no longer listed by now.
    pub fn prune(&mut self, files: &[FileItem]) {
        let open: std::collections::HashSet<String> =
            files.iter().filter(|f| pending(f)).map(|f| f.path.to_lowercase()).collect();
        self.paths.retain(|p, _| open.contains(p))
    }
    pub fn clear(&mut self) {
        self.paths.clear()
    }
    /// The changed files an ordinary backup takes: never held, Explicit, standalone or deleted ones.
    pub fn ready<'a>(&'a self, files: &'a [FileItem]) -> impl Iterator<Item = &'a FileItem> {
        files.iter().filter(|f| pending(f) && !f.held() && !f.private() && f.group.is_empty() && self.paths.contains_key(&f.path.to_lowercase()))
    }
    pub fn tally(&self, files: &[FileItem]) -> Tally {
        let mut t = Tally { ready: self.ready(files).count(), ..Default::default() };
        for f in files {
            let Some(new) = self.paths.get(&f.path.to_lowercase()) else { continue };
            if *new { t.new += 1 } else { t.edited += 1 }
            t.review += f.held() as usize;
            t.explicit += f.private() as usize
        }
        t
    }
}
/// Not backed up yet, and there to back up.
fn pending(f: &FileItem) -> bool {
    !f.verified && !f.removed
}
impl Tally {
    /// For notifications: counts only. Anyone may see the screen, so no names and no word on Explicit files.
    pub fn text(&self) -> String {
        let mut found = Vec::new();
        if self.new > 0 {
            found.push(format!("{} new", num(self.new)))
        }
        if self.edited > 0 {
            found.push(format!("{} edited", num(self.edited)))
        }
        let mut next = Vec::new();
        if self.ready > 0 {
            next.push(format!("{} ready to back up", num(self.ready)))
        }
        let attention = self.review + self.explicit;
        if attention > 0 {
            next.push(format!("{} {} your attention", num(attention), if attention == 1 { "needs" } else { "need" }))
        }
        // "3 new files." or "2 new, 1 edited."
        let noun = match (self.new, self.edited) {
            (1, 0) | (0, 1) => " file",
            (_, 0) | (0, _) => " files",
            _ => "",
        };
        let mut text = format!("{}{noun}.", found.join(", "));
        if !next.is_empty() {
            text += &format!(" {}.", next.join(", "))
        }
        text
    }
}
/// The result of a backup started from a notification, again without names.
pub fn backup_note(r: &Value) -> String {
    let n = |k: &str| r[k].as_u64().unwrap_or(0) as usize;
    let mut text = format!("{} {} backed up.", num(n("copied")), if n("copied") == 1 { "file" } else { "files" });
    if report_failed(r) {
        text += " Some files were left out. Open BitBurrow to see why."
    }
    text
}
/// Whether `path` is `folder` itself or lies below it (case-insensitive, trailing slashes ignored).
pub fn same_or_under(path: &str, folder: &str) -> bool {
    let p = path.trim_end_matches('\\').to_lowercase();
    let f = folder.trim_end_matches('\\').to_lowercase();
    !f.is_empty() && (p == f || p.starts_with(&format!("{f}\\")))
}
/// How many frames of a video a scan checks (`Level` in Engine.cs).
#[derive(Clone, Copy, Default, PartialEq, Eq, Debug, Serialize)]
#[serde(rename_all = "lowercase")]
pub enum VideoCheck {
    Quick,
    #[default]
    Balanced,
    Thorough,
}
impl VideoCheck {
    pub const ALL: [Self; 3] = [Self::Quick, Self::Balanced, Self::Thorough];
    /// The name in the settings file and in requests to the engine.
    pub fn key(self) -> &'static str {
        match self {
            Self::Quick => "quick",
            Self::Balanced => "balanced",
            Self::Thorough => "thorough",
        }
    }
}
#[derive(Clone, Default, Serialize, Deserialize)]
#[serde(from = "Value")]
pub struct Prefs {
    /// What closing the window does: "" asks, "quit" exits, "tray" keeps running in the tray.
    pub on_close: String,
    pub video_check: VideoCheck,
}
/// Field by field, so one bad value can't take the other settings with it.
impl From<Value> for Prefs {
    fn from(v: Value) -> Self {
        let video_check = match v["video_check"].as_str() {
            Some(s) => VideoCheck::ALL.into_iter().find(|c| c.key() == s).unwrap_or_default(),
            // Up to 0.8.0: seconds between two frames. Less than the default 5 asked for more care.
            None if matches!(v["video_step"].as_u64(), Some(1..=4)) => VideoCheck::Thorough,
            None => VideoCheck::default(),
        };
        Self { on_close: v["on_close"].as_str().unwrap_or_default().into(), video_check }
    }
}
/// Frames a scan checks in a clean video of `seconds`, as `Frames` in src/FrameSearch.cs has it.
pub fn frames_checked(seconds: u32, check: VideoCheck) -> u32 {
    let full = seconds.div_ceil(5).max(1);
    let most = match check {
        VideoCheck::Quick => 12.,
        VideoCheck::Balanced => 25.,
        VideoCheck::Thorough => return full,
    };
    full.min((most * (f64::from(seconds) / 600.).powf(0.35)).ceil().max(1.) as u32)
}
fn prefs_path() -> Option<PathBuf> {
    config().map(|c| c.with_file_name("desktop-prefs.json"))
}
pub fn load_prefs() -> Prefs {
    prefs_path()
        .and_then(|p| std::fs::read(p).ok())
        .and_then(|d| serde_json::from_slice(&d).ok())
        .unwrap_or_default()
}
pub fn store_prefs(prefs: &Prefs) {
    let Some(path) = prefs_path() else { return };
    if let Some(dir) = path.parent() {
        let _ = std::fs::create_dir_all(dir);
    }
    if let Ok(data) = serde_json::to_vec_pretty(prefs) {
        let tmp = path.with_extension("tmp");
        if std::fs::write(&tmp, data).is_ok() {
            let _ = std::fs::rename(tmp, path);
        }
    }
}
/// Whether Enter confirms a dialog: safe dialogs only, never on the frame the dialog opened,
/// never when the confirm button is disabled or Cancel was pressed.
pub fn enter_confirms(danger: bool, fresh: bool, ok: bool, cancel: bool) -> bool {
    !danger && !fresh && ok && !cancel
}
#[cfg(test)]
mod tests {
    use super::*;
    fn ok(s: &str) -> String {
        collection_name(s, &[]).unwrap()
    }
    fn err(s: &str) -> String {
        collection_name(s, &[]).unwrap_err()
    }
    #[test]
    fn collection_name_accepts_plain_name() {
        assert_eq!(ok("Holiday"), "Holiday");
    }
    #[test]
    fn collection_name_trims_whitespace() {
        assert_eq!(ok("  Holiday  "), "Holiday");
    }
    #[test]
    fn collection_name_normalises_slashes_and_spaces() {
        assert_eq!(ok("A / B"), "A\\B");
        assert_eq!(ok("A \\ B / C"), "A\\B\\C");
    }
    #[test]
    fn collection_name_keeps_inner_spaces() {
        assert_eq!(ok("My  Trip"), "My  Trip");
    }
    #[test]
    fn collection_name_rejects_empty_and_blank() {
        assert!(err("").contains("Add a name"));
        assert!(err("   ").contains("empty") || err("   ").contains("Add a name"));
    }
    #[test]
    fn collection_name_rejects_empty_level() {
        assert!(err("A//B").contains("empty"));
        assert!(err("A/ /B").contains("empty"));
        assert!(err("/A").contains("empty"));
        assert!(err("A/").contains("empty"));
    }
    #[test]
    fn collection_name_rejects_each_illegal_char_with_suggestion() {
        for c in [':', '?', '*', '"', '<', '>', '|'] {
            let e = err(&format!("A{c}B"));
            assert!(e.contains(c), "{c}: {e}");
            assert!(e.contains("try “A B”"), "{c}: {e}");
        }
    }
    #[test]
    fn collection_name_suggestion_collapses_spaces_and_keeps_levels() {
        let e = err("Trip: 2020 / x");
        assert!(e.contains("try “Trip 2020\\x”"), "{e}");
    }
    #[test]
    fn collection_name_rejects_reserved_names_case_insensitive() {
        for n in ["con", "CON", "Prn", "aux", "NUL", "com1", "COM9", "lpt1", "Lpt9"] {
            assert!(err(n).contains("reserves"), "{n}");
        }
    }
    #[test]
    fn collection_name_rejects_reserved_names_with_extension() {
        assert!(err("con.txt").contains("reserves"));
        assert!(err("nul.tar.gz").contains("reserves"));
    }
    #[test]
    fn collection_name_rejects_nested_reserved_level() {
        assert!(err("Photos/con").contains("reserves"));
    }
    #[test]
    fn collection_name_allows_near_reserved_names() {
        for n in ["com10", "console", "conx", "com", "lpt", "xcon"] {
            assert_eq!(ok(n), n, "{n}");
        }
    }
    #[test]
    fn collection_name_rejects_com0_and_lpt0_as_windows_reserved() {
        for n in ["com0", "lpt0", "COM0.txt"] {
            assert!(err(n).contains("reserves"), "{n}");
        }
    }
    #[test]
    fn collection_name_rejects_level_ending_with_dot() {
        assert!(err("A.").contains("end with"));
        assert!(err("A./B").contains("end with"));
        assert!(err("A/B.").contains("end with"));
    }
    #[test]
    fn collection_name_rejects_bitburrow_prefix_any_level_any_case() {
        assert!(err(".bitburrow").contains(".bitburrow"));
        assert!(err(".BitBurrow-x").contains(".bitburrow"));
        assert!(err("A/.bitburrow").contains(".bitburrow"));
    }
    #[test]
    fn collection_name_allows_bitburrow_not_at_start() {
        assert_eq!(ok("my.bitburrow"), "my.bitburrow");
        assert_eq!(ok("bitburrow"), "bitburrow");
    }
    #[test]
    fn collection_name_length_boundary_189_ok_190_rejected() {
        let a = "a".repeat(189);
        assert_eq!(ok(&a), a);
        assert!(err(&"a".repeat(190)).contains("Too long"));
    }
    #[test]
    fn collection_name_length_is_per_level() {
        let a = "a".repeat(189);
        let n = format!("{a}/{a}");
        assert_eq!(ok(&n), format!("{a}\\{a}"));
        assert!(err(&format!("{a}/{}", "b".repeat(190))).contains("Too long"));
    }
    #[test]
    fn collection_name_length_counts_bytes_not_chars() {
        // 95 two-byte chars = 190 bytes
        assert!(err(&"é".repeat(95)).contains("Too long"));
        assert_eq!(ok(&"é".repeat(94)), "é".repeat(94));
    }
    #[test]
    fn collection_name_rejects_builtin_first_level_any_case() {
        for n in ["default", "Content", "TIMELINE", "Explicit", "default/sub"] {
            assert!(err(n).contains("built-in"), "{n}");
        }
    }
    #[test]
    fn collection_name_builtin_only_blocked_at_first_level() {
        assert_eq!(ok("Photos/Default"), "Photos\\Default");
        assert_eq!(ok("Photos/timeline"), "Photos\\timeline");
    }
    #[test]
    fn collection_name_allows_builtin_as_prefix_of_longer_name() {
        assert_eq!(ok("Defaults"), "Defaults");
        assert_eq!(ok("Explicit stuff"), "Explicit stuff");
    }
    #[test]
    fn collection_name_reserved_only_blocked_at_any_level_but_builtin_first_only() {
        // reserved names are checked per level (documented behaviour), built-ins only first
        assert!(err("A/aux").contains("reserves"));
    }
    #[test]
    fn collection_name_rejects_existing_case_insensitively() {
        let ex = vec!["Holiday".to_string(), "A\\B".to_string()];
        assert!(collection_name("holiday", &ex).unwrap_err().contains("already"));
        assert!(collection_name("a / b", &ex).unwrap_err().contains("already"));
    }
    #[test]
    fn collection_name_allows_parent_or_child_of_existing() {
        let ex = vec!["A\\B".to_string()];
        assert_eq!(collection_name("A", &ex).unwrap(), "A");
        assert_eq!(collection_name("A/B/C", &ex).unwrap(), "A\\B\\C");
    }
    #[test]
    fn collection_name_existing_error_shows_normalised_name() {
        let ex = vec!["A\\B".to_string()];
        let e = collection_name("A / B", &ex).unwrap_err();
        assert!(e.contains("“A\\B”"), "{e}");
    }
    fn file(cat: &str, tags: &str, bytes: u64, verified: bool) -> FileItem {
        FileItem { category: cat.into(), tags: tags.into(), bytes, verified, ..Default::default() }
    }
    #[test]
    fn tag_choices_starts_with_defaults_in_order() {
        assert_eq!(tag_choices(&[]), ["Favorites", "Personal", "Work", "Travel"]);
    }
    #[test]
    fn tag_choices_appends_first_seen_deduped_skipping_empty_parts() {
        let f = [file("Photos", "zeta, alpha", 0, false), file("Photos", "alpha, , beta, Work", 0, false), file("Photos", "", 0, false)];
        assert_eq!(tag_choices(&f), ["Favorites", "Personal", "Work", "Travel", "zeta", "alpha", "beta"]);
    }
    #[test]
    fn tag_choices_never_includes_explicit_file_tags() {
        let f = [file("Explicit", "secret, Work", 0, false), file("Photos", "shown", 0, false)];
        let t = tag_choices(&f);
        assert!(!t.contains(&"secret".to_string()));
        assert_eq!(t, ["Favorites", "Personal", "Work", "Travel", "shown"]);
    }
    #[test]
    fn tag_choices_includes_held_file_tags() {
        assert!(tag_choices(&[file("Review", "r", 0, false)]).contains(&"r".to_string()));
    }
    #[test]
    fn ready_bytes_sums_unverified_normal_files() {
        assert_eq!(ready_bytes(&[file("Photos", "", 10, false), file("Docs", "", 5, false)]), 15);
        assert_eq!(ready_bytes(&[]), 0);
    }
    #[test]
    fn ready_bytes_excludes_explicit() {
        assert_eq!(ready_bytes(&[file("Explicit", "", 100, false), file("Photos", "", 1, false)]), 1);
    }
    #[test]
    fn ready_bytes_excludes_held() {
        assert_eq!(ready_bytes(&[file("Review", "", 100, false), file("Photos", "", 1, false)]), 1);
    }
    #[test]
    fn ready_bytes_excludes_verified() {
        assert_eq!(ready_bytes(&[file("Photos", "", 100, true), file("Photos", "", 1, false)]), 1);
    }
    #[test]
    fn index_after_remove_before_current_shifts_down() {
        assert_eq!(index_after_remove(2, 1, 4), (1, false));
        assert_eq!(index_after_remove(1, 0, 3), (0, false));
    }
    #[test]
    fn index_after_remove_after_current_keeps_index() {
        assert_eq!(index_after_remove(1, 2, 4), (1, false));
        assert_eq!(index_after_remove(0, 1, 2), (0, false));
    }
    #[test]
    fn index_after_remove_current_in_middle_flags_and_keeps_index() {
        assert_eq!(index_after_remove(1, 1, 4), (1, true));
        assert_eq!(index_after_remove(0, 0, 3), (0, true));
    }
    #[test]
    fn index_after_remove_current_last_clamps() {
        assert_eq!(index_after_remove(3, 3, 4), (2, true));
        assert_eq!(index_after_remove(1, 1, 2), (0, true));
    }
    #[test]
    fn index_after_remove_last_before_current_never_exceeds_new_len() {
        assert_eq!(index_after_remove(3, 0, 4), (2, false));
    }
    #[test]
    fn enter_confirms_only_when_safe_not_fresh_ok_not_cancelled() {
        assert!(enter_confirms(false, false, true, false));
    }
    #[test]
    fn enter_confirms_false_for_each_single_flag_flip() {
        assert!(!enter_confirms(true, false, true, false));
        assert!(!enter_confirms(false, true, true, false));
        assert!(!enter_confirms(false, false, false, false));
        assert!(!enter_confirms(false, false, true, true));
    }

    fn prof(root: &str, sources: &[&str]) -> Profile {
        Profile { root: root.into(), sources: sources.iter().map(|s| s.to_string()).collect(), ..Default::default() }
    }
    fn fi(path: &str) -> FileItem {
        FileItem { path: path.into(), ..Default::default() }
    }
    #[test]
    fn index_after_remove_single_profile_does_not_underflow() {
        assert_eq!(index_after_remove(0, 0, 1), (0, true));
    }
    #[test]
    fn exclusions_lists_other_roots_and_sources_only() {
        let p = vec![prof("C:\\A", &["C:\\Sa"]), prof("D:\\B", &["D:\\Sb", "D:\\Sc"])];
        assert_eq!(exclusions(&p, 0), vec!["D:\\B", "D:\\Sb", "D:\\Sc"]);
        assert_eq!(exclusions(&p, 1), vec!["C:\\A", "C:\\Sa"]);
    }
    #[test]
    fn exclusions_dedupes_case_insensitively_and_ignores_slashes() {
        let p = vec![prof("C:\\A", &[]), prof("D:\\B", &["D:\\S", "d:\\s\\"]), prof("E:\\C", &["D:\\S"])];
        assert_eq!(exclusions(&p, 0), vec!["D:\\B", "D:\\S", "E:\\C"]);
    }
    #[test]
    fn exclusions_skips_empty_and_paths_equal_to_current_root() {
        let p = vec![prof("C:\\A", &[]), prof("", &["", "c:\\a\\", "D:\\S"])];
        assert_eq!(exclusions(&p, 0), vec!["D:\\S"]);
    }
    #[test]
    fn exclusions_with_out_of_range_index_or_single_profile() {
        let p = vec![prof("C:\\A", &["C:\\S"])];
        assert!(exclusions(&p, 0).is_empty());
        assert_eq!(exclusions(&p, 5), vec!["C:\\A", "C:\\S"]);
    }
    /// A file as a scan lists it: not backed up, on disk, with `identity` and `hash`.
    fn seen(path: &str, identity: &str, hash: &str) -> FileItem {
        FileItem { identity: identity.into(), hash: hash.into(), ..fi(path) }
    }
    fn added(old: &[FileItem], now: &[FileItem]) -> (bool, Changes) {
        let mut c = Changes::of("D:\\burrow");
        let any = c.add(old, now);
        (any, c)
    }
    #[test]
    fn changes_add_counts_a_new_file() {
        let now = [seen("C:\\x\\a.txt", "1", "h1")];
        let (any, c) = added(&[], &now);
        assert!(any);
        assert_eq!(c.tally(&now), Tally { new: 1, ready: 1, ..Default::default() });
    }
    #[test]
    fn changes_add_counts_a_different_hash_as_edited() {
        let now = [seen("C:\\x\\a.txt", "1", "h2")];
        let (any, c) = added(&[seen("C:\\x\\a.txt", "1", "h1")], &now);
        assert!(any);
        assert_eq!(c.tally(&now), Tally { edited: 1, ready: 1, ..Default::default() });
    }
    #[test]
    fn changes_add_ignores_an_unchanged_file_whatever_the_case_of_its_path() {
        let (any, c) = added(&[seen("C:\\x\\a.txt", "1", "h1")], &[seen("c:\\X\\A.TXT", "1", "h1")]);
        assert!(!any);
        assert_eq!(c.tally(&[seen("C:\\x\\a.txt", "1", "h1")]), Tally::default());
    }
    #[test]
    fn changes_add_never_takes_backed_up_or_removed_files() {
        let backed_up = FileItem { verified: true, ..seen("C:\\x\\a.txt", "1", "h1") };
        let deleted = FileItem { removed: true, ..seen("C:\\x\\b.txt", "2", "h2") };
        assert!(!added(&[], &[backed_up, deleted]).0);
    }
    #[test]
    fn changes_add_does_not_count_a_rename_as_new() {
        assert!(!added(&[seen("C:\\x\\a.txt", "1", "h1")], &[seen("C:\\x\\sub\\b.txt", "1", "h1")]).0);
    }
    #[test]
    fn changes_add_counts_a_copy_beside_its_original_as_new() {
        let old = [seen("C:\\x\\a.txt", "1", "h1")];
        let now = [seen("C:\\x\\a.txt", "1", "h1"), seen("C:\\x\\b.txt", "2", "h1")];
        assert_eq!(added(&old, &now).1.tally(&now).new, 1);
    }
    #[test]
    fn changes_add_counts_a_renamed_and_edited_file_as_new() {
        assert!(added(&[seen("C:\\x\\a.txt", "1", "h1")], &[seen("C:\\x\\b.txt", "1", "h2")]).0);
    }
    #[test]
    fn changes_add_does_not_match_renames_without_an_identity() {
        assert!(added(&[seen("C:\\x\\a.txt", "", "h1")], &[seen("C:\\x\\b.txt", "", "h1")]).0);
    }
    #[test]
    fn changes_add_accumulates_and_a_new_file_stays_new_when_edited_again() {
        let first = vec![seen("C:\\x\\a.txt", "1", "h1")];
        let second = vec![seen("C:\\x\\a.txt", "1", "h2"), seen("C:\\x\\b.txt", "2", "h3")];
        let (_, mut c) = added(&[], &first);
        assert!(c.add(&first, &second));
        assert_eq!(c.tally(&second), Tally { new: 2, ready: 2, ..Default::default() });
    }
    #[test]
    fn changes_add_of_nothing_keeps_earlier_changes() {
        let now = [seen("C:\\x\\a.txt", "1", "h1")];
        let (_, mut c) = added(&[], &now);
        assert!(!c.add(&now, &now));
        assert_eq!(c.tally(&now).new, 1);
    }
    #[test]
    fn changes_prune_forgets_backed_up_removed_and_unlisted_files() {
        let now = vec![seen("C:\\x\\a", "1", "1"), seen("C:\\x\\b", "2", "2"), seen("C:\\x\\c", "3", "3"), seen("C:\\x\\d", "4", "4")];
        let (_, mut c) = added(&[], &now);
        let mut later = now.clone();
        later[0].verified = true;
        later[1].removed = true;
        later.remove(2);
        c.prune(&later);
        // Listed again as before: only the file that stayed pending is still remembered.
        assert_eq!(c.tally(&now).new, 1);
        assert_eq!(c.ready(&now).map(|f| f.path.as_str()).collect::<Vec<_>>(), vec!["C:\\x\\d"]);
    }
    #[test]
    fn changes_clear_forgets_everything() {
        let now = [seen("C:\\x\\a", "1", "1")];
        let (_, mut c) = added(&[], &now);
        c.clear();
        assert_eq!(c.tally(&now), Tally::default());
        assert_eq!(c.root, "D:\\burrow");
    }
    #[test]
    fn changes_ready_leaves_out_held_explicit_and_standalone_files() {
        let now = [
            seen("C:\\x\\plain", "1", "1"),
            FileItem { category: "Review".into(), ..seen("C:\\x\\held", "2", "2") },
            FileItem { category: "Explicit".into(), ..seen("C:\\x\\private", "3", "3") },
            FileItem { group: "g".into(), ..seen("C:\\x\\standalone", "4", "4") },
        ];
        let (_, c) = added(&[], &now);
        assert_eq!(c.ready(&now).map(|f| f.path.as_str()).collect::<Vec<_>>(), vec!["C:\\x\\plain"]);
        assert_eq!(c.tally(&now), Tally { new: 4, edited: 0, ready: 1, review: 1, explicit: 1 });
    }
    #[test]
    fn changes_ready_takes_only_changed_files() {
        let old = [seen("C:\\x\\old", "1", "1")];
        let now = [seen("C:\\x\\old", "1", "1"), seen("C:\\x\\new", "2", "2")];
        let (_, c) = added(&old, &now);
        assert_eq!(c.ready(&now).map(|f| f.path.as_str()).collect::<Vec<_>>(), vec!["C:\\x\\new"]);
    }
    fn tally(new: usize, edited: usize, ready: usize, review: usize, explicit: usize) -> String {
        Tally { new, edited, ready, review, explicit }.text()
    }
    #[test]
    fn tally_text_is_singular_for_one_file() {
        assert_eq!(tally(1, 0, 1, 0, 0), "1 new file. 1 ready to back up.");
        assert_eq!(tally(0, 1, 0, 1, 0), "1 edited file. 1 needs your attention.");
    }
    #[test]
    fn tally_text_lists_new_edited_ready_and_attention() {
        assert_eq!(tally(2, 1, 2, 1, 0), "2 new, 1 edited. 2 ready to back up, 1 needs your attention.");
    }
    #[test]
    fn tally_text_names_the_noun_only_for_a_single_kind() {
        assert_eq!(tally(0, 2, 0, 0, 0), "2 edited files.");
        assert_eq!(tally(1, 1, 0, 0, 0), "1 new, 1 edited.");
    }
    #[test]
    fn tally_text_folds_explicit_into_attention_without_naming_it() {
        let text = tally(3, 0, 0, 1, 2);
        assert_eq!(text, "3 new files. 3 need your attention.");
        assert!(!text.to_lowercase().contains("explicit"));
    }
    #[test]
    fn tally_text_of_standalone_only_changes_has_no_next_step() {
        assert_eq!(tally(2, 0, 0, 0, 0), "2 new files.");
    }
    #[test]
    fn tally_text_groups_large_numbers() {
        let n = num(1234567);
        assert_eq!(tally(1234567, 0, 1234567, 0, 0), format!("{n} new files. {n} ready to back up."));
    }
    #[test]
    fn backup_note_counts_copied_files() {
        for (copied, text) in [(0, "0 files backed up."), (1, "1 file backed up."), (2, "2 files backed up.")] {
            assert_eq!(backup_note(&serde_json::json!({"copied":copied,"failedCount":0,"stopped":""})), text);
        }
        assert_eq!(backup_note(&Value::Null), "0 files backed up.");
    }
    #[test]
    fn backup_note_says_when_files_were_left_out_without_naming_them() {
        for r in [
            serde_json::json!({"copied":1,"failedCount":2,"stopped":"","failed":[{"path":"C:\\secret.jpg"}]}),
            serde_json::json!({"copied":1,"failedCount":0,"stopped":"The drive is full."}),
        ] {
            assert_eq!(backup_note(&r), "1 file backed up. Some files were left out. Open BitBurrow to see why.");
        }
    }
    #[test]
    fn same_or_under_matches_folder_itself_and_descendants() {
        assert!(same_or_under("C:\\Photos", "C:\\Photos"));
        assert!(same_or_under("C:\\Photos\\2020\\a.jpg", "C:\\Photos"));
        assert!(same_or_under("c:\\PHOTOS\\a.jpg", "C:\\photos"));
    }
    #[test]
    fn same_or_under_ignores_trailing_slashes() {
        assert!(same_or_under("C:\\Photos\\", "C:\\Photos"));
        assert!(same_or_under("C:\\Photos", "C:\\Photos\\"));
        assert!(same_or_under("C:\\Photos\\a.jpg", "C:\\Photos\\"));
    }
    #[test]
    fn same_or_under_rejects_sibling_prefix_and_parent() {
        assert!(!same_or_under("C:\\Photos2\\a.jpg", "C:\\Photos"));
        assert!(!same_or_under("C:\\Photos2", "C:\\Photos"));
        assert!(!same_or_under("C:\\", "C:\\Photos"));
    }
    #[test]
    fn same_or_under_empty_folder_is_false() {
        assert!(!same_or_under("C:\\Photos", ""));
        assert!(!same_or_under("", ""));
        assert!(!same_or_under("C:\\Photos", "\\"));
    }
    #[test]
    fn prefs_default_on_close_is_empty_and_missing_field_deserializes() {
        assert_eq!(Prefs::default().on_close, "");
        let p: Prefs = serde_json::from_str("{}").unwrap();
        assert_eq!(p.on_close, "");
    }
    #[test]
    fn prefs_round_trip_keeps_on_close() {
        let p = Prefs { on_close: "tray".into(), ..Default::default() };
        let q: Prefs = serde_json::from_str(&serde_json::to_string(&p).unwrap()).unwrap();
        assert_eq!(q.on_close, "tray");
    }
    fn prefs(json: &str) -> Prefs {
        serde_json::from_str(json).unwrap_or_else(|e| panic!("{json}: {e}"))
    }
    #[test]
    fn prefs_video_check_defaults_to_balanced() {
        assert_eq!(Prefs::default().video_check, VideoCheck::Balanced);
        assert_eq!(prefs("{}").video_check, VideoCheck::Balanced);
        assert_eq!(prefs(r#"{"on_close":"quit"}"#).video_check, VideoCheck::Balanced);
    }
    #[test]
    fn prefs_round_trip_keeps_every_video_check_in_lower_case() {
        for (check, name) in VideoCheck::ALL.into_iter().zip(["quick", "balanced", "thorough"]) {
            assert_eq!(check.key(), name);
            let json = serde_json::to_string(&Prefs { on_close: "tray".into(), video_check: check }).unwrap();
            assert!(json.contains(&format!(r#""video_check":"{name}""#)), "{json}");
            assert!(!json.contains("video_step"), "{json}");
            let q = prefs(&json);
            assert_eq!((q.video_check, q.on_close.as_str()), (check, "tray"));
        }
    }
    #[test]
    fn prefs_old_step_below_five_becomes_thorough() {
        for step in 1..=4 {
            assert_eq!(prefs(&format!(r#"{{"video_step":{step}}}"#)).video_check, VideoCheck::Thorough, "{step}");
        }
    }
    #[test]
    fn prefs_other_or_bad_old_step_becomes_balanced_and_keeps_on_close() {
        for bad in ["0", "5", "30", "-1", "2.5", "\"2\"", "null", "18446744073709551616", "true", "[]", "{}"] {
            let p = prefs(&format!(r#"{{"on_close":"tray","video_step":{bad}}}"#));
            assert_eq!((p.video_check, p.on_close.as_str()), (VideoCheck::Balanced, "tray"), "{bad}");
        }
    }
    #[test]
    fn prefs_chosen_video_check_wins_over_an_old_step() {
        assert_eq!(prefs(r#"{"video_check":"quick","video_step":1}"#).video_check, VideoCheck::Quick);
        assert_eq!(prefs(r#"{"video_check":"sometimes","video_step":1}"#).video_check, VideoCheck::Balanced);
    }
    #[test]
    fn prefs_bad_video_check_becomes_balanced_and_keeps_on_close() {
        for bad in ["\"QUICK\"", "\"\"", "3", "null", "true", "[]", "{}"] {
            let p = prefs(&format!(r#"{{"on_close":"tray","video_check":{bad}}}"#));
            assert_eq!((p.video_check, p.on_close.as_str()), (VideoCheck::Balanced, "tray"), "{bad}");
        }
    }
    #[test]
    fn prefs_bad_on_close_keeps_video_check() {
        for bad in ["3", "null", "true", "[]", "{}"] {
            let p = prefs(&format!(r#"{{"on_close":{bad},"video_check":"thorough"}}"#));
            assert_eq!((p.on_close.as_str(), p.video_check), ("", VideoCheck::Thorough), "{bad}");
        }
    }
    #[test]
    fn prefs_of_valid_json_that_is_no_object_are_the_defaults() {
        for json in ["[]", "5", "null", "\"tray\""] {
            let p = prefs(json);
            assert_eq!((p.on_close.as_str(), p.video_check), ("", VideoCheck::Balanced), "{json}");
        }
    }
    /// The same table is in tests/Tests.cs for `FrameSearch.Frames`; the two have to agree.
    #[test]
    fn frames_checked_matches_the_engine() {
        for (seconds, quick, balanced, thorough) in [
            (0, 1, 1, 1),
            (1, 1, 1, 1),
            (5, 1, 1, 1),
            (6, 2, 2, 2),
            (60, 6, 12, 12),
            (600, 12, 25, 120),
            (1800, 18, 37, 360),
            (3600, 23, 47, 720),
            (7200, 29, 60, 1440),
            (86400, 69, 143, 17280),
        ] {
            let got = VideoCheck::ALL.map(|c| frames_checked(seconds, c));
            assert_eq!(got, [quick, balanced, thorough], "{seconds}s");
        }
    }
    #[test]
    fn frames_checked_survives_huge_values() {
        assert_eq!(frames_checked(u32::MAX, VideoCheck::Thorough), 858_993_459);
        assert!(frames_checked(u32::MAX, VideoCheck::Quick) < frames_checked(u32::MAX, VideoCheck::Balanced));
        assert!(frames_checked(u32::MAX, VideoCheck::Balanced) < frames_checked(u32::MAX, VideoCheck::Thorough));
    }
    fn backed(verified: bool, target: &str) -> FileItem {
        FileItem { verified, target: target.into(), ..Default::default() }
    }
    #[test]
    fn restorable_needs_a_verified_copy_with_a_target() {
        assert!(backed(true, ".bitburrow\\Backup\\a.txt").restorable());
    }
    #[test]
    fn restorable_rejects_unverified_file_with_target() {
        assert!(!backed(false, ".bitburrow\\Backup\\a.txt").restorable());
    }
    #[test]
    fn restorable_rejects_verified_file_without_target() {
        assert!(!backed(true, "").restorable());
    }
    #[test]
    fn unplugged_is_false_for_blank_root() {
        assert!(!unplugged(""));
    }
    #[test]
    fn unplugged_is_false_for_an_existing_folder() {
        assert!(!unplugged(env!("CARGO_MANIFEST_DIR")));
    }
    #[test]
    fn unplugged_is_true_for_a_missing_folder() {
        let gone = Path::new(env!("CARGO_MANIFEST_DIR")).join("no-such-folder-for-unplugged-test");
        assert!(unplugged(&gone.to_string_lossy()));
    }
    #[test]
    fn unplugged_is_true_when_the_root_is_a_file() {
        let file = Path::new(env!("CARGO_MANIFEST_DIR")).join("Cargo.toml");
        assert!(unplugged(&file.to_string_lossy()));
    }
    #[test]
    fn report_failed_is_false_for_a_clean_report() {
        assert!(!report_failed(&serde_json::json!({"copied":3,"failedCount":0,"stopped":""})));
    }
    #[test]
    fn report_failed_is_false_when_fields_are_missing() {
        assert!(!report_failed(&serde_json::json!({})));
    }
    #[test]
    fn report_failed_is_true_for_a_failed_file() {
        assert!(report_failed(&serde_json::json!({"failedCount":1,"stopped":""})));
    }
    #[test]
    fn report_failed_is_true_for_a_stopped_run_without_failures() {
        assert!(report_failed(&serde_json::json!({"failedCount":0,"stopped":"The drive is full."})));
    }
    #[test]
    fn report_status_copied_keeps_originals_message() {
        let r = serde_json::json!({"kind":"copied","copied":2,"failedCount":0,"stopped":""});
        assert_eq!(report_status(&r), "2 files copied and verified  \u{b7}  originals stay in place");
    }
    #[test]
    fn report_status_uses_singular_for_one_file() {
        let r = serde_json::json!({"kind":"copied","copied":1});
        assert_eq!(report_status(&r), "1 file copied and verified  \u{b7}  originals stay in place");
    }
    #[test]
    fn report_status_copied_appends_failed_count_with_separators() {
        let r = serde_json::json!({"kind":"copied","copied":12000,"failedCount":1500});
        assert_eq!(report_status(&r), "12,000 files copied and verified  \u{b7}  originals stay in place  \u{b7}  1,500 failed");
    }
    #[test]
    fn report_status_restored_omits_zero_already_and_failed() {
        let r = serde_json::json!({"kind":"restored","restored":0,"already":0,"failedCount":0});
        assert_eq!(report_status(&r), "0 files restored and checked");
    }
    #[test]
    fn report_status_restored_lists_already_and_failed() {
        let r = serde_json::json!({"kind":"restored","restored":2,"already":3,"failedCount":1});
        assert_eq!(report_status(&r), "2 files restored and checked  \u{b7}  3 already in place  \u{b7}  1 failed");
    }
    fn reasoned(category: &str, reason: &str) -> FileItem {
        FileItem { category: category.into(), reason: reason.into(), ..Default::default() }
    }
    #[test]
    fn undetected_is_true_for_a_file_held_because_detection_is_off() {
        for reason in [
            "Scan incomplete \u{2022} Detection is off: model files missing",
            "Scan incomplete \u{2022} Detection is off: the models can't be loaded (0x80070020)",
            "Scan incomplete \u{2022} Detection is off: model files missing \u{2022} Possible ID or contract",
        ] {
            assert!(reasoned("Review", reason).undetected(), "{reason}");
        }
    }
    #[test]
    fn undetected_is_false_for_files_held_for_other_reasons() {
        for reason in ["", "Possible ID or contract", "Scan incomplete \u{2022} No video duration.", "Exact duplicate"] {
            assert!(!reasoned("Review", reason).undetected(), "{reason}");
        }
    }
    #[test]
    fn undetected_is_false_once_the_file_is_no_longer_held() {
        for category in ["Images", "Videos", "Explicit", ""] {
            let f = reasoned(category, "Scan incomplete \u{2022} Detection is off: model files missing");
            assert!(!f.undetected(), "{category}");
        }
    }

    // --- Which file a double-click, Open File, Show file in Explorer and Copy path mean.
    fn clicked(path: &str, category: &str) -> FileItem {
        FileItem { path: path.into(), category: category.into(), ..Default::default() }
    }
    #[test]
    fn ordinary_files_do_not_run() {
        for path in ["C:\\a\\photo.jpg", "C:\\a\\clip.MP4", "C:\\a\\letter.pdf", "C:\\a\\notes", "C:\\a\\setup.exe.txt", "C:\\a.exe\\notes"] {
            assert!(!runs(Path::new(path)), "{path}");
        }
    }
    #[test]
    fn programs_and_scripts_run_in_any_letter_case() {
        for ext in ["exe", "msi", "bat", "cmd", "ps1", "lnk", "js", "py", "vbs", "jar", "reg", "scr", "url", "msix", "settingcontent-ms",
            "diagcab", "jnlp", "msu", "pyz", "pyzw", "sct", "vsto", "website", "xbap", "xll"] {
            for ext in [ext.to_string(), ext.to_uppercase()] {
                assert!(runs(Path::new(&format!("C:\\a\\x.{ext}"))), "{ext}");
            }
        }
    }
    #[test]
    fn opening_starts_an_original_without_a_note() {
        for protected in [false, true] {
            assert_eq!(opening(Path::new("C:\\a\\photo.jpg"), "C:\\a\\photo.jpg", protected), (true, ""));
        }
    }
    #[test]
    fn opening_a_read_only_backup_copy_says_to_save_elsewhere() {
        let (start, note) = opening(Path::new("E:\\.bitburrow\\Backup\\photo.jpg"), "C:\\a\\photo.jpg", true);
        assert!(start && note.contains("backup copy") && note.contains("read-only") && note.contains("new name in another folder"), "{note}");
    }
    #[test]
    fn opening_a_backup_copy_that_is_not_read_only_warns_not_to_save_in_it() {
        let (start, note) = opening(Path::new("E:\\.bitburrow\\Backup\\photo.jpg"), "C:\\a\\photo.jpg", false);
        assert!(start && note.contains("Don't save") && note.contains("can't be restored") && !note.contains("read-only"), "{note}");
    }
    #[test]
    fn opening_never_starts_a_program_or_script_original_or_copy() {
        for (path, source) in [
            ("C:\\a\\tool.exe", "C:\\a\\tool.exe"),
            ("C:\\a\\Run.Ps1", "C:\\a\\Run.Ps1"),
            ("E:\\.bitburrow\\Backup\\Tool.ExE", "C:\\a\\tool.exe"), // the copy of a removed program
        ] {
            for protected in [false, true] {
                let (start, note) = opening(Path::new(path), source, protected);
                assert!(!start && note.starts_with("Programs and scripts"), "{path} {protected}: {note}");
            }
        }
    }
    #[test]
    fn protect_makes_a_file_read_only_and_leaves_its_bytes_and_date() {
        let tmp = Scratch::new();
        let path = PathBuf::from(tmp.file("a.txt"));
        let date = std::time::UNIX_EPOCH + std::time::Duration::from_secs(981_173_106);
        std::fs::File::options().write(true).open(&path).unwrap().set_modified(date).unwrap();
        assert!(protect(&path));
        assert!(std::fs::metadata(&path).unwrap().permissions().readonly());
        assert!(std::fs::write(&path, b"changed").is_err());
        assert!(std::fs::File::options().append(true).open(&path).is_err());
        assert_eq!(std::fs::read(&path).unwrap(), b"test");
        assert_eq!(std::fs::metadata(&path).unwrap().modified().unwrap(), date);
        assert!(protect(&path), "already read-only");
        assert!(std::fs::metadata(&path).unwrap().permissions().readonly());
    }
    #[test]
    fn protect_is_false_for_a_missing_file_and_creates_nothing() {
        let tmp = Scratch::new();
        let path = tmp.0.join("gone.txt");
        assert!(!protect(&path));
        assert!(!path.exists());
    }
    #[test]
    fn scratch_removes_a_folder_that_holds_read_only_files() {
        let tmp = Scratch::new();
        let dir = tmp.0.clone();
        assert!(protect(Path::new(&tmp.file("deep\\er\\a.txt"))));
        drop(tmp);
        assert!(!dir.exists());
    }
    #[test]
    fn double_click_time_is_in_seconds_within_what_windows_allows() {
        let t = double_click_time();
        assert!(t > 0. && t <= 5., "{t}");
    }

    /// An original and a burrow holding its backup copy, in a temp folder.
    fn backed_up(removed: bool) -> (Scratch, String, FileItem) {
        let tmp = Scratch::new();
        let original = tmp.file("source\\a.txt");
        tmp.file("burrow\\.bitburrow\\Backup\\a.txt");
        let burrow = tmp.0.join("burrow").to_string_lossy().into_owned();
        let file = FileItem { path: original, target: ".bitburrow\\Backup\\a.txt".into(), verified: true, removed, ..Default::default() };
        (tmp, burrow, file)
    }
    fn copy_of(burrow: &str) -> PathBuf {
        Path::new(burrow).join(".bitburrow\\Backup\\a.txt")
    }
    #[test]
    fn location_is_the_original_while_it_is_there() {
        let (_tmp, burrow, mut file) = backed_up(false);
        file.category = "Review".into();
        assert_eq!(file.location(&burrow), Some(PathBuf::from(&file.path)));
    }
    #[test]
    fn location_is_the_backup_copy_when_the_original_was_removed() {
        let (_tmp, burrow, file) = backed_up(true);
        std::fs::remove_file(&file.path).unwrap();
        assert_eq!(file.location(&burrow), Some(copy_of(&burrow)));
    }
    #[test]
    fn location_ignores_another_file_at_a_removed_files_old_path() {
        let (_tmp, burrow, file) = backed_up(true);
        assert!(Path::new(&file.path).is_file());
        assert_eq!(file.location(&burrow), Some(copy_of(&burrow)));
    }
    #[test]
    fn location_is_the_backup_copy_when_the_original_is_missing_but_not_marked_removed() {
        let (_tmp, burrow, file) = backed_up(false);
        std::fs::remove_file(&file.path).unwrap();
        assert_eq!(file.location(&burrow), Some(copy_of(&burrow)));
    }
    #[test]
    fn location_is_the_backup_copy_when_a_folder_took_the_originals_place() {
        let (_tmp, burrow, file) = backed_up(false);
        std::fs::remove_file(&file.path).unwrap();
        std::fs::create_dir(&file.path).unwrap();
        assert_eq!(file.location(&burrow), Some(copy_of(&burrow)));
    }
    #[test]
    fn location_is_none_when_neither_file_is_there() {
        let (_tmp, burrow, file) = backed_up(false);
        std::fs::remove_file(&file.path).unwrap();
        std::fs::remove_file(copy_of(&burrow)).unwrap();
        assert_eq!(file.location(&burrow), None);
    }
    #[test]
    fn location_does_not_use_an_unverified_copy() {
        let (_tmp, burrow, mut file) = backed_up(true);
        file.verified = false;
        assert_eq!(file.location(&burrow), None);
        assert_eq!(file.listed_path(&burrow), file.path);
    }
    #[test]
    fn a_target_that_leaves_the_burrow_is_never_used() {
        let (tmp, burrow, mut file) = backed_up(true);
        let outside = tmp.file("outside.txt");
        let rooted = outside[2..].to_string(); // without "C:"
        for target in ["..\\outside.txt", ".bitburrow\\..\\..\\outside.txt", outside.as_str(), rooted.as_str(), "C:outside.txt", ""] {
            file.target = target.into();
            assert_eq!(file.location(&burrow), None, "{target}");
            assert_eq!(file.listed_path(&burrow), file.path, "{target}");
        }
    }
    #[test]
    fn listed_path_is_the_copy_only_for_a_removed_file_and_does_not_look_on_disk() {
        let mut file = clicked("C:\\bitburrow-test-no-such-root\\s\\a.txt", "Documents");
        (file.target, file.verified) = (".bitburrow\\Backup\\a.txt".into(), true);
        let burrow = "C:\\bitburrow-test-no-such-root\\b";
        assert_eq!(file.listed_path(burrow), file.path);
        file.removed = true;
        assert_eq!(file.listed_path(burrow), "C:\\bitburrow-test-no-such-root\\b\\.bitburrow\\Backup\\a.txt");
    }
    #[test]
    fn watched_is_the_sources_or_the_location_itself() {
        assert_eq!(prof("D:\\b", &[]).watched().collect::<Vec<_>>(), ["D:\\b"]);
        assert_eq!(prof("D:\\b", &["C:\\a", "C:\\c"]).watched().collect::<Vec<_>>(), ["C:\\a", "C:\\c"]);
    }
}

/// A temp folder of its own for one test, removed when dropped.
#[cfg(test)]
pub(crate) struct Scratch(pub PathBuf);
#[cfg(test)]
impl Scratch {
    pub fn new() -> Self {
        static NEXT: std::sync::atomic::AtomicUsize = std::sync::atomic::AtomicUsize::new(0);
        let n = NEXT.fetch_add(1, std::sync::atomic::Ordering::Relaxed);
        let dir = std::env::temp_dir().join(format!("bitburrow-test-files-{}-{n}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        Scratch(dir)
    }
    /// Writes a file at `relative` and returns its full path.
    pub fn file(&self, relative: &str) -> String {
        let path = self.0.join(relative);
        std::fs::create_dir_all(path.parent().unwrap()).unwrap();
        std::fs::write(&path, b"test").unwrap();
        path.to_string_lossy().into_owned()
    }
}
#[cfg(test)]
impl Drop for Scratch {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.0);
    }
}
