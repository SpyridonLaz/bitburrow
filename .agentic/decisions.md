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
| 2026-12-15 | Opt-in source cleanup is the only exception to never-delete: whole-backup preflight must pass with zero blockers, the confirmed path+hash set must match a fresh plan, and each original and its copy are re-hashed under a lock right before deletion; the first failure stops the run | User asked to build it; follows `../docs/refactor-plan.md` → Optional source cleanup |
| (spec) | Physical organization / migration of real archives stays locked | `../CLAUDE.md`: no destructive migration authorized |

## Superseded
| Was | Replaced by |
|---|---|
| Version "3.0.0-preview.1" / "3.0.0" | 0.3.0 |
| 2.5 Index snapshots, Explorer integration, Analytics layout, timeline, People/landscape tags, tray exit | Refactor plan (ideas kept in `proposed.md`) |
| WPF dashboard as the main UI | egui desktop (WPF kept as `-Legacy`) |
