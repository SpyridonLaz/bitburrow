# BitBurrow 2.7 Preview 1 · Release assessment

Use the top tabs during a scan. The active source and destination stay fixed until the job finishes. Archive groups copies by original folder. Organize shows indexed source folders and virtual collections. Select a source folder to select its indexed contents.

In Sources & schedules, choose both folders, check Monitor file changes while open and click Save pair. Scheduling is independent. Activity lists up to 500 recent changes for this session. Tray alerts hide filenames by default. Windows can suppress notifications or miss events during bursts. Run a scan to reconcile changes. Monitoring alone does not copy files.

In Workspace, choose Backup coverage, Recent changes, Scan progress or Transfer history on the left. Scan progress opens automatically until you choose a view. Use Group by on the right to compare sizes by type, reason, tag, status, source folder or extension. Coverage reflects catalog records. Verify important copies before relying on them.

236 checks passed on disposable data. Optional symbolic-link export lacked Windows permission. Notification delivery on the desktop still needs manual verification.

## Recovery carried forward from 2.6

Preview 2 added single-file recovery from a trusted version manifest without catalog capture records. Verified single-file staging jobs can resume with explicit confirmation. The fixture suite checks wrong hashes, occupied targets, path traversal and manifests outside the repository. Group jobs and incomplete stages still require review.

**Physical organization remains locked.** The app can index, preview, capture and restore to new names. It cannot apply a relocation to a real archive. The test runner alone includes a relocation prototype constrained to a disposable temporary folder.

## What changed

The baseline is the local release25 Windows x64 WPF source. The build uses Framework csc, Windows Runtime media APIs and Windows SQLite. The new schema adds registry, repository, edits, captures and journal tables. Existing items, history, transfer counters, drive profiles and the legacy import path remain in place. The backup layout stays readable under .bitburrow\Backup. The new registry is populated on scan or backup. Reopening an old catalog alone does not reconstruct source identity.

Existing per-file locking now understands ancestor paths. The virtual library shares scan and review results with existing backup jobs. Protection governs organization. The ordinary backup engine retains its category layout. Use a group snapshot for a tree-preserving recovery copy. The tray and two daily schedule slots use the existing lifecycle and saved pairs. There is no general resumable background queue for every operation.

## Verification against the plan

Each entry describes the extent of verification. A fixture result covers only the named behavior.

| IDs | What the suite exercises | Remaining work |
| --- | --- | --- |
| A01–A03 | Virtual indexing, identity, rename, memberships, rules, exclusion, tags, undo/redo and WPF controls | External replacements and ambiguous identities need a reconciliation UI. Detection runs on scan or refresh. |
| A04–A05 | Selection and branch previews, competing routes, export, isolated move preserving other views | Production approval, per-route conflict choices and bulk execution remain locked. |
| A06–A09 | Folder inheritance, nesting, blocking extraction, project and subtitle suggestions, bundle recovery, changed membership | Whole-group migration and compatibility review for installed programs remain open. |
| A10–A13 | Missing group object, staged corruption, changed source, late target, no overwrite | Group restore and simulated staging do not qualify real cross-volume relocation. |
| A14–A15 | Injected interruption, reopen, repeat reconciliation and retained staging | Exercise real power loss, removable-drive disconnect and faults at every transition. |
| A16–A17 | Compensating trial moves, redo, occupied path, edited destination and restore conflicts | Multi-item physical undo and conflict resolution are unavailable in the app. |
| A18–A20 | Distinct versions, verified restore, corrupted objects, retained history and readable XML mappings | Exercise complete database loss and reconstruction on separate media. |
| A21–A22 | Unavailable paths, drive identity, two daily slots, real fixture backup, retained originals | Validate device swaps on hardware and queue recovery during disconnection. |
| A23–A24 | Concurrent unrelated operations, group locks and conservative backup warning | No physical disk independence certification. |
| A25 | No automatic purge exists | Any future purge policy needs retention and recovery tests. |
| A26–A27 | Reserved path and nested root rejection, Explorer command quoting | Junction cycles, shell install and upgrade on a real Windows profile need dedicated checks. Optional symbolic-link export could not run with the available Windows permissions. |
| A28 | Tray close, restore, exit menu and cancellation behavior | Exercise long jobs across real shutdown and restart. |
| A29–A30 | Invalid names, case collisions, nested protection and conflicting child locks | Full path length, ACLs, alternate streams, unsupported metadata and group migration remain unqualified. |

## Storage and recovery boundaries

The registry uses GUIDs, with file identity evidence from a Windows file handle. Storage devices can have different identifier semantics. Replaced entries are withheld from normal browsing when identity changes. The planner is advisory. Its space estimate is for one full staged copy. It does not certify target permissions, physical device independence, volume capabilities or full metadata fidelity.

Version capture and recovery preserve file content. Group recovery additionally preserves tree paths, empty directories and recorded file modification times. An automatic baseline before arbitrary external edits is unavailable. Byte-level verification cannot prove an application will work after restoration. There is no automatic garbage collection, quarantine expiry or silent conflict resolution. Review pending copies and preserve all evidence if a device disconnects. See ORGANIZE.md for recovery steps.
