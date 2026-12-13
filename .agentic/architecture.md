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
| Desktop UI | `desktop/main.rs`, `screens.rs`, `render.rs`, `model.rs` | egui window. Starts the engine beside its own exe (`model.rs:481`), sends requests and reads results. Settings in `%LOCALAPPDATA%\BitBurrow\desktop-v3.json`. |
| Engine | `desktop/Engine.cs` (entry, request loop: `load`, `scan`, `edit`, `copy`, `thumb`, `standalone`…) | Compiled together with the shared `src/*.cs` into one console exe. |
| Shared engine code | `src/` | Scanner, Backup, Catalog (SQLite via Windows), Models (download + hash pins), Monitoring, Recovery, GroupSnapshot, Planner, TrialMigration… Also the legacy WPF app (`App.cs`, `*.xaml`, `Tray.cs`, `Dashboard.cs`). |
| Tests | `tests/Tests.cs`, `tests/*.fixture`, `tests/fixtures.py` | Built by `build.ps1 -Tests`; IDs A01–A30 map to `../docs/RELEASE.md`. |
| Build | `build.ps1`, `build.rs` | Engine via `csc`, desktop via `cargo build --release --offline`; `build.rs` embeds the icon. |
| Release | `scripts/`, `.github/workflows/launcher-release.yml` | See `deployment.md`. |
| Help | `bitburrow-Guide.html` | Embedded as a resource in the engine/legacy app. |

Mockups that are **not** the app: `design/` (HTML reviews, alias preview), `desktop-review/` (WPF navigation study).
