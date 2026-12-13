# BitBurrow 2.7 Preview 1

Windows x64 • Built from the BitBurrow 2.5 release source

Use the top tabs during a scan. The active source and destination stay fixed until the job finishes. Archive groups copies by original folder. Organize shows indexed source folders and virtual collections. Select a source folder to select its indexed contents.

In Sources & schedules, choose both folders, check Monitor file changes while open and click Save pair. Scheduling is independent. Activity lists up to 500 recent changes for this session. Tray alerts hide filenames by default. Windows can suppress notifications or miss events during bursts. Run a scan to reconcile changes. Monitoring alone does not copy files.

In Workspace, choose Backup coverage, Recent changes, Scan progress or Transfer history on the left. Scan progress opens automatically until you choose a view. Use Group by on the right to compare sizes by type, reason, tag, status, source folder or extension. Coverage reflects catalog records. Verify important copies before relying on them.

## Start with a disposable folder

1. Close any running 2.5 instance from the tray. Both versions use the same single-instance channel. The preview also reads existing schedule settings, so authorized backups can still run when you launch it.
2. Start bitburrow.exe. Choose a source and an empty, separate repository folder. Select **Scan only**. BitBurrow writes its catalog under the repository's .bitburrow directory. If you choose the same root for both locations, it also initializes the repository there. A virtual scan does not copy file contents.
3. Choose **Organize**. The tree starts with Content and Timeline. The timeline uses the file's last modification year in UTC. Select a row to see its physical location and all virtual branches. The search box matches paths, types, tags and group status. Refresh reloads the catalog. Run Scan only again to detect changes on disk.
4. Type Personal/Trips in the branch field and click **Include**. To build a second view, type a different branch and repeat. Enter a tag next to **Add tag**, then use **Match tag or type** to add matching items to a branch. **Exclude** overrides matching rules. **Include** reverses the exclusion. To rename or move a custom branch, select it, edit its path and choose **Move branch**.
5. Use **Undo** and **Redo** for virtual changes. **Save structure** writes a readable XML snapshot and a consistent SQLite copy in .bitburrow\.snapshots. The database can include sensitive paths and review decisions. Protect all copies of the repository.

Held, skipped and explicit files are excluded from this library. The main screen still offers review during normal backup. The preview uses the existing media models. Without them, recognized media can be held for review. Existing 2.5 backups remain accessible in Archive. Rescan their sources to populate Organize.

## Protect related files

Select **Treat folder as single item** or right-click a member and protect its containing folder. The outermost protected folder controls nested paths. New descendants inherit protection. Select neighboring files and click **Bundle selection** to link only those files. Suggestions based on project markers and companion filenames require review. Protection blocks individual relocation proposals. Removing protection or dissolving a bundle is undoable.

Explorer integration remains optional. Reapply it through **Drive & Explorer** by turning it off and on to replace an older registration. The submenu contains **Back up here** once. **Treat as single item** uses the default repository and requests confirmation. Explorer may forward the request to an already-running instance.

## Preview a layout

Select a tree branch and choose **Preview destination**. **Preview selection** uses the highlighted rows. **Preview entire branch** includes the full branch even when search hides some results. All items can produce several routes per file. Select one narrower branch to resolve competing paths or exclude unwanted memberships. The migration screen flags protected members, stale data and collisions. A saved preview is a non-executable XML report.

**Apply is disabled.** The Windows app contains no source relocation executor. TrialMigration.cs is compiled only into the test runner and restricted to disposable fixtures. Simulated staged copies do not prove physical cross-volume safety. Existing scheduled backups still make independent copies of accepted files using 2.5's category layout. Use **Capture group** to preserve a protected tree's relative paths and empty folders.

## Save and recover content

- Before editing a file, choose **Capture version**. A scan alone cannot recover earlier bytes. Each distinct captured SHA-256 object lives under .bitburrow\.versions. BitBurrow never edits an object in place. These are ordinary files that other programs could damage.
- For a protected group, close programs writing to it, select a member and use **Capture group**. The app checks membership and rereads the files. Missing, held, unsupported or unindexed members can prevent capture. This does not provide an atomic filesystem snapshot.
- Choose **Versions** and select a record. A path match refers to an existing backup that may have come from an earlier file with the same name. Choose **Restore as new file**. An existing destination blocks restoration. On the Recovery tab, **Restore group manifest** stages all members from a trusted group XML file before publishing a new directory. No original is deleted. This recovers bytes and paths, without a guarantee of application compatibility, permissions or alternate data streams.
- If interrupted, open **Recovery → Inspect unfinished copies**. Select a verified single-file job and choose **Verify and resume selected file**. Confirm its destination. BitBurrow checks the staged hash again and refuses occupied destinations. Incomplete staging and group jobs require manual review. Preserve both the target and staging paths. No automatic purge runs.
- If version records are missing, use **Recovery → Open file manifest** and choose a trusted version XML in this repository. Check the displayed name and date, then choose **Restore as new file**. If the catalog itself is missing, Organize offers to create a fresh catalog. This does not rebuild your collections. Preserve the repository before recovery.
- Without the catalog, the XML files under .bitburrow\.manifests record paths and hashes. Copy the corresponding .versions object to a fresh location using its original extension. Compare its SHA-256 with the manifest using Get-FileHash. For a group, use each relative path in the group manifest under a new folder. Never overwrite the remaining repository during recovery.

Keep a second verified copy of the repository, including its manifests and metadata, on a separate physical device. Multiple directories or partitions on the same device share a failure risk.

## Build and verification

Run .\build.ps1 under PowerShell on Windows with .NET Framework 4.x and the Windows Runtime metadata installed. Run .\build.ps1 -Tests for the test runner. Use a short writable temporary path for legacy .NET path limits. The media tests need Windows Runtime access. No real archive, shell registration or removable drive is required for the fixture suite.

See BitBurrow_PLAN.md for the requested design and RELEASE.md for the remaining release gates.
