# Changelog

Newest first. One line per change.

## 2026-12-30 (0.10.0, branch link-status)
- Status files for other apps: a source with a `.burrowlink` folder gets the backup state of its files by SHA-256 (`integrations.md` → Status files for other apps)

## 2026-12-24 (0.9.1, branch open-backup-copies)
- Double-click opens the backup copy when the original is gone, instead of refusing
- A backup copy is made read-only when it is opened or shown in Explorer, so most programs can't save into it
- Right-click a file: **Open File**, **Show file in Explorer**, **Copy path**
- Double-click follows the speed set in Windows (it was fixed at 0.3 seconds)
- Why a file doesn't open, and the warning not to save into a backup copy, show as a message over the page, also during a scan

## 2026-12-24 (branch release-only-from-main)
- The release build refuses a tag whose commit is not on `main`

## 2026-12-24 (0.9.0, branch faster-video-checks)
- Video checks are about 10 times faster: a clean 10-minute 720p video takes about 9 seconds instead of about 95. Coarse-to-fine search (`src/FrameSearch.cs`), a frame reader that stays open (`src/VideoFrames.cs`), and scores remembered by hash (`desktop_checked`), so an unchanged video is not checked again
- Settings → **Video check speed** is now Quick / Balanced / Thorough (`video_check`; an old `video_step` of 1–4 becomes Thorough, anything else Balanced); sent to the engine as `check`
- The minute check finds new, edited and deleted files, and also runs right after start; only those are scanned (`scan` with `quick`). Files changed in the last 30 seconds wait
- Fixed: the minute check never ran while the window was minimised or in the tray (egui's clock stands still then)
- Notification with **Show results** and **Back up** after changes were scanned (`src/Notice.cs`), and the same as a banner in the window
- Double-click a file to open it
- A file marked Explicit or held by hand stays so when it is edited; before, a scan judged it afresh
- Fixed: a window that was minimised when closed to the tray came back tiny

## 2026-12-23 (branch scan-holds-and-settings)
- New **Settings** page with one setting, **Video check speed**: seconds between the video frames a scan checks (1 to 30, default 5; it was fixed at 5). Saved in `desktop-prefs.json` as `video_step`, sent to the engine as `sample`
- Fixed R-53: a file on hold keeps its hold (and tags, alias, collections) when it is renamed to a name another file had seconds before
- Fixed R-52: a moved file that a scan can't read, with another file at its old name, stays listed through its copy and gets it back at the next scan
- Released 0.7.0

## 2026-12-22 (branch backup-safety)
- Previews: a still frame for videos, "Backup only" files shown from their copy, EXIF rotation applied, and the reason shown when a preview fails
- "Backup only" files that were never approved stay without a preview until they are, also in catalogs from 0.6.0 (`withheld`); `tests/preview-tests.ps1` (199 checks)
- A banner says when detection is off because the model files are missing or damaged; `build.ps1` copies `Models` beside the output
- Version 0.7.0 (not tagged or released yet)
- Deleted originals stay listed as "Backup only"; renamed or moved ones keep their copy instead of being copied twice
- Files a scan can't read (locked, no access) stay listed as they were
- New **Restore…** (engine `restore`): puts verified copies back in place or in a chosen folder, never overwriting
- A backup no longer stops at the first bad file: the rest is copied and a report lists what failed and why
- Missing drives: clear messages, other sources still scan, the catalog reloads when the backup drive returns; cleanup refuses while a source is missing
- Backup records of renamed files are saved together with the list, so a cancelled or killed scan changes neither
- `tests/safety-tests.ps1` (417 checks; `-Part n -Of m` splits it to run side by side); rare open cases: R-52 to R-55 in `risks.md`
- New copies keep the original's modified date; a failed copy no longer leaves a partial `.part` file

## 2026-12-17
- Added `.github/workflows/cache.yml` to warm the Rust release cache on `main`; updated `app-suite-launcher` repo references to `forge-launcher`
- Released 0.6.0 (merged `source-cleanup`: opt-in **Delete source files…**, numbered copies for changed files, separate backup folders for same-named standalone folders; renamed App Suite Launcher references to Forge)

## 2026-12-16 (branch source-cleanup)
- Fixed CR-19/CR-20: two standalone folders with the same name (also emoji or accented names) get separate backup folders ("Photos", "Photos (1)"), also when copied in one batch; cleanup tests 35–37 (419 checks)
- Fixed CR-16: a changed file is backed up again under the next numbered name ("a (1).bin"), never overwriting the older copy; a changed standalone folder moves as a unit to "<Name> (1)"; a file in the way of a chosen placement is refused instead of looping (CR-17); a restored original keeps its alias, collections and tags (CR-18); cleanup tests 27–34 (393 checks)
- Merged main into `source-cleanup`; fixed cleanup risks CV-1/CV-2 (no private names in walk errors), CR-9 (a new file at a cleaned path no longer evicts the deleted original: it is listed as "<name> (deleted original)"), CR-10 (cleaned Explicit files can leave Explicit), CR-12 (originals with extra data streams are kept), CR-13 (cleaned originals stay listed when their folder is untracked), CR-14 (restored originals are not listed twice); cleanup tests 7, 17–26 (321 checks)
## 2026-12-15
- Opt-in **Delete source files…**: engine `cleancheck`/`clean` commands, dashboard action, confirm dialog with the blocked list, per-file recheck before each delete, `desktop_cleanup` log, `removed` flag on entries.
## 2026-12-16
- Released 0.5.2 (help dialog rebuilt to the mock: animated 5-step tour, drawn icons)
- Released 0.5.1 (burrow removal, scan scope, tray mode, untracking: PR #5)
- Burrows can be removed (the last one too) and the drive tidied up so only the files stay, in `<root>\BitBurrow files` (#1)
- Scans skip nested burrows and other burrows' sources (#2)
- Close asks: quit, or keep running in the tray; sources are checked for new files every minute, with a tray balloon (#3)
- Removing a source takes its items off the list; new **Stop tracking…** for folders (#4)
- Help button and modal rebuilt to match `design/window-bar.html`: teal hover/open button, 730px modal with the animated 5-step "How it works" tour (`desktop/help.rs`), updated promises, F1/Esc key caps; check and close marks drawn as lines (app fonts lack ✓/✕)
- Project moved from `Documents/ChatGPT/File Backup software BitBurrow` to `Projects/bit-burrow`; old copies deleted; unsaved source-cleanup work committed on branch `source-cleanup`; old preview builds, `dist/`, `dist-launcher/`, root exes and renders removed.
- agentic-sync: 14 fixes, 2 files added (`user-flows.md`, root `AGENTS.md`), 0 open questions (launcher description → todo; source-cleanup branch parked).

## 2026-12-15
- Nav merged into a 40px window bar (logo, Dashboard / Collect files, watcher chip, help button); footer replaced by a 24px status bar
- Help modal (? button or F1) explains what BitBurrow does and what it promises
- Dialogs moved to egui Modal; destructive confirms are red, Enter confirms only safe ones
- Dropping folders shows an overlay; single files are refused with a note instead of failing silently
- Undo toast (Ctrl+Z, 8 s) for tag, reason, collection and move edits; cleared after any scan, copy or load
- Dashboard: 20px margins like Collect, Add backup tooltip, "ready · to review" chips, ready size in the copy action, location menu (Rename, Show in Explorer, Remove)
- Collect: scan-error banner with Retry, new-files banner with Review now, navy selection bar, busy tooltips, Remove source asks first
- File menu: selection header, Back up / Copy N files, tag and collection submenus show ✓ / "k of N"
- New collection: live name check, Create disabled with the reason, Cancel asks before discarding ticked files
- Review fixes: Remove source is no longer styled as destructive and says collected files stay in the catalog (the engine keeps them); "Possible explicit" is not undoable; any new edit drops the older undo; Enter can't confirm a dialog on the frame it opened; nav clicks also ask before discarding a collection; ready size reads "Loading the catalog…" while loading; Ctrl+Shift+Z no longer undoes; New tag refuses commas
- Custom title bar: Windows caption removed (undecorated window, starts maximised); the app bar holds the nav, drag area, double-click maximise, Minimise/Maximise/Close and edge resizing.

## 2026-12-14
- `../docs/refactor-plan.md` now wins over the 2.5 spec; superseded 2.5 ideas moved from `CLAUDE.md` to `proposed.md`. Legacy WPF stays buildable.
- agentic-sync: 14 files added, 2 open questions answered.
- Knowledge files created: `CLAUDE.md` agentic block + `.agentic/` (AGENT, readme, architecture, database-model, glossary, design-system, deployment, integrations, memory, decisions, roadmap, todo, changelog). Loose docs moved to `docs/`.
- Root tidied: old executables, logs and screenshots removed (Recycle Bin).
- Version renumbered to 0.3.0 and released; v3.0.0 and v3.0.0-preview.1 releases and tags deleted.
- Launcher catalog entry and README gained the app description.

## 2026-12-13
- First commit and public repo `SpyridonLaz/bitburrow`; launcher release workflow; BitBurrow added to the Forge catalog.
