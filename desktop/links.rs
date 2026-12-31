//! Status files for other apps: a source with a `.burrowlink` folder gets the backup state of its files.
//! Format and rules: .agentic/integrations.md. All of it is a courtesy: a failure never affects a scan or backup.
use super::model::{FileItem, Profile, same_or_under};
use serde::{Deserialize, Serialize};
use std::{
    cell::OnceCell,
    collections::BTreeMap,
    fs,
    io::Write,
    os::windows::fs::{MetadataExt, OpenOptionsExt},
    path::{Path, PathBuf},
    sync::{
        Arc,
        atomic::{AtomicBool, Ordering::Relaxed},
        mpsc::{Receiver, Sender, channel},
    },
    thread,
    time::{Duration, SystemTime, UNIX_EPOCH},
};

/// Hands the work to one background thread, which keeps it in order: the backup drive may be slow or asleep.
#[derive(Default)]
pub struct Links {
    /// Where the written status files are remembered, so they can be taken back later. None: only in memory.
    record: Option<PathBuf>,
    worker: OnceCell<Sender<Job>>,
    /// Makes the thread give up on the copies it is checking.
    stop: Arc<AtomicBool>,
}
enum Job {
    /// Every location with the folders it watches now, as (source, location).
    Watching(Vec<(String, String)>),
    Publish(Report),
    Done(Sender<()>),
}
/// The files of one location, for each of its sources that has a link folder.
struct Report {
    root: String,
    sources: Vec<(String, Vec<Linked>)>,
}
struct Linked {
    hash: String,
    here: bool,
    ready: bool,
    /// The verified copy and its size, as the catalog has it.
    copy: Option<(PathBuf, u64)>,
}
/// One status file that was written.
#[derive(Clone, PartialEq, Serialize, Deserialize)]
struct Written {
    source: String,
    root: String,
    name: String,
}
impl Links {
    pub fn new(record: Option<PathBuf>) -> Self {
        Self { record, worker: OnceCell::new(), stop: Arc::default() }
    }
    fn send(&self, job: Job) {
        let worker = self.worker.get_or_init(|| {
            let (tx, rx) = channel();
            let (record, stop) = (self.record.clone(), self.stop.clone());
            thread::spawn(move || work(rx, record, &stop));
            tx
        });
        let _ = worker.send(job);
    }
    /// The locations and sources as they are now. Status files for any other are taken back.
    pub fn watching(&self, profiles: &[Profile]) {
        self.send(Job::Watching(profiles.iter().flat_map(|p| p.watched().map(|s| (s.to_owned(), p.root.clone()))).collect()))
    }
    /// The files of `profile` after a scan, backup or edit.
    pub fn publish(&self, profile: &Profile, files: &[FileItem]) {
        let sources: Vec<_> = profile
            .watched()
            .filter(|s| Path::new(s).join(FOLDER).is_dir())
            .map(|s| (s.to_owned(), files.iter().filter(|f| !f.hash.is_empty() && same_or_under(&f.path, s)).map(|f| linked(f, &profile.root)).collect()))
            .collect();
        if !sources.is_empty() {
            self.send(Job::Publish(Report { root: profile.root.clone(), sources }))
        }
    }
    /// Waits until everything sent so far is written. Returns false if that takes too long.
    pub fn finish(&self) -> bool {
        if self.worker.get().is_none() {
            return true;
        }
        let (tx, rx) = channel();
        self.send(Job::Done(tx));
        rx.recv_timeout(Duration::from_secs(5)).is_ok()
    }
    /// Lets go of the backup folder now: Windows doesn't rename a folder while a file in it is being looked at.
    pub fn pause(&self) {
        self.stop.store(true, Relaxed);
        self.finish();
        self.stop.store(false, Relaxed)
    }
}
/// Quitting right after a backup must not leave the state from before it.
impl Drop for Links {
    fn drop(&mut self) {
        if !self.finish() {
            self.pause()
        }
    }
}
fn linked(f: &FileItem, root: &str) -> Linked {
    Linked {
        hash: f.hash.clone(),
        here: !f.removed,
        ready: !f.verified && !f.removed && !f.held() && !f.private(),
        copy: f.copy(root).map(|p| (p, f.bytes)),
    }
}
fn work(jobs: Receiver<Job>, record: Option<PathBuf>, stop: &AtomicBool) {
    let (mut watched, mut memory) = (Vec::new(), Vec::new());
    while let Ok(first) = jobs.recv() {
        // Only the newest list of each location matters.
        let mut reports = BTreeMap::new();
        let mut waiting = Vec::new();
        for job in std::iter::once(first).chain(jobs.try_iter()) {
            match job {
                Job::Watching(now) => watched = now,
                Job::Publish(r) => drop(reports.insert(plain(&r.root), r)),
                Job::Done(tx) => waiting.push(tx),
            }
        }
        // Read again each time: another BitBurrow window may have added to it.
        let mut written = record.as_ref().map_or_else(|| std::mem::take(&mut memory), |p| recall(p));
        let before = written.clone();
        for report in reports.into_values() {
            publish(report, &watched, &mut written, record.as_deref(), stop)
        }
        take_back(&watched, &mut written);
        if written != before {
            remember(record.as_deref(), &written)
        }
        memory = written;
        for tx in waiting {
            let _ = tx.send(());
        }
    }
}
fn publish(report: Report, watched: &[(String, String)], written: &mut Vec<Written>, record: Option<&Path>, stop: &AtomicBool) {
    let Some(name) = file_name(&report.root) else { return };
    for (source, files) in report.sources {
        let Some(dir) = folder(&source).filter(|d| d.join(".burrowignore").is_file()) else { continue };
        if !watched.iter().any(|(s, r)| same(s, &source) && same(r, &report.root)) {
            continue; // removed since
        }
        let Some(states) = states(&files, stop) else {
            // Not known now, so the old states must not stay.
            let _ = fs::remove_file(dir.join(&name));
            continue;
        };
        // Unplugged meanwhile: that every copy is missing says nothing.
        if file_name(&report.root).as_ref() != Some(&name) {
            return;
        }
        // Remembered before it exists, so that it can't be forgotten.
        let entry = Written { source, root: report.root.clone(), name: name.clone() };
        if !written.contains(&entry) {
            written.push(entry);
            remember(record, written)
        }
        let now = SystemTime::now().duration_since(UNIX_EPOCH).map_or(0, |t| t.as_secs());
        write(&dir.join(&name), &serde_json::json!({"version":1,"written":now,"files":states}).to_string())
    }
}
/// The state of each file by SHA-256. No names or categories: an Explicit file looks like any other that needs
/// attention. A copy counts only if it is on the drive with its full size, whatever the catalog remembers.
/// None when it was stopped.
fn states<'a>(files: &'a [Linked], stop: &AtomicBool) -> Option<BTreeMap<&'a str, &'static str>> {
    let mut seen: BTreeMap<&str, [bool; 3]> = BTreeMap::new();
    for f in files {
        if stop.load(Relaxed) {
            return None;
        }
        let [copy, here, ready] = seen.entry(&f.hash).or_default();
        *copy = *copy || f.copy.as_ref().is_some_and(|(p, n)| fs::symlink_metadata(p).is_ok_and(|m| m.is_file() && m.len() == *n));
        *here |= f.here;
        *ready |= f.ready;
    }
    let state = |s: [bool; 3]| match s {
        [true, true, _] => "backed_up",
        [true, false, _] => "backup_only",
        [false, _, true] => "ready",
        _ => "attention",
    };
    Some(seen.into_iter().map(|(hash, s)| (hash, state(s))).collect())
}
/// Deletes the status files nobody keeps up to date any more. One that can't be reached or deleted now
/// stays on the list and is tried again next time.
fn take_back(watched: &[(String, String)], written: &mut Vec<Written>) {
    let wanted = |w: &Written| {
        let link = Path::new(&w.source).join(FOLDER);
        watched.iter().any(|(s, r)| same(s, &w.source) && same(r, &w.root))
            // The other app no longer asks for it, unless its folder is only out of reach.
            && (!link.is_dir() || link.join(".burrowignore").is_file())
            // Another drive has this letter now, or the backup was removed from it.
            && (!Path::new(&w.root).is_dir() || file_name(&w.root).as_ref() == Some(&w.name))
    };
    let current: Vec<Written> = written.iter().filter(|w| wanted(w)).cloned().collect();
    written.retain(|w| {
        if current.contains(w) {
            return true;
        }
        // The same drive under another letter has the same status file.
        if current.iter().any(|c| same(&c.source, &w.source) && c.name == w.name) {
            return false;
        }
        match folder(&w.source) {
            Some(dir) if is_status(&w.name) => fs::remove_file(dir.join(&w.name)).is_err_and(|e| e.kind() != std::io::ErrorKind::NotFound),
            Some(_) => false,
            None => !Path::new(&w.source).is_dir(),
        }
    })
}
const FOLDER: &str = ".burrowlink";
/// The link folder of `source`. Never through a link, like the engine's own scans and copies.
fn folder(source: &str) -> Option<PathBuf> {
    const REPARSE_POINT: u32 = 0x400;
    let dir = Path::new(source).join(FOLDER);
    let real = |p: &Path| fs::symlink_metadata(p).is_ok_and(|m| m.is_dir() && m.file_attributes() & REPARSE_POINT == 0);
    (dir.is_absolute() && dir.ancestors().all(real)).then_some(dir)
}
/// One name per backup location, from the random number the engine gave it. It says nothing about its path.
fn file_name(root: &str) -> Option<String> {
    let id = fs::read_to_string(Path::new(root).join(".bitburrow").join("drive.id")).ok()?;
    let name = format!("status-{}.json", id.trim().replace('-', "").to_lowercase());
    is_status(&name).then_some(name)
}
fn is_status(name: &str) -> bool {
    name.strip_prefix("status-").and_then(|n| n.strip_suffix(".json")).is_some_and(|id| id.len() == 32 && id.bytes().all(|b| b.is_ascii_hexdigit()))
}
/// Replaces the file in one step. If that can't be done, the old one goes: no state is better than a wrong one.
fn write(path: &Path, text: &str) {
    let tmp = path.with_extension("tmp");
    for _ in 0..4 {
        let _ = fs::remove_file(&tmp);
        // Not shared, so a second window can't publish it half-written.
        let saved = fs::OpenOptions::new().write(true).create_new(true).share_mode(0).open(&tmp).and_then(|mut f| f.write_all(text.as_bytes()));
        if saved.is_ok() && fs::rename(&tmp, path).is_ok() {
            return;
        }
        // Read-only, or held open by the other app for a moment.
        let gone = fs::remove_file(path).is_ok();
        if saved.is_ok() && gone && fs::rename(&tmp, path).is_ok() {
            return;
        }
        thread::sleep(Duration::from_millis(250))
    }
    let _ = fs::remove_file(tmp);
}
fn recall(path: &Path) -> Vec<Written> {
    fs::read(path).ok().and_then(|d| serde_json::from_slice(&d).ok()).unwrap_or_default()
}
fn remember(path: Option<&Path>, written: &[Written]) {
    let Some(path) = path else { return };
    if let Some(dir) = path.parent() {
        let _ = fs::create_dir_all(dir);
    }
    if let Ok(data) = serde_json::to_vec_pretty(written) {
        let tmp = path.with_extension("tmp");
        if fs::write(&tmp, data).is_ok() {
            let _ = fs::rename(tmp, path);
        }
    }
}
fn plain(path: &str) -> String {
    path.trim_end_matches('\\').to_lowercase()
}
fn same(a: &str, b: &str) -> bool {
    plain(a) == plain(b)
}
#[cfg(test)]
mod tests {
    use super::*;
    use crate::model::Scratch;
    use std::path::Component;

