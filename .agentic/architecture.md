# Architecture

```
bitburrow.exe (Rust + egui, desktop/)
   │  spawns, JSON lines over stdin/stdout
   ▼
BitBurrow.Engine.exe (C#, .NET Framework 4, desktop/Engine.cs + src/*.cs)
   │  scan · classify · copy · verify · catalog
   ├── Models\explicit.onnx, Models\motorcycles.onnx  (Windows.AI ML, local)
   └── <destination>\.bitburrow\
          ├── catalog.sqlite      (see database-model.md)
          ├── Backup\<category>\ or Backup\<source>\<category>\
          └── Index\              (optional symlink snapshots)
```

| Part | Where | What |
|---|---|---|
| Desktop UI | `desktop/main.rs` (state, results, dialogs, style), `screens.rs` (all drawing), `help.rs` (help modal and its animated tour, a child module of `screens`), `model.rs` (data, tree, settings, engine IPC), `links.rs` (status files for other apps, on a thread of its own) | egui window, undecorated with its own 40px window bar. Starts one engine process per task beside its own exe (`model.rs:523`), one task at a time (`main.rs:116`), plus a long-lived `watch` process. Settings: `%LOCALAPPDATA%\BitBurrow\desktop-v3.json` = list of backup-location profiles (`model.rs:231-270`), written via .tmp + rename. |
| Render tool | `desktop/render.rs` | Offline PNG export of dashboard/collect/builder layouts and the help modal at tour steps 1–5 (`target/help-N.png`); only with `--features render` and `--render`. Not shipped. |
| Engine | `desktop/Engine.cs` (`Main` :355) | Commands: `pick` (folder dialog), `watch` (FileSystemWatchers + tray, 750 ms debounce), `load`, `scan`, `edit`, `copy` (into the backup or, with a destination, an export; a file that fails is reported and the rest continues), `restore` (verified copies back to their original folders or below a chosen one, never overwriting), `thumb` (480px PNG), `standalone` (marker on/off + rescan). Replies: progress, entry, folder, thumbnail, picked, copied, restored, done (with `missing` sources), error; watcher: changed, review. Task control lines: cancel, pause, resume, skip. Compiled together with `src/*.cs` into one console exe. |
| Shared engine code | `src/` | Reached from Engine.cs: Backup (copy/verify, layout), Catalog (SQLite), DriveSetup, Library (registry, protection), Recovery, ScanControl, Scanner (categories, review rules) and Models (ONNX download + inference). Probably reached, not traced: Archive, GroupSnapshot, Planner, Preview, Analytics, Monitoring, Schedule. Legacy WPF only, but still compiled into the engine: App, ArchivePage, CollectionCopy, Dashboard, Management, Navigation, Organizer, RowStatus, Tray, Badge, `*.xaml`. `TrialMigration.cs` is `#if TEST` only. |
| Tests | `tests/Tests.cs`, `tests/*.fixture`, `tests/fixtures.py` | Engine: built by `build.ps1 -Tests`, ~180 `Check` calls; IDs in the messages map to `../docs/RELEASE.md` (A22, A25, A27, A28 have none). Fixtures are fake ONNX graphs. Desktop: ~9 Rust unit tests in `main.rs` (`cargo test`). |
| Build | `build.ps1`, `build.rs` | Engine via `csc`, desktop via `cargo build --release --offline`; `build.rs` embeds the icon. |
| Release | `scripts/`, `.github/workflows/launcher-release.yml` | See `deployment.md`. |
| Help | `bitburrow-Guide.html` | Embedded as a resource in the engine/legacy app. |

## Classification (where the rules live)
- Extension categories: `src/Scanner.cs:20-22`, `:87-96`. Review reasons (ID/contract regex incl. Greek, multi-frame, scan problem, possible explicit): `Scanner.cs:62-65`, `:154-169`.
- Videos: `src/FrameSearch.cs` picks the frames (levels, order, closing in on suspicious ones; raise `Rules` when models or thresholds change), `src/VideoFrames.cs` reads them.
- Model thresholds (`Scanner.cs`, `Observation.Apply`): Explicit ≥ 0.90; 0.20–0.90 → review "Possible explicit"; Motorcycles ≥ 0.55, checked only when the explicit score is < 0.20.
- Models: `src/Models.cs` (URLs :41-42, SHA-256 pins :14-15, Windows.AI.MachineLearning on CPU). `scripts/launcher-build.ps1` parses those lines by regex — keep their shape.
- Backup layout: `src/Backup.cs:121-124` (`Backup\<source>\<category>`, or `Backup\<category>` when the source is the destination), conflict numbering `:401-421`, verified copy via `.part` + re-hash `:423-451`.

Mockups that are **not** the app: `design/` (HTML reviews, alias preview), `desktop-review/` (WPF navigation study).
