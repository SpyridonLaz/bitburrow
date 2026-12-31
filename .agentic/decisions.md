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
| 2026-12-15 | Undo covers only the latest catalog edit (not Explicit marking or "Possible explicit") and is dropped by any later edit, scan, copy or load | An old snapshot must not overwrite a newer catalog; the engine refuses to un-isolate Explicit files |
| 2026-12-15 | Enter confirms only non-destructive dialogs | Avoid accidental removals |
| 2026-12-15 | Remove source is a safe (non-red) action | Nothing on disk changes; only watching and listing stop |
| Windows title bar above the app bar | Undecorated window; the app bar is the title bar (GitForge style), own caption buttons and resize edges. Chrome is blocked while a dialog is open, like a native modal |
| 2026-12-15 | Tag/collection toggles: ticked for all → remove from all, else add to the rest | Matches the mock's ✓ / "k of N" states |
| 2026-12-16 | Remove location works for the last location too. By default it also removes the burrow from the drive: `.bitburrow\Backup` moves to `<root>\BitBurrow files` (`.versions` to `…\Older versions`), then only BitBurrow's own state goes (catalog, drive.id, .snapshots, .manifests, Index links, reserved .part files). Unknown files stay. A missing drive only drops the entry | User request (#1): "remove a burrow safely and only leave the files there". Copies and originals are never deleted |
| 2026-12-16 | A scan skips, as a whole, any subfolder that is another burrow's root (holds `.bitburrow`) or another burrow's root or source; a source shared with another burrow, or containing one of ours, stays | User request (#2) |
| 2026-12-16 | Removing a source, or **Stop tracking…** on a folder, takes its items off the list; decisions stay in `desktop_decisions` for a later re-add. Stop tracking inside a source writes an empty `.burrowignore` | User request (#4) |
| 2026-12-16 | Closing asks: quit, or keep running in the tray (remember the choice; Shift while closing asks again). While running, a light `probe` checks the sources every minute, and new files trigger a scan plus a balloon when the window isn't in front | User request (#3); a full scan every minute would re-hash and classify everything |
| 2026-12-16 | Cleanup keeps originals that have named data streams (other than Zone.Identifier) instead of backing streams up; a cleaned Explicit file may leave Explicit directly (Review sends it to its usual category); cleanup deletes files only, never folders | User choice |
| 2026-12-16 | Same-named standalone folders get separate backup folders ("Name", "Name (1)"); changed files are backed up under the next numbered name, never overwriting older copies | User choice (CR-19); CLAUDE.md numbered suffixes |
| 2026-12-22 | A backed-up file whose original is gone stays listed ("Backup only") and can be restored; a renamed or moved original takes over its copy instead (standalone folders excepted). If it was on hold or had changed, its newest backed-up version is what stays listed (the next older one if that copy is missing or damaged when the deletion is found; a copy that is only unreadable counts as fine). A scan never drops such an entry because its copy is missing, damaged or unreadable; Restore reports that. Files on a source that can't be found keep their last state and never count as deleted | User request ("Fix safety first") |
| 2026-12-22 | A backup continues past files that fail and reports them; it stops only for a full or disconnected drive, Cancel, or a selection that no longer matches the catalog. Cleanup still stops at the first failure and refuses to run with a source missing | User request ("Fix safety first") |
| 2026-12-22 | Held files still get no preview. So does a "Backup only" entry that was unmarked as Explicit, or on hold when its original went, until the user approves a category (`withheld`). In doubt about an older version, it asks again. For a video preview the original is checked by size, identity and date, and a backup copy by size, not by hash: hashing a long video for one frame would keep the app busy | `docs/refactor-plan.md` §6; user report that previews don't work |
| (spec) | Physical organization / migration of real archives stays locked | `../CLAUDE.md`: no destructive migration authorized |
| 2026-12-24 | Releases come only from `main`: merge first, then tag. The release build refuses any other tag, previews included | User request, after 0.9.0 was tagged on a branch before its merge |
| 2026-12-24 | Videos are checked by a coarse-to-fine search with a frame limit that grows slowly with length; the setting is Quick / Balanced (default) / Thorough. Accepted: in Quick and Balanced a short explicit scene in a long video is missed more often than at one frame every 5 seconds. A pure binary search can't work: a clean frame doesn't say which side a scene is on | User choice; full coverage of a 2-hour video took 1440 frames |
| 2026-12-24 | Video frames come from one Media Foundation reader that stays open, at full size, with MediaComposition as fallback. Smaller frames were tried and dropped: hardly faster, and they moved scores by up to 0.15 | Measured: opening the video again for every frame cost more than all the models; the new frames are also closer to the original colours |
| 2026-12-24 | Automatic scans are quick (only files whose size, modified time, identity or group changed); the user's own Scan reads everything. An edit that keeps size and modified time waits for a full scan. Backup and cleanup re-hash anyway | User request: check for changed files every minute and handle only those |
| 2026-12-24 | Changes are scanned first, then a Windows notification (a banner when the window is in front) offers **Show results** and **Back up**, which copies only the changes without asking again. Counts only: no names, and never the word Explicit | User request |
| 2026-12-24 | A file the user marked Explicit or put on hold keeps that when its contents change; another file that takes an Explicit file's name waits in Review | Skeptic V-7: automatic scans and the notification's **Back up** would otherwise release it unseen |
| 2026-12-24 | Double-click and **Open File** open the source file, or the real backup copy when the source is gone, in every view including Collections. Opening or showing a copy first marks that copy read-only, because a changed copy can't be restored; restored files are not read-only. Programs, scripts and shortcuts are only selected in Explorer. An Explicit file opens only with previews switched on, a held file opens | User decision, replaces the same-day rule that a "Backup only" file had to be restored first |
| 2026-12-30 | Other apps get the backup state of their files from a small status file in the source (`.burrowlink`), only when they ask for it by creating that folder. No access to the catalog or engine, no network, no names or categories; Explicit looks like any file that needs attention | User approved the connection with Candy Snatcher. The catalog takes one user at a time and doesn't wait, so a second reader could make a backup fail |
| 2026-12-30 | A status file says "backed up" only when the copy is on the backup drive with its full size; the contents are not read again. A status file that can't be kept right is deleted | Skeptic R-71: the catalog alone still said "backed up" after the copy was deleted. Reading every copy again after each task would be far too slow |

## Superseded
| Was | Replaced by |
|---|---|
| 2026-12-23 Seconds per video frame as a setting (1 to 30, default 5) | 2026-12-24 Quick / Balanced / Thorough. Still true: files flagged once stay Explicit by hash (`desktop_private`) |
| 2026-12-16 New files trigger a full scan plus a balloon | 2026-12-24 quick scan, then a notification with buttons |
| 2026-12-15 Remove location needs ≥2 locations and only drops the profile entry | 2026-12-16 Remove location for the last one too, with optional burrow removal that keeps the files |
| 2026-12-15 A removed source's items stay in the list | 2026-12-16 Removing a source or Stop tracking takes its items off the list |
| Version "3.0.0-preview.1" / "3.0.0" | 0.3.0 |
| 2.5 Index snapshots, Explorer integration, Analytics layout, timeline, People/landscape tags, tray exit | Refactor plan (ideas kept in `proposed.md`) |
| WPF dashboard as the main UI | egui desktop (WPF kept as `-Legacy`) |