    const ONE: &str = "3f2504e0-4f89-41d3-9a0c-0305e82c3301";
    const TWO: &str = "9b1deb4d-3b7d-4bad-9bdd-2b0d7b3dcb6d";
    fn text(path: &Path) -> String {
        path.to_string_lossy().into_owned()
    }
    /// A backup location in `tmp` with the drive number `id`.
    fn location(tmp: &Scratch, name: &str, id: &str) -> String {
        fs::write(tmp.file(&format!("{name}\\.bitburrow\\drive.id")), id).unwrap();
        text(&tmp.0.join(name))
    }
    /// A source in `tmp` with a link folder that scans ignore.
    fn source(tmp: &Scratch, name: &str) -> String {
        tmp.file(&format!("{name}\\.burrowlink\\.burrowignore"));
        text(&tmp.0.join(name))
    }
    fn profile(root: &str, sources: &[&str]) -> Profile {
        Profile { root: root.into(), sources: sources.iter().map(|s| s.to_string()).collect(), ..Default::default() }
    }
    fn file(path: &str, hash: &str, category: &str) -> FileItem {
        FileItem { path: path.into(), hash: hash.into(), category: category.into(), ..Default::default() }
    }
    /// The same entry, verified, with a copy of its full size in the location.
    fn copied(tmp: &Scratch, location: &str, f: FileItem) -> FileItem {
        let target = format!(".bitburrow\\Backup\\{}", f.hash);
        tmp.file(&format!("{location}\\{target}"));
        FileItem { verified: true, target, bytes: 4, ..f }
    }
    fn gone(f: FileItem) -> FileItem {
        FileItem { removed: true, ..f }
    }
    fn publish(links: &Links, p: &Profile, files: &[FileItem]) {
        links.watching(std::slice::from_ref(p));
        links.publish(p, files);
        links.finish();
    }
    fn watch(links: &Links, profiles: &[Profile]) {
        links.watching(profiles);
        links.finish();
    }
    /// Everything in the link folder but the marker.
    fn names(source: &str) -> Vec<String> {
        let mut names: Vec<String> = fs::read_dir(Path::new(source).join(FOLDER))
            .unwrap()
            .map(|e| e.unwrap().file_name().to_string_lossy().into_owned())
            .filter(|n| n != ".burrowignore")
            .collect();
        names.sort();
        names
    }
    fn named(id: &str) -> String {
        format!("status-{}.json", id.replace('-', "").to_lowercase())
    }
    fn status_path(source: &str, id: &str) -> PathBuf {
        Path::new(source).join(FOLDER).join(named(id))
    }
    fn json(source: &str, id: &str) -> serde_json::Value {
        serde_json::from_slice(&fs::read(status_path(source, id)).unwrap()).unwrap()
    }
    fn states_of(source: &str) -> serde_json::Value {
        json(source, ONE)["files"].clone()
    }
    /// A location "burrow" (drive ONE) watching the source "src".
    fn one(tmp: &Scratch) -> (Profile, String) {
        let s = source(tmp, "src");
        (profile(&location(tmp, "burrow", ONE), &[&s]), s)
    }
    fn now() -> u64 {
        SystemTime::now().duration_since(UNIX_EPOCH).unwrap().as_secs()
    }
    /// Keeps the file from being deleted or replaced while it is held.
    fn hold(path: &Path) -> fs::File {
        fs::OpenOptions::new().read(true).share_mode(1 | 2).open(path).unwrap()
    }
    fn junction(at: &Path, to: &Path) {
        let made = std::process::Command::new("cmd").args(["/c", "mklink", "/J"]).arg(at).arg(to).output().unwrap();
        assert!(made.status.success(), "{}", String::from_utf8_lossy(&made.stderr));
    }
    fn record(path: &Path, entries: &[(&str, &str, &str)]) {
        let list: Vec<_> = entries.iter().map(|(source, root, name)| serde_json::json!({"source":source,"root":root,"name":name})).collect();
        fs::write(path, serde_json::to_vec(&list).unwrap()).unwrap();
    }

