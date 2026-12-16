# Design system

Visual reference for the desktop: `../design/Workspace-Preview-3.html` (interactive, sample data) — named as the current reference in `../docs/refactor-plan.md`. Screens to compare against: `../design/*.png`.

- Dashboard is home; Workspace keeps the file tree with File details (resizable preview) on the side.
- Explicit previews are blurred by default; one eye toggle per session.
- Tray/notification text hides filenames by default.

## Where the values live (no theme struct yet)
- Palette constants: `desktop/main.rs:12-21` (NAVY #112B3B, TEAL rgb 0,111,97, INK, MUTED, LINE, BLUE, BG, RED, GREEN). Many more colours are inline literals in `screens.rs` (amber warning, mint accent, category colours at `:1701-1703`, error banner `:1150`).
- Type: Segoe UI from the Windows Fonts folder, Segoe UI Bold as the `heading` family (`main.rs:977-1034`); body 14px, dialog heading 18px, screen titles 19–29px.
- Shape and spacing: all corner radii 0, button padding 12×7, control height 30, item spacing 7×6 (`main.rs:1012-1029`); absolute layout via the helpers at `screens.rs:2-204`; 40px window bar, 20px margins.
- An untracked ThemeForge audit of this UI is in `../themeforge/` (`audit.md`, `tokens/`).

⚠ TBD: no extracted token set — run `/ui-system` (or ThemeForge) before larger UI work.
