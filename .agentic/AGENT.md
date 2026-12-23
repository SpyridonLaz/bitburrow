# AGENT.md — BitBurrow agent entry point

BitBurrow is a local, one-way backup and file-organization app for Windows, built for one person who archives personal files to an external drive. It copies files with SHA-256 verification, never deletes originals except through the opt-in, re-verified **Delete source files…** cleanup, and keeps a searchable local catalog. The description shown in the launcher lives in `../launcher-entry.json` → `description`.

## Reading order
1. `readme.md` — what it is, scope, status
2. `architecture.md` — desktop, engine, catalog, models and how they connect
3. `../CLAUDE.md` → "Confirmed behavior" — the safety, archive-layout and review rules (their only home). For screens and flows `../docs/refactor-plan.md` wins; parked ideas are in `proposed.md`.
4. `glossary.md` — the domain words
5. `database-model.md` — the SQLite catalog
6. `design-system.md` — visual reference (mandatory for UI work); `user-flows.md` — what the user does, screen by screen
7. `memory.md`, `decisions.md` — standing rules and past choices (never re-propose rejected ideas)
8. `roadmap.md`, `todo.md`, `proposed.md` — what's open and what's parked; `risks.md` — the skeptic's findings
9. `deployment.md`, `integrations.md`, `changelog.md` — as needed

Long-form documents in `../docs/`:
- `refactor-plan.md` — current product brief (Dec 13 2026, "Organize first, back up safely") and its acceptance checklist
- `BitBurrow_PLAN.md` — the full design plan (hybrid storage, protected groups, safe migration, journal)
- `ORGANIZE.md`, `RELEASE.md`, `TEST-RESULTS.txt` — the legacy 0.27 WPF preview: user guide, release assessment and its last test run (236 OK)
- `../design/Start here.md`, `../design/Workspace-Preview-3.html` — HTML design reviews with sample data

## Hard rules
- **One fact, one place.** Link, don't copy.
- **Never delete or move a user's originals**, except through the opt-in verified cleanup (`../docs/refactor-plan.md` → Optional source cleanup; `Cleanup` in `desktop/Engine.cs`). Cleanup must keep every preflight and per-file recheck. No destructive migration of earlier backup trees is authorized (`../CLAUDE.md`).
- **Explicit stays isolated.** Explicit items never appear in ordinary views, pickers, search or copy scopes.
- **Everything runs locally.** No uploads; models are downloaded once and pinned by SHA-256 in `src/Models.cs`.
- **Test on disposable data only**, never on a real archive.
- The version lives in `Cargo.toml` (and `Cargo.lock`); `build.ps1` stamps it into the engine. Don't hand-edit `src/AssemblyInfo.cs` versions.
- Mark invented/sample values as placeholders and ask the user for real ones.
- After each change, keep `todo.md`, `changelog.md` and `decisions.md` current.

## How to run
- Build desktop + engine: `.\build.ps1` → `bitburrow.exe` + `BitBurrow.Engine.exe` (needs the Rust toolchain with cached crates — it builds `--offline` — and .NET Framework 4 `csc`). Keep `Models\` beside the exe.
- Engine tests: `.\build.ps1 -Tests` (builds and runs `Tests.exe`; fixtures in `tests/`).
- Engine scripts, against the built `target\BitBurrow.Engine.exe`: `tests/safety-tests.ps1` (4 parts side by side: `-Part 1..4 -Of 4`), `tests/cleanup-tests.ps1 -SkipBuild`, `tests/engine-e2e.ps1`, `tests/preview-tests.ps1` (needs `Models\`).
- Engine only: `.\build.ps1 -EngineOnly`. Legacy WPF app: `.\build.ps1 -Legacy` → `bitburrow-legacy.exe`.
- Portable launcher build: `scripts\launcher-build.ps1 [-DownloadModels]`, then `scripts\launcher-package.ps1` (see `deployment.md`).

## Analysis rules
- Source of truth for data: the destination's `.bitburrow\catalog.sqlite` (see `database-model.md`).
- Ignore when analyzing: `target/`, `dist/`, `dist-launcher/`, `Models/`, `design/` and `desktop-review/` (mockups), `tests/*-renders/`, `themeforge/shots/`.
- `src/` mixes engine code with the legacy WPF app; `build.ps1` compiles all of `src\*.cs` into the engine, but only what `desktop/Engine.cs` reaches matters (see `architecture.md` → Shared engine code).
- Changelog prefix: none (single folder, one line per change).
