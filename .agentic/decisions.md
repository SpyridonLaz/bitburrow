# Decisions

Never re-propose a rejected or superseded idea without new information.

## Open (ask the user; recommendation in brackets)
| Question | Options |
|---|---|

## Standing
| Date | Decision | Why |
|---|---|---|
| 2026-12-13 | Rust + egui desktop over the C# engine replaces the WPF UI | Refactor 1 ("Organize first, back up safely") |
| 2026-12-13 | Public GitHub repo `SpyridonLaz/bitburrow`; releases via the launcher workflow | Launcher downloads releases without sign-in |
| 2026-12-14 | Version renumbered to 0.3.0; releases v3.0.0 and v3.0.0-preview.1 deleted | The launcher always picks the highest SemVer |
| 2026-12-14 | Loose docs moved to `docs/`; knowledge files in `.agentic/` | Tidy root |
| 2026-12-14 | `../docs/refactor-plan.md` wins over the 2.5 spec in `../CLAUDE.md`; superseded 2.5 ideas kept in `proposed.md` | User choice |
| 2026-12-14 | Keep the legacy WPF app buildable until the egui desktop covers tray and schedules | User choice |
| 2026-12-15 | Mock's "Delete source files / clean up originals" not ported | Hard rule: never delete or move originals |
| 2026-12-15 | Remove location needs ≥2 locations and only drops the profile entry; nothing on disk is touched | Never delete copies or originals |
| 2026-12-15 | Undo covers only the latest catalog edit (not Explicit marking or "Possible explicit") and is dropped by any later edit, scan, copy or load | An old snapshot must not overwrite a newer catalog; the engine refuses to un-isolate Explicit files |
| 2026-12-15 | Enter confirms only non-destructive dialogs | Avoid accidental removals |
| 2026-12-15 | Remove source is a safe (non-red) action | The engine keeps every collected entry from a removed source; only watching stops |
| Windows title bar above the app bar | Undecorated window; the app bar is the title bar (GitForge style), own caption buttons and resize edges. Chrome is blocked while a dialog is open, like a native modal |
| 2026-12-15 | Tag/collection toggles: ticked for all → remove from all, else add to the rest | Matches the mock's ✓ / "k of N" states |
| 2026-12-16 | Branch `source-cleanup` (opt-in Delete source files…) stays parked, unmerged, until its open risks in its `risks.md` (V-1, R-6, R-9..R-12) are fixed; then decide on merging | User choice; the app deleting backed-up originals conflicts with the never-delete rule |
| (spec) | Physical organization / migration of real archives stays locked | `../CLAUDE.md`: no destructive migration authorized |

## Superseded
| Was | Replaced by |
|---|---|
| Version "3.0.0-preview.1" / "3.0.0" | 0.3.0 |
| 2.5 Index snapshots, Explorer integration, Analytics layout, timeline, People/landscape tags, tray exit | Refactor plan (ideas kept in `proposed.md`) |
| WPF dashboard as the main UI | egui desktop (WPF kept as `-Legacy`) |
