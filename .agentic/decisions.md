# Decisions

Never re-propose a rejected or superseded idea without new information.

## Open (ask the user; recommendation in brackets)
| Question | Options |
|---|---|
| `../CLAUDE.md` still describes "BitBurrow 2.5" behaviour (Index symlink snapshots, Explorer integration, tray) while `../docs/refactor-plan.md` (Dec 13) redefines the flows. Which wins where they disagree? | **[refactor-plan for screens and flows; CLAUDE.md for safety and archive-layout rules]** · CLAUDE.md always · refactor-plan always |
| Keep the legacy WPF app (`build.ps1 -Legacy`, `src/App.cs`, `*.xaml`, `Tray.cs`) buildable? | **[Keep until the egui desktop covers tray and schedules]** · Remove now |

## Standing
| Date | Decision | Why |
|---|---|---|
| 2026-12-13 | Rust + egui desktop over the C# engine replaces the WPF UI | Refactor 1 ("Organize first, back up safely") |
| 2026-12-13 | Public GitHub repo `SpyridonLaz/bitburrow`; releases via the launcher workflow | Launcher downloads releases without sign-in |
| 2026-12-14 | Version renumbered to 0.3.0; releases v3.0.0 and v3.0.0-preview.1 deleted | The launcher always picks the highest SemVer |
| 2026-12-14 | Loose docs moved to `docs/`; knowledge files in `.agentic/` | Tidy root |
| (spec) | Physical organization / migration of real archives stays locked | `../CLAUDE.md`: no destructive migration authorized |

## Superseded
| Was | Replaced by |
|---|---|
| Version "3.0.0-preview.1" / "3.0.0" | 0.3.0 |
| WPF dashboard as the main UI | egui desktop (WPF kept as `-Legacy`) |
