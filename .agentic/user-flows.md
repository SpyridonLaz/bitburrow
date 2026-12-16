# User flows

The egui desktop as of 0.5.0. Screens and labels are the ones in `../desktop/screens.rs`; dialogs are in `../desktop/main.rs` → `dialog()`. One user: the owner.

1. **First run (owner):** app opens maximised on the **Backup dashboard** with a "Downloads" location → **+ Add backup** or pick a backup location → next action "Scan your first source folder".
2. **Add sources (owner):** **Collect files** → add a folder (picker or drag folders onto the window; single files are refused) → source appears under **Sources (N)**.
3. **Scan (owner):** Collect files → **Scan only** (Pause / Resume / Skip file / Cancel while running) → files land in **Default folders** by category (General, Images, Videos, Documents, Software, Generic, Review); Explicit ones only under the **Explicit** tab.
4. **Review (owner):** amber banner or dashboard "Review N uncertain files" → **Review** category → File details → **Approve category**, or right-click → Reason / Tag → decision is remembered by identity + SHA-256.
5. **Back up (owner):** dashboard "N files ready to copy" → **Back up ready files**, or right-click → **Back up N files** → confirm → verified copies under `.bitburrow\Backup`; held (Review) files are skipped; originals retained.
6. **Copy to… (owner):** select files → right-click → **Copy N files to…** → pick a destination (warned if it is on the same drive as the originals) → independent verified copies.
7. **Organize (owner):** right-click → Tag, Collections, Rename (alias), Create subfolder, Standalone; **Collections** tab → **New collection** builder (Folders / Files panes, live name check, Cancel asks before discarding). Last edit undoable for 8 s (toast or Ctrl+Z).
8. **Explicit (owner):** right-click → **Mark as Explicit** (not undoable) → item leaves every ordinary view; Explicit tab shows blurred thumbnails until the eye toggle; Explicit copies need the restricted scope.
9. **Watch (owner):** while the app is open, the window bar shows "Watching sources" → a change triggers a rescan when idle; new review items show a banner instead of switching views. Every minute a light check looks for new files; when it finds some, a scan runs and (if the window isn't in front) a tray balloon says how many.
10. **Manage locations (owner):** dashboard location menu → Rename location, Show in Explorer, Remove location… (also the last one) → by default "Also remove the burrow from the drive and keep only the files" → copies end up in `<root>\BitBurrow files`; untick it, or with the drive missing, to only forget the entry.
12. **Stop tracking (owner):** right-click a folder in the tree → **Stop tracking…** → its items leave the list (inside a source, a `.burrowignore` keeps later scans out of it). Removing a source does the same for that source's items.
13. **Close (owner):** window ✕ → "Close BitBurrow or keep it running?" → **Keep running in the tray** (tray icon: click to open, menu Open / Quit) or **Quit BitBurrow**; "Remember my choice" skips the prompt (Shift while closing shows it again).
11. **Help (owner):** **?** or F1 → "What is BitBurrow?" modal with the version.
