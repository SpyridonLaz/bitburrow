# BitBurrow design review

Open BitBurrow.html in a desktop browser. The preview runs offline with sample data. Use Reset demo to remove its saved demo settings. No Windows application or real file watcher is included.

## Try these workflows

1. **Workspace** — Keep the scan active. Choose Review queue and decide what to do with Invoice.pdf. Lakeside walk.mp4 stays busy. The sidebar, search and unrelated rows remain available.
2. **Source files** — Expand Photos and select the Ioannina folder using its checkbox. Choose Add to Favorites. Selecting a folder represents the folder itself as a virtual member.
3. **Collections** — Browse Content, Timeline and Favorites. Select Lake at dusk.jpg to see overlapping memberships. Locate opens the physical tree at the original. Preview layout shows proposed paths without moving files.
4. **Backup archive** — Choose an earlier version and preview recovery to a fresh filename.
5. **Backup plans** — Edit the sample source, destination and daily times. Save demo plan stores preferences in the browser where available. Export sample JSON saves an illustration. It is not a Windows import format.
6. **Activity** — Click Simulate change four times to try an addition, edit, rename and removal. Filter the events or locate an item.
7. **Settings** — Turn off filename privacy and save to see more detailed simulated alerts. Tray and Explorer controls illustrate the proposed preferences only.
8. **Help** — Jump into a workflow without leaving the main window.

Each tab has a PNG reference. notification.png shows an example of a privacy-preserving alert.

## Recommended Windows behavior after approval

**Locks.** Keep sidebar navigation, folder expansion, read-only previews and metadata editing available during scans. Apply an operation lock to the current file, conflicting target or protected group. Display a busy count on ancestors. If a folder action includes a busy member, offer to queue it. Preserve group integrity. Before accepting a queued decision, recheck the file identity and hash. Plan edits should apply to the next job, with the current job using its original settings.

**Storage.** Keep one named configuration per backup plan with stable IDs for source roots, destination repository, watched paths, exclusions, daily times and collection references. Support several plans in the Windows version. The prototype illustrates one. Migrate the current schedule.xml entries and drive profiles once, retaining a recovery copy. Save configuration changes atomically. Resolve removable drives by identity before starting work.

Keep collection IDs, hierarchy, rules, manual membership and version history in the existing SQLite catalog. A collection is a view. Only a physical destination receives backup bytes. Export a readable snapshot for recovery. Never infer a physical move from edits to a virtual path.

**Monitoring.** Watch enabled sources while open or minimized to the tray. Ignore generated repository data and partial writes. Combine repeated events into one summary and wait for writers to finish before hashing. Record old and new paths for renames. Run a reconciliation scan on restart, reconnect or watcher overflow. Treat disconnected roots as unavailable. Preserve existing backups when originals disappear. Keep sensitive paths out of desktop notifications by default.

**Navigation.** Preserve tree expansion, selected rows, filters and scroll position per page. Use inline detail panels for review and recovery. Reserve system dialogs for tasks such as choosing a folder.
