use serde::{Deserialize, Serialize};
use serde_json::Value;
use std::{
    collections::{BTreeMap, BTreeSet},
    io::{BufRead, BufReader, Write},
    os::windows::process::CommandExt,
    path::{Path, PathBuf},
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
    /// The original was deleted by source cleanup; only its verified copy remains.
    pub removed: bool,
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
impl FileItem {
    pub fn private(&self) -> bool {
        self.category == "Explicit"
    }
    pub fn held(&self) -> bool {
        self.category == "Review"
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
    use windows_sys::Win32::UI::Shell::{FOLDERID_Downloads, FOLDERID_Profile};
    if let Some(settings) = config()
        && let Ok(data) = std::fs::read(settings)
        && let Ok(p) = serde_json::from_slice::<Vec<Profile>>(&data)
        && !p.is_empty()
    {
        return p;
    }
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
