# BitBurrow refactor 1 — Organize first, back up safely

Session record for 13 December 2026. This is the product brief for the next Windows preview. The [interactive Workspace Preview 3](../design/Workspace-Preview-3.html) is the current design reference. It uses sample files. Its behavior does not establish that the Windows app implements these features.

## Standard desktop build · 14 December 2026

Run `bitburrow.exe` for the Rust + egui desktop. The standard build command is
`.\build.ps1`. The HTML remains the visual reference. The prior WPF binary is
preserved as `bitburrow-before-egui.exe` and can be rebuilt with `.\build.ps1 -Legacy`.

The desktop owns the Dashboard, Collect files tree, split collection picker and
preview controls. A local C# worker uses the existing scanner, models, catalog,
watcher APIs and verified copy routines through private process pipes. Keep
`BitBurrow.Engine.exe` and `Models` alongside the desktop executable.

The checklist below describes the target design. This first desktop build
keeps source deletion disabled. Monitoring covers the active backup while the
app is open. Image previews are supported. Video playback, full edit history
controls, schedules and the legacy Explorer integration remain outside this UI.
Marking Explicit does not relocate previously exported physical copies.

## 1. What problem are we solving?

I copy whole Android folders such as `DCIM` and `Download` onto the root of an external backup HDD. They contain camera media, private material, PDFs, downloaded software and miscellaneous clutter. My Windows Downloads folder has the same problem. I want to see what I have, organize it into sensible folders and subfolders, and browse alternative structures without disturbing the originals. Once I choose a structure, I want a real backup in that structure. Only then should I have the option to reclaim space.

| Frequency | What the interface should make easy |
| --- | --- |
| 90% — routine use | Drop phone folders onto an HDD, clean up Downloads, let BitBurrow scan and categorize, check progress, resolve exceptions and back up ready files. |
| 10% — occasional use, inferred from the session | Refine custom hierarchies, combine selections from other collections, adjust sources and folder rules, inspect verification results and optionally clean up originals. |

The 90% workflow was explicit. The 10% breakdown is a working interpretation. Keep occasional controls accessible without crowding the home screen.

## 2. Dashboard is home

- Start with a clean **Dashboard**. Keep the desktop app's top navigation, square corners and familiar colors. The first gallery of 20 Workspace designs was exploratory. Use the dashboard and Collect Files direction below.
- Show one or two useful graphs. **Storage by backup** compares each backup's copied size and total collection size. **Copy progress** shows the selected backup's file counts with a ring, pie or bar chart. Label bytes and file counts separately.
- Choose a named backup from a dropdown or its storage bar. Update the location, charts, recommendations and action targets together. Keep the selected backup when moving between Dashboard and Collect Files.
- Use the session example as a consistency check. **Backup A** has **2,045 virtually collected**, **2,010 not yet copied** and **35 copied**. Copied items are still collected. A pending item may be ready, held for review or awaiting a separate Explicit backup. Do not equate copied with verified.
- Offer actions based on the selected backup. Show the review queue, back up ready items, open Explicit separately, or indicate everything is copied. Do not advertise cleanup solely because the chart reaches 100%.
- Give **Collect files for [backup]** a prominent shortcut to a dedicated screen. The HTML review file opens directly on Collect Files for design review. The intended application landing page is Dashboard.

## 3. Locations, sources and automatic intake

