# Design system

Visual reference for the desktop: `../design/Workspace-Preview-3.html` (interactive, sample data) — named as the current reference in `../docs/refactor-plan.md`. Screens to compare against: `../design/*.png`.

- Dashboard is home; Workspace keeps the file tree with File details (resizable preview) on the side.
- Storage Analytics: collapsible 14-day transfer chart + backup type distribution.
- Explicit previews are blurred by default; one eye toggle per session.
- Tray/notification text hides filenames by default.

⚠ TBD: colours, type scale and spacing tokens are not extracted yet — they live as literals in `desktop/render.rs` / `screens.rs`. Run `/ui-system` to extract them when UI work starts.