    #[test]
    fn each_kind_of_file_gets_its_state() {
        let tmp = Scratch::new();
        let (p, s) = one(&tmp);
        let f = |hash: &str, category: &str| file(&format!("{s}\\{hash}"), hash, category);
        let c = |hash: &str, category: &str| copied(&tmp, "burrow", f(hash, category));
        let files = [
            c("copied", "Documents"),
            gone(c("gone", "Documents")),
            f("new", "Documents"),
            f("held", "Review"),
            f("explicit", "Explicit"),
            gone(f("lost", "Documents")),
            c("held-copied", "Review"),
            gone(c("explicit-gone", "Explicit")),
        ];
        publish(&Links::default(), &p, &files);
        assert_eq!(
            states_of(&s),
            serde_json::json!({"copied":"backed_up","gone":"backup_only","new":"ready","held":"attention","explicit":"attention",
                "lost":"attention","held-copied":"backed_up","explicit-gone":"backup_only"})
        );
    }
    #[test]
    fn a_verified_entry_without_an_intact_copy_needs_attention() {
        let tmp = Scratch::new();
        let (p, s) = one(&tmp);
        tmp.file("burrow\\.bitburrow\\Backup\\folder\\inside");
        tmp.file("outside");
        let good = copied(&tmp, "burrow", file("", "there", "Documents"));
        let cases = [
            ("missing", ".bitburrow\\Backup\\missing", 4),
            ("short", good.target.as_str(), 5),
            ("long", good.target.as_str(), 3),
            ("folder", ".bitburrow\\Backup\\folder", 0),
            ("no-target", "", 4),
            ("outside", "..\\outside", 4),
        ];
        let links = Links::default();
        for removed in [false, true] {
            let files: Vec<_> = cases
                .iter()
                .map(|(hash, target, bytes)| FileItem { target: target.to_string(), bytes: *bytes, removed, hash: hash.to_string(), path: format!("{s}\\{hash}"), ..good.clone() })
                .collect();
            publish(&links, &p, &files);
            let states = states_of(&s);
            for (hash, ..) in cases {
                assert_eq!(states[hash], "attention", "{hash}, removed: {removed}");
            }
        }
    }
    #[test]
    fn one_intact_copy_counts_for_every_entry_with_its_hash() {
        let tmp = Scratch::new();
        let (p, s) = one(&tmp);
        let entry = |name: &str, hash: &str| file(&format!("{s}\\{name}"), hash, "Documents");
        let intact = |name: &str, hash: &str| copied(&tmp, "burrow", entry(name, hash));
        let broken = |name: &str, hash: &str| FileItem { verified: true, target: "nowhere".into(), bytes: 4, ..entry(name, hash) };
        let files = [
            gone(intact("a", "split")),
            entry("b", "split"),
            broken("c", "second"),
            intact("d", "second"),
            intact("e", "first"),
            broken("f", "first"),
            gone(intact("g", "only")),
            gone(entry("h", "only")),
        ];
        publish(&Links::default(), &p, &files);
        assert_eq!(states_of(&s), serde_json::json!({"split":"backed_up","second":"backed_up","first":"backed_up","only":"backup_only"}));
    }
    #[test]
    fn only_files_of_the_source_are_listed() {
        let tmp = Scratch::new();
        let s = source(&tmp, "Media");
        let root = location(&tmp, "burrow", ONE);
        let base = text(&tmp.0);
        let f = |path: String, hash: &str| file(&path, hash, "Documents");
        let files = [
            f(format!("{base}\\Media2\\b"), "sibling"),
            f(format!("{base}\\c"), "parent"),
            f(format!("{}\\sub\\d", s.to_uppercase()), "case"),
            f(format!("{s}\\e"), ""),
        ];
        publish(&Links::default(), &profile(&root, &[&format!("{}\\", s.to_lowercase())]), &files);
        assert_eq!(states_of(&s), serde_json::json!({"case":"ready"}));
    }
    #[test]
    fn a_status_file_holds_version_time_and_states_only() {
        let tmp = Scratch::new();
        let s = source(&tmp, "zzsource");
        let root = location(&tmp, "zzburrow", ONE);
        let secret = FileItem {
            root: s.clone(),
            identity: "zzidentity".into(),
            reason: "zzreason".into(),
            tags: "zztag".into(),
            alias: "zzalias".into(),
            group: "zzgroup".into(),
            placement: "zzplacement".into(),
            collections: vec!["zzcollection".into()],
            ..copied(&tmp, "zzburrow", file(&format!("{s}\\zzfolder\\zzname.jpg"), "aaaa", "Explicit"))
        };
        let before = now();
        publish(&Links::default(), &profile(&root, &[&s]), &[secret]);
        assert_eq!(names(&s), [named(ONE)]);
        let written = json(&s, ONE)["written"].as_u64().expect("whole seconds");
        assert!((before..=now()).contains(&written));
        assert_eq!(json(&s, ONE), serde_json::json!({"version":1,"written":written,"files":{"aaaa":"backed_up"}}));
        let body = fs::read_to_string(status_path(&s, ONE)).unwrap();
        for word in ["zz", "Explicit", "Backup"] {
            assert!(!body.contains(word) && !named(ONE).contains(word), "{word}: {body}");
        }
    }
    #[test]
    fn held_and_explicit_files_look_the_same() {
        let tmp = Scratch::new();
        let (p, s) = one(&tmp);
        let links = Links::default();
        let plain = file(&format!("{s}\\a"), "h", "");
        let intact = copied(&tmp, "burrow", plain.clone());
        for entry in [plain.clone(), intact.clone(), gone(intact), gone(plain)] {
            let [held, explicit] = ["Review", "Explicit"].map(|category| {
                publish(&links, &p, &[FileItem { category: category.into(), ..entry.clone() }]);
                states_of(&s)
            });
            assert_eq!(held, explicit);
        }
    }
    #[test]
    fn the_name_follows_the_drive_not_the_path() {
        let tmp = Scratch::new();
        let s = source(&tmp, "src");
        let links = Links::default();
        let profiles = [("a", ONE.to_string()), ("moved", format!("{}\r\n", ONE.to_uppercase())), ("b", TWO.to_string())]
            .map(|(name, id)| profile(&location(&tmp, name, &id), &[&s]));
        links.watching(&profiles);
        for p in &profiles {
            links.publish(p, &[]);
        }
        links.finish();
        assert_eq!(names(&s), [named(ONE), named(TWO)]);
    }
    #[test]
    fn nothing_is_written_for_a_location_without_a_drive_number() {
        let tmp = Scratch::new();
        let s = source(&tmp, "src");
        tmp.file("bare\\x");
        let mut roots = vec![text(&tmp.0.join("bare"))];
        for (i, id) in ["", "not-a-number", "3f2504e0", "..\\..\\x", "zf2504e0-4f89-41d3-9a0c-0305e82c3301"].iter().enumerate() {
            roots.push(location(&tmp, &format!("bad{i}"), id));
        }
        for root in roots {
            publish(&Links::default(), &profile(&root, &[&s]), &[]);
            assert!(names(&s).is_empty(), "{root}");
        }
    }
    #[test]
    fn an_unreachable_location_leaves_the_status_file_as_it_is() {
        let tmp = Scratch::new();
        let (p, s) = one(&tmp);
        let links = Links::default();
        publish(&links, &p, &[copied(&tmp, "burrow", file(&format!("{s}\\a"), "h", "Documents"))]);
        let old = fs::read(status_path(&s, ONE)).unwrap();
        fs::rename(tmp.0.join("burrow"), tmp.0.join("unplugged")).unwrap();
        publish(&links, &p, &[]);
        assert_eq!(names(&s), [named(ONE)]);
        assert_eq!(fs::read(status_path(&s, ONE)).unwrap(), old);
    }
    #[test]
    fn nothing_is_written_unless_both_folders_are_there() {
        let tmp = Scratch::new();
        let root = location(&tmp, "burrow", ONE);
        tmp.file("none\\a");
        tmp.file("bare\\.burrowlink\\note");
        fs::create_dir_all(tmp.0.join("folder\\.burrowlink\\.burrowignore")).unwrap();
        let file_link = tmp.file("file\\.burrowlink");
        let sources = ["none", "bare", "folder", "file"].map(|n| text(&tmp.0.join(n)));
        publish(&Links::default(), &profile(&root, &sources.each_ref().map(String::as_str)), &[]);
        assert!(!tmp.0.join("none\\.burrowlink").exists());
        assert_eq!(names(&sources[1]), ["note"]);
        assert!(names(&sources[2]).is_empty());
        assert_eq!(fs::read(file_link).unwrap(), b"test");
    }
    #[test]
    fn a_relative_or_empty_source_is_not_written_to() {
        let tmp = Scratch::new();
        let s = source(&tmp, "src");
        let root = location(&tmp, "burrow", ONE);
        // The same folder, reached from the working directory.
        let cwd = std::env::current_dir().unwrap();
        let up = "..\\".repeat(cwd.components().filter(|c| matches!(c, Component::Normal(_))).count());
        let relative = format!("{up}{}", &s[3..]);
        assert!(Path::new(&relative).join(".burrowlink\\.burrowignore").is_file(), "temp is on another drive: {relative}");
        publish(&Links::default(), &profile(&root, &[&relative, ""]), &[]);
        assert!(names(&s).is_empty());
    }
    #[test]
    fn each_source_gets_the_state_of_its_own_files() {
        let tmp = Scratch::new();
        let (a, b) = (source(&tmp, "a"), source(&tmp, "b"));
        let p = profile(&location(&tmp, "burrow", ONE), &[&a, &b]);
        let files = [file(&format!("{a}\\1"), "one", "Documents"), file(&format!("{b}\\2"), "two", "Review")];
        publish(&Links::default(), &p, &files);
        assert_eq!(states_of(&a), serde_json::json!({"one":"ready"}));
        assert_eq!(states_of(&b), serde_json::json!({"two":"attention"}));
    }
    #[test]
    fn a_pair_that_was_not_announced_is_not_written() {
        let tmp = Scratch::new();
        let (p, s) = one(&tmp);
        let links = Links::default();
        watch(&links, &[profile(&location(&tmp, "other", TWO), &[&s])]);
        links.publish(&p, &[]);
        links.finish();
        assert!(names(&s).is_empty());
    }
    #[test]
    fn non_ascii_names_in_another_case_are_the_same_source_and_location() {
        let tmp = Scratch::new();
        let s = source(&tmp, "Müller");
        let root = location(&tmp, "Sövényház", ONE);
        let upper = profile(&root.to_uppercase(), &[&s.to_uppercase()]);
        let lower = profile(&root.to_lowercase(), &[&s.to_lowercase()]);
        assert!(upper.sources[0].contains("MÜLLER") && lower.sources[0].contains("müller"));
        let links = Links::default();
        watch(&links, std::slice::from_ref(&lower));
        links.publish(&upper, &[file(&format!("{}\\a", lower.sources[0]), "h", "Documents")]);
        links.finish();
        assert_eq!(states_of(&s), serde_json::json!({"h":"ready"}));
        watch(&links, &[upper]);
        watch(&links, &[lower]);
        assert_eq!(names(&s), [named(ONE)], "still wanted");
    }
    #[test]
    fn removing_a_source_takes_back_only_that_status_file() {
        let tmp = Scratch::new();
        let (a, b) = (source(&tmp, "a"), source(&tmp, "b"));
        let first = profile(&location(&tmp, "one", ONE), &[&a, &b]);
        let second = profile(&location(&tmp, "two", TWO), &[&a]);
        let links = Links::default();
        links.watching(&[first.clone(), second.clone()]);
        links.publish(&first, &[]);
        links.publish(&second, &[]);
        links.finish();
        tmp.file("a\\.burrowlink\\note.txt");
        watch(&links, &[profile(&first.root, &[&b]), second.clone()]);
        assert_eq!(names(&a), ["note.txt".to_string(), named(TWO)]);
        assert_eq!(names(&b), [named(ONE)]);
        assert!(Path::new(&a).join(".burrowlink\\.burrowignore").is_file());
        // Forgetting the other location.
        watch(&links, &[profile(&first.root, &[&b])]);
        assert_eq!(names(&a), ["note.txt"]);
        assert_eq!(names(&b), [named(ONE)]);
    }
    #[test]
    fn a_first_separate_source_takes_back_the_status_file_in_the_location() {
        let tmp = Scratch::new();
        let root = location(&tmp, "burrow", ONE);
        source(&tmp, "burrow");
        let s = source(&tmp, "src");
        let links = Links::default();
        publish(&links, &profile(&root, &[]), &[file(&format!("{root}\\a"), "h", "Documents")]);
        assert_eq!(states_of(&root), serde_json::json!({"h":"ready"}));
        watch(&links, &[profile(&root, &[&s])]);
        assert!(!status_path(&root, ONE).exists());
    }
    #[test]
    fn removing_the_marker_takes_the_status_file_back() {
        let tmp = Scratch::new();
        let (p, s) = one(&tmp);
        let links = Links::default();
        publish(&links, &p, &[]);
        fs::remove_file(Path::new(&s).join(".burrowlink\\.burrowignore")).unwrap();
        watch(&links, &[p]);
        assert!(names(&s).is_empty());
    }
    #[test]
    fn a_location_that_lost_its_drive_number_takes_the_status_file_back() {
        for id in [None, Some(TWO), Some("junk")] {
            let tmp = Scratch::new();
            let (p, s) = one(&tmp);
            let links = Links::default();
            publish(&links, &p, &[]);
            let path = tmp.0.join("burrow\\.bitburrow\\drive.id");
            match id {
                Some(id) => fs::write(path, id).unwrap(),
                None => fs::remove_file(path).unwrap(),
            }
            watch(&links, &[p]);
            assert!(names(&s).is_empty(), "{id:?}");
        }
    }
    #[test]
    fn the_same_drive_under_another_path_keeps_the_status_file() {
        let tmp = Scratch::new();
        let (old, s) = one(&tmp);
        let new = profile(&location(&tmp, "moved", ONE), &[&s]);
        let links = Links::default();
        links.watching(&[old.clone(), new.clone()]);
        links.publish(&old, &[]);
        links.publish(&new, &[]);
        links.finish();
        watch(&links, &[new]);
        assert_eq!(names(&s), [named(ONE)]);
        watch(&links, &[]);
        assert!(names(&s).is_empty());
    }
    #[test]
    fn a_tampered_list_deletes_status_files_only() {
        let tmp = Scratch::new();
        let s = source(&tmp, "src");
        let outside = tmp.file("x.txt");
        let note = tmp.file("src\\.burrowlink\\note.txt");
        let short = tmp.file("src\\.burrowlink\\status-12.json");
        let real = tmp.file(&format!("src\\.burrowlink\\{}", named(ONE)));
        let list = tmp.0.join("list.json");
        let marker = ".burrowignore";
        let name = named(ONE);
        let entries = ["..\\..\\x.txt", "note.txt", "status-12.json", marker, name.as_str()].map(|n| (s.as_str(), "C:\\gone", n));
        record(&list, &entries);
        watch(&Links::new(Some(list)), &[]);
        assert!(!Path::new(&real).exists(), "the list was read");
        for kept in [outside, note, short] {
            assert!(Path::new(&kept).is_file(), "{kept}");
        }
        assert!(Path::new(&s).join(".burrowlink").join(marker).is_file());
    }
    #[test]
    fn a_status_file_held_open_is_deleted_later() {
        for restart in [false, true] {
            let tmp = Scratch::new();
            let (p, s) = one(&tmp);
            let list = restart.then(|| tmp.0.join("list.json"));
            let mut links = Links::new(list.clone());
            publish(&links, &p, &[]);
            let held = hold(&status_path(&s, ONE));
            watch(&links, &[]);
            assert_eq!(names(&s), [named(ONE)]);
            drop(held);
            if restart {
                links = Links::new(list);
            }
            watch(&links, &[]);
            assert!(names(&s).is_empty(), "restart: {restart}");
        }
    }
    #[test]
    fn a_status_file_in_a_source_that_is_away_is_deleted_when_it_returns() {
        for restart in [false, true] {
            let tmp = Scratch::new();
            let (p, s) = one(&tmp);
            let other = source(&tmp, "other");
            let list = restart.then(|| tmp.0.join("list.json"));
            let mut links = Links::new(list.clone());
            publish(&links, &p, &[]);
            fs::rename(&s, tmp.0.join("away")).unwrap();
            let now_watching = profile(&p.root, &[&other]);
            watch(&links, std::slice::from_ref(&now_watching));
            fs::rename(tmp.0.join("away"), &s).unwrap();
            assert_eq!(names(&s), [named(ONE)]);
            if restart {
                links = Links::new(list);
                watch(&links, &[now_watching]);
            } else {
                // A later publish is enough too.
                links.publish(&now_watching, &[]);
                links.finish();
            }
            assert!(names(&s).is_empty(), "restart: {restart}");
        }
    }
    #[test]
    fn a_read_only_status_file_is_replaced_and_no_tmp_is_left() {
        let tmp = Scratch::new();
        let (p, s) = one(&tmp);
        let links = Links::default();
        publish(&links, &p, &[]);
        let path = status_path(&s, ONE);
        let mut read_only = fs::metadata(&path).unwrap().permissions();
        read_only.set_readonly(true);
        fs::set_permissions(&path, read_only).unwrap();
        fs::write(path.with_extension("tmp"), "left over from a crash").unwrap();
        publish(&links, &p, &[file(&format!("{s}\\a"), "h", "Documents")]);
        assert_eq!(states_of(&s), serde_json::json!({"h":"ready"}));
        assert_eq!(names(&s), [named(ONE)]);
    }
    #[test]
    fn a_read_only_status_file_is_still_taken_back() {
        let tmp = Scratch::new();
        let (p, s) = one(&tmp);
        let links = Links::default();
        publish(&links, &p, &[]);
        let path = status_path(&s, ONE);
        let mut read_only = fs::metadata(&path).unwrap().permissions();
        read_only.set_readonly(true);
        fs::set_permissions(&path, read_only).unwrap();
        watch(&links, &[]);
        assert!(names(&s).is_empty());
    }
    #[test]
    fn a_status_file_held_for_a_moment_is_replaced() {
        let tmp = Scratch::new();
        let (p, s) = one(&tmp);
        let links = Links::default();
        publish(&links, &p, &[]);
        let held = hold(&status_path(&s, ONE));
        let release = thread::spawn(move || {
            thread::sleep(Duration::from_millis(300));
            drop(held)
        });
        publish(&links, &p, &[file(&format!("{s}\\a"), "h", "Documents")]);
        release.join().unwrap();
        assert_eq!(states_of(&s), serde_json::json!({"h":"ready"}));
        assert_eq!(names(&s), [named(ONE)]);
    }
    #[test]
    fn a_status_file_that_cannot_be_rewritten_is_deleted() {
        let tmp = Scratch::new();
        let (p, s) = one(&tmp);
        let links = Links::default();
        publish(&links, &p, &[]);
        let blocker = status_path(&s, ONE).with_extension("tmp");
        fs::create_dir(&blocker).unwrap();
        publish(&links, &p, &[file(&format!("{s}\\a"), "h", "Documents")]);
        assert!(!status_path(&s, ONE).exists());
    }
    #[test]
    fn a_folder_in_the_status_files_place_stops_nothing() {
        let tmp = Scratch::new();
        let (a, b) = (source(&tmp, "a"), source(&tmp, "b"));
        let p = profile(&location(&tmp, "burrow", ONE), &[&a, &b]);
        fs::create_dir(status_path(&a, ONE)).unwrap();
        let links = Links::default();
        publish(&links, &p, &[]);
        assert_eq!(names(&a), [named(ONE)], "no .tmp");
        assert!(status_path(&a, ONE).is_dir());
        assert_eq!(json(&b, ONE)["version"], 1);
    }
    #[test]
    fn a_status_file_cannot_be_published_while_it_is_being_written() {
        let tmp = Scratch::new();
        let path = tmp.0.join("status.json");
        fs::create_dir_all(&tmp.0).unwrap();
        let text = "x".repeat(4 << 20);
        for _ in 0..40 {
            let half_written = thread::scope(|scope| {
                let writer = scope.spawn(|| write(&path, &text));
                let mut seen = 0;
                while !writer.is_finished() {
                    // What another window needs to rename the .tmp into place too early.
                    if let Ok(f) = fs::File::open(path.with_extension("tmp")) {
                        seen += usize::from(f.metadata().unwrap().len() < text.len() as u64);
                    }
                }
                seen
            });
            assert_eq!(half_written, 0);
            assert_eq!(fs::metadata(&path).unwrap().len(), text.len() as u64);
        }
    }
    /// So many entries that checking them takes a while. All share one real copy.
    fn many(tmp: &Scratch, source: &str, count: usize) -> Vec<FileItem> {
        let first = copied(tmp, "burrow", file("", "shared", "Documents"));
        (0..count).map(|i| FileItem { path: format!("{source}\\{i}"), hash: format!("{i}"), ..first.clone() }).collect()
    }
    fn wait_for(mut done: impl FnMut() -> bool) {
        let start = std::time::Instant::now();
        while !done() {
            assert!(start.elapsed() < Duration::from_secs(5));
            thread::yield_now();
        }
    }
    #[test]
    fn pause_lets_go_of_the_backup_and_leaves_no_old_status_file() {
        let tmp = Scratch::new();
        let (p, s) = one(&tmp);
        let large = many(&tmp, &s, 20_000);
        let links = Links::default();
        let (backup, moved) = (tmp.0.join("burrow\\.bitburrow\\Backup"), tmp.0.join("burrow\\.bitburrow\\moved"));
        for wait in [0, 5, 20, 50] {
            publish(&links, &p, &large[..1]);
            assert!(status_path(&s, ONE).is_file(), "publishes again after a pause");
            links.publish(&p, &large);
            thread::sleep(Duration::from_millis(wait));
            links.pause();
            fs::rename(&backup, &moved).unwrap_or_else(|e| panic!("after {wait} ms: {e}"));
            fs::rename(&moved, &backup).unwrap();
            assert!(names(&s).is_empty(), "after {wait} ms");
        }
        publish(&links, &p, &large[..1]);
        assert_eq!(states_of(&s), serde_json::json!({"0":"backed_up"}));
    }
    #[test]
    fn dropping_waits_until_the_status_file_is_written() {
        let tmp = Scratch::new();
        let (p, s) = one(&tmp);
        let files = many(&tmp, &s, 5_000);
        let links = Links::default();
        links.watching(std::slice::from_ref(&p));
        links.publish(&p, &files);
        drop(links);
        assert!(status_path(&s, ONE).is_file());
    }
    #[test]
    fn the_newest_list_of_a_location_wins() {
        let tmp = Scratch::new();
        let (busy, s) = one(&tmp);
        let other = source(&tmp, "other");
        let p = profile(&location(&tmp, "second", TWO), &[&other]);
        let entry = |hash: &str| [file(&format!("{other}\\a"), hash, "Documents")];
        let links = Links::default();
        links.watching(&[busy.clone(), p.clone()]);
        // Both lists wait behind this one.
        links.publish(&busy, &many(&tmp, &s, 5_000));
        links.publish(&p, &entry("old"));
        links.publish(&p, &entry("new"));
        links.finish();
        assert_eq!(json(&other, TWO)["files"], serde_json::json!({"new":"ready"}));
    }
    #[test]
    fn a_location_unplugged_during_the_check_gets_no_status_file() {
        let tmp = Scratch::new();
        let (first, second) = (source(&tmp, "first"), source(&tmp, "second"));
        let p = profile(&location(&tmp, "burrow", ONE), &[&first, &second]);
        let mut files = many(&tmp, &second, 20_000);
        files.push(file(&format!("{first}\\a"), "a", "Documents"));
        let links = Links::default();
        links.watching(std::slice::from_ref(&p));
        links.publish(&p, &files);
        // The first source is done, so the second is being checked.
        wait_for(|| status_path(&first, ONE).is_file());
        // Windows refuses while a copy is being looked at.
        wait_for(|| fs::rename(tmp.0.join("burrow"), tmp.0.join("unplugged")).is_ok());
        assert!(links.finish());
        assert!(names(&second).is_empty());
        assert_eq!(names(&first), [named(ONE)]);
    }
    #[test]
    fn what_another_window_wrote_is_taken_back_too() {
        let tmp = Scratch::new();
        let (p, s) = one(&tmp);
        let other = source(&tmp, "other");
        let second = profile(&location(&tmp, "second", TWO), &[&other]);
        let list = tmp.0.join("list.json");
        let (a, b) = (Links::new(Some(list.clone())), Links::new(Some(list)));
        publish(&a, &p, &[]);
        b.watching(&[p.clone(), second.clone()]);
        b.publish(&second, &[]);
        b.finish();
        assert_eq!((names(&s).len(), names(&other).len()), (1, 1));
        watch(&a, &[]);
        assert!(names(&s).is_empty() && names(&other).is_empty());
    }
    #[test]
    fn a_tmp_another_window_is_writing_is_left_alone() {
        let tmp = Scratch::new();
        let partial = tmp.file("status.tmp");
        let other = fs::OpenOptions::new().write(true).share_mode(1 | 2).open(&partial).unwrap();
        write(&tmp.0.join("status.json"), "ours, and longer than theirs");
        drop(other);
        assert_eq!(fs::read(&partial).unwrap(), b"test");
        assert!(!tmp.0.join("status.json").exists());
    }
    #[test]
    fn nothing_is_written_or_deleted_through_a_junction() {
        // The link folder itself, the source, or a folder above the source.
        for case in ["link", "source", "above"] {
            let tmp = Scratch::new();
            let real = source(&tmp, "real\\src");
            let (at, to, s) = match case {
                "link" => ("src\\.burrowlink", "real\\src\\.burrowlink", "src"),
                "source" => ("src", "real\\src", "src"),
                _ => ("above", "real", "above\\src"),
            };
            let at = tmp.0.join(at);
            fs::create_dir_all(at.parent().unwrap()).unwrap();
            junction(&at, &tmp.0.join(to));
            let s = text(&tmp.0.join(s));
            let p = profile(&location(&tmp, "burrow", ONE), &[&s]);
            publish(&Links::default(), &p, &[]);
            assert!(names(&real).is_empty(), "written: {case}");
            fs::write(status_path(&real, ONE), "theirs").unwrap();
            let list = tmp.0.join("list.json");
            record(&list, &[(&s, &p.root, &named(ONE))]);
            watch(&Links::new(Some(list)), &[]);
            assert_eq!(names(&real), [named(ONE)], "deleted: {case}");
            fs::remove_dir(at).unwrap(); // the junction only, before the folders go
        }
    }
}