- A backup has a destination and zero or more explicitly added sources. For first use, default the backup location to the current Windows user's Downloads folder, with generated backup data inside it. Resolve the user's actual Downloads location.
- With no explicit sources, scan the destination itself. This supports dropping folders directly at the root of a backup drive. With explicit sources, scan those roots. Show the destination as a source too when it is included, as in Backup A.
- **Open folder…** launches a native folder picker for any accessible directory or drive. Support repeated additions and multi-folder drag and drop. Do not hardcode a list of phone folders or use source-path text inputs.
- **Sources (n)** shows the selected folders, their full paths and individual removal actions. Removing a source stops future intake from it and preserves existing collected and backed-up items. Removing the last explicit source restores the destination fallback.
- In **Backup A → Default folders**, show `E:\` and `C:\Users\username\Downloads` as two independent, initially collapsed roots. The latter is a sample path. Preserve the full hierarchy under each root, including identically named folders on different drives.
- Automatically scan and virtually categorize new arrivals. Keep **Scan only** available for a manual refresh. Rescans must reconcile existing items, preserve user decisions and avoid double-counting overlapping roots or re-ingesting generated backup data.
- For uncertain classifications, hold the item and send a discreet system tray notification. Clicking it opens the relevant backup and review details inside BitBurrow. Keep sensitive filenames, paths and thumbnails out of notifications. Support review, classification, marking Explicit, excluding or leaving on hold.
- Automatic scanning and virtual organization do not authorize a physical copy, move or deletion. Keep a deliberate backup action in this workflow.

### Folder rules

| Marker inside a folder | Behavior |
| --- | --- |
| `.burrowstandalone` | Treat the folder as one item. Do not scan or categorize its contents individually. Preserve its internal structure and contents together when copying. Provide a folder right-click action to create the marker. |
| `.burrowignore` | Exclude the folder and its subtree from scanning and backup completely. Never include ignored originals in cleanup. |

Recognize manually created markers. A standalone folder still needs a complete, verified copy before any cleanup. The marker is not evidence that the folder is safe for general preview.

## 4. Collect Files must retain the Workspace file tree

**Use the existing hierarchical Workspace list.** A flat filename table loses the source context that matters most here. In the native app, use the existing `Badge.FileColumn("Name", true)` and the ancestor-row behavior in `App.AppendVisible` as the reference. Preserve the following layout and interactions.

1. **Header** — selected backup, destination, source count, folder picker and drop area.
2. **Summary card** — collected, pending, copied, progress, **Scan only** and **Start backup**. Running operations expand this card downward.
3. **Views and filters** — Default folders, Collections and always-visible Explicit. Keep search, matching file/folder counts, expand/collapse all and preview visibility controls. Retain General, Images, Videos, Documents, Software, Generic and Review filtering. Preserve existing native filters and special categories where applicable.
4. **Folders and files** — show expandable root, folder, subfolder and indented file rows in the first column, with chevrons, folder icons, type icons and distinct folder styling. Keep Status, Types/reasons, Size and Tags alongside them. Folder rows summarize copied versus matching files. Searching keeps the ancestors of matches visible. Collapsing a branch does not change backup totals or membership.
5. **Details on the right** — selecting a folder shows its location, file count, copied count and size. Selecting a file shows its preview, status, original location, virtual category, type, size, tags and collection membership. Retain the resizable, hideable preview and relevant item actions. Keep browsing and preview available while operations run.

File locations and virtual assignments are different fields. A virtual edit must never rewrite the displayed original path. Scope every count and search result to the correct backup and view.

## 5. Default, custom collections and virtual editing

### First scan and subsequent scans

- On the first scan of each backup, create a collection named **Default** automatically. It mirrors all original source roots and their nested folders and files, except Explicit items, which belong in their own separate folder. Preserve source identity and relative paths.
- Keep **Default folders** as the source browser and **Collections → Default** as the source-based virtual structure. Default is the read-only baseline. Reflect new scans without creating duplicate Default collections or overwriting custom arrangements.
- Keep independent virtual structures such as **Content** by type, **Timeline** by year, **Favorites** and user-defined branches such as `Personal/Trips`. One file may appear in multiple collections without increasing physical storage or the backup's unique-file count.

### New collection

- Open a split screen with a collection name and **Choose from** selector. Start on Default and allow another existing collection as the source.
- **Folders on the left** show an expandable hierarchy. Selecting a folder for browsing displays its files on the right. Checking it includes its descendants. Use partial checkbox states when only some children are selected.
- **Files on the right** support individual selection, search, selecting matching items and paging for large folders. Keep selections when browsing other folders or switching source collections. Show unique selected count and size, Clear, Cancel and Create collection.
- Preserve the selected relative hierarchy. Deduplicate references by file identity. Exclude Explicit and unresolved items from the picker. Allow creating an empty collection and adding files later. Save the collection and reopen it in the tree.

### Editing

- Right-click an editable folder and choose **Create subfolder**. Show the empty folder immediately. Support nested branches and drag and drop into folders. Keep the original-source mirror intact.
- Example: under **Collections → Content → Software**, create **Installers** and drop `setup.exe` onto it. Its virtual category becomes `Content/Software/Installers`. Its source remains `E:\Download\setup.exe`, its file type remains Software and unrelated memberships remain intact.
- Update the database in the background. Refresh the tree, counts, file details and memberships together. Persist edits across restarts. A failed save must be visible to the user. Protect reserved names and reject duplicate sibling names.
- Keep per-file collection membership controls. A drag within one collection changes that virtual placement without moving the physical file or removing it from independent collections.

### In-app right-click menu and background actions

Right-clicking a selected file retains its multi-selection. Right-clicking another file targets that file. Support Ctrl-click to toggle files and Shift-click for a range. Scope operations to the chosen backup and freeze the target set before starting work. Keep Create subfolder on editable folders.

| Action | Behavior |
| --- | --- |
| Standalone | On an original folder, create the `.burrowstandalone` marker and refresh the tree as one protected item. Remove Standalone reverses the rule. Preserve the whole group during copying. Hold conflicting or sensitive groups for review. A virtual branch alone has no physical folder to mark. |
| Backup | Queue only the selected eligible files or a complete standalone group. Show inline progress, skip or hold unresolved items and verify copies. This does not certify the rest of the backup for cleanup. |
| Tag → | Toggle a listed tag, add a new tag or clear tags on the selection. Persist changes, refresh search and details, and reevaluate affected collection rules. |
| Reason → | Set a manual classification or review reason. Refresh type, routing and collection membership. Sensitive, duplicate and incomplete cases require review. Possible explicit matches go straight into isolation. |
| Rename | Store a **virtual alias in SQLite** against the stable file ID. Preserve the original filename, path and identity. Changing a virtual folder name updates that branch only. |
| Copy to… | Choose a destination, preview the names, create independent copies and verify them. Preserve the selected collection hierarchy. Never overwrite conflicts, remove sources or count an arbitrary export as authorization for cleanup. |
| Mark / Unmark as Explicit | Mark immediately isolates the item and removes ordinary memberships. Confirm before removing isolation. Return unmarked items to Review with previews withheld until the user approves a category. |

**Alias resolution.** The Windows catalog records an `alias` edit using the existing SQLite edit history. Resolve the current alias for display, search, destination previews and physical collection creation. Read bytes from the original location. Write the new physical file using the alias, falling back to the original filename when no alias exists. For example, `E:\Download\setup.exe` with alias `Installer.exe` in Software/Installers yields `Software\Installers\Installer.exe` inside the chosen output structure. Do not silently rename earlier exports. Validate the filename, reject collisions and preserve undo/redo. Do not rename individual members of protected groups.

## 6. Explicit isolation is mandatory

- Always provide a separate **Explicit** category, folder and backup scope, even when empty. Explicit takes precedence over every ordinary classification, including media type, people, motorcycles, tags, duplicates and date-based views.
- Exclude Explicit items from General, source trees, Default, all other category filters, Content, Timeline, Favorites, custom collections, their pickers, ordinary search, preview and ordinary backup operations. The isolated view has its own search. Dashboard aggregate coverage may count each item once without exposing its contents.
- **Mark as Explicit** immediately removes ordinary placements, memberships, previews and search results. Persist that decision across rescans. Keep possible explicit matches isolated pending review. Failed or uncertain sensitive classifications must not produce an ordinary thumbnail.
- Start blurred. Use one **eye / eye-off icon button over the upper-right of the Explicit file preview** with an accessible label and tooltip. No toolbar text toggle or separate blur status text. The setting is global across all Explicit previews, files and backups for the current session. Switching items must not reset it. Restart blurred.
- Use **Back up Explicit** separately. Ordinary backup must never silently include these files. Avoid revealing private names in progress or tray messages. Unblurring changes presentation only.

## 7. Inline operations and physical backup

- **Scan only** expands the current summary card. Do not open a modal for progress. Use the same inline area for copying, verification, completion and cleanup. Keep the file tree visible below.
- Show the phase, current file or privacy-safe placeholder, completed/total files, percentage, progress bar and skip count. Provide **Skip file**, **Pause / Resume** and **Cancel**. Skip applies to the current run. Preserve originals on cancellation. Report held, failed and skipped items clearly.
- Keep the active backup and source set stable during an operation. Permit browsing without changing the job's target. Show the exact scope before applying an action, including ready items hidden by a search or collapsed folder.
- Let the user choose a virtual structure or category and create a **real, independently readable backup copy** using that hierarchy. References and symbolic links alone do not satisfy this action. Keep the original files in place. Never silently flatten a deliberately chosen hierarchy or overwrite conflicting content.
- Preserve existing repository compatibility. Exclude generated `.bitburrow` backup, index and metadata trees and legacy generated state from recursive intake. Keep earlier backups readable and retain older versions. Make same-drive storage visible because it does not protect against that drive failing.

### Optional source cleanup

**Copy → verify integrity → offer cleanup → confirm → recheck → delete only verified originals.** Cleanup is optional, separate and off by default.

1. Require a complete scan of the intended source set and a completed physical copy for every in-scope source file. Check the entire backup, including other categories, collapsed folders, filtered files and the separate Explicit scope. A completed visible branch is insufficient.
2. Verify each stored copy against its original. Use the native application's existing SHA-256 support, reread the destination and record the result against the correct source identity and version. Check standalone groups completely. A matching name, size, reference or catalog flag alone is insufficient.
3. Withhold **Delete source files…** if any file is pending, held, skipped, missing, changed, unreadable, mismatched or unverified, or if a job was cancelled or a source disconnected. Invalidate stale eligibility after changes. Explain what needs attention.
4. When everything qualifies, offer the optional button in the expanded card. Show the backup, source roots, exact scope and count, including Explicit coverage without private filenames. Default to **Keep originals**. Require a separate deliberate confirmation.
5. Immediately before deletion, recheck source identity, contents and the independent destination copy. Abort cleanup on failed preflight. Never delete the only copy, the backup itself, excluded items, ignored files or newly arrived files. Never recursively delete a source root. Process only the confirmed verified originals and report what was retained or removed.

## 8. Preview boundaries and implementation notes

- Keep the current Windows application and previous previews intact. Build subsequent runnable versions side by side. Do not migrate or modify the user's actual archive as part of design review.
- The HTML prototype uses generated file trees, harmless sample artwork and simulated operations. IndexedDB stores virtual edits where supported. The folder picker can supply folder names. The preview does not classify, back up, verify or delete real user files. Its integrity demonstration compares synthetic data in memory.
- The Windows implementation must connect these controls to the local scanner, classifier, SQLite catalog, backup engine, review queue and tray. Use the established Workspace hierarchy and privacy rules. The HTML sample counts, timings, file names and paths are examples.
- The HTML context menu simulates operations and stores virtual edits in IndexedDB. In the separate native alias preview, **Organize** supports SQLite-backed file aliases and verified **Copy to…** for selected files. Selecting a collection branch preserves that branch on export. This does not unlock source migration or implement the full HTML menu in the native Workspace.
- **Recommended safeguards pending final implementation decisions** — if both markers exist, let ignore win. If a standalone group has conflicting exclusions or uncertain sensitive contents, hold it for review. Preserve both roots on name collisions. These edge cases were not explicitly settled in the session.

## 9. Acceptance checklist

- [ ] Fresh setup starts in Downloads. Destination-only intake, arbitrary multi-source intake and repeated rescans work without recursive backups or duplicate counts.
- [ ] Backup A shows 2,045 collected, 2,010 pending and 35 copied. Its two roots expand independently. Searching a nested file retains the full ancestor chain.
- [ ] Both marker rules work, including a standalone folder created from the right-click menu. Automatic intake surfaces uncertain files through a privacy-safe tray notification.
- [ ] First scan creates one Default collection. Rescans reflect original folders, preserve custom edits and exclude Explicit everywhere outside its dedicated view.
- [ ] Build a collection using Camera from Default and individual files from Favorites. Switch sources, select an overlapping item and reopen the saved hierarchy. Count it once.
- [ ] Create Software/Installers, drag in setup.exe, restart and verify the database assignment, unchanged source path and unaffected other memberships.
- [ ] Rename a file virtually. Reopen the catalog, confirm alias search, undo and redo, then create a physical collection copy. Compare SHA-256 with the unchanged original and confirm a conflicting alias cannot overwrite another file.
- [ ] Right-click a multi-selection and check backup scope, tag and reason persistence, standalone grouping, separate verified exports and both directions of Explicit classification.
- [ ] Mark an item Explicit and verify it disappears from every ordinary view, picker, search and copy scope. Check the global eye toggle across backups and the blurred restart state.
- [ ] Exercise scan, pause, skip, resume, cancel, backup and verification inline. Verify that changing the viewed filter cannot silently change the running operation.
- [ ] On disposable fixtures, verify the chosen physical folder structure and bytes. Test cancellation, corruption, missing copies, changed sources, disconnected drives, same-root intake, ignored folders, held items and incomplete Explicit coverage. Every unsafe case must prevent cleanup.
- [ ] Exercise the complete-success path, decline cleanup, then separately confirm it on disposable data. Verify that only the approved originals are removed and every backup remains readable.
