<!-- agentic:start (managed by /project-kickoff and /agentic-sync) -->
# BitBurrow

Local, one-way backup and file organization for Windows (Rust + egui desktop over a C# engine), v0.3.0.

Shared knowledge lives in `.agentic/` next to this file. Start at `.agentic/AGENT.md`; it has the reading order, hard rules and build commands. Open questions are in `.agentic/decisions.md` → Open. Long-form plans and the legacy 2.x docs are in `docs/`.

Workspace-wide preferences and lessons: `../../Projects/.agentic/AGENT.md`.
<!-- agentic:end -->

# File Organization — BitBurrow 2.5

Reconstructed from the December 1 project discussion and later filter decisions. This is the working specification for future development.

## Confirmed behavior

Use an external HDD as a one-way archive. Retain deleted sources and older versions. Keep one physical file per accepted copy. All generated data lives under .bitburrow. Back up here uses .bitburrow/Backup/<category> when the source is the root. Separate sources use .bitburrow/Backup/<source>/<category>. Store link snapshots under .bitburrow/Index. Exclude generated and legacy state from recursion. Explorer integration is opt-in per Windows account. Flatten nested files under each category in that source folder. Use numbered suffixes for conflicting content. Categories include Images, Videos, Documents, Software and Generic. Motorcycles and Explicit are dedicated physical exceptions. Existing Files trees remain readable in place.

Run visual classification locally. A one-time model download or offline transfer is allowed. Keep explicit/erotic media out of shared browsing views. Prioritize Explicit over Motorcycles. Hold uncertain or failed recognized media scans, IDs, contracts and exact duplicates for review. Remember decisions by source and SHA-256. Never delete originals during review.

Use SQLite for paths, hashes, tags and decisions. Derive dates from image EXIF where available and preserved modification times otherwise. Browse a ten-year mixed photo/video timeline or filter by type and subject. Selfie and group tags can overlap. People uses those tags. Landscape tagging is manual. Search by date, path, filename and tags.

Generate optional relative symbolic links in timestamped Index snapshots. Each view points to the archived bytes. Removing a generated snapshot removes only the view. Old snapshots are static. Keep the integrated browser usable without symlink privileges.

Use the Storage Analytics layout with a collapsible 14-day transfer chart and backup type distribution. Count newly committed bytes once per physical copy. Keep the resizable preview inside File details, with filename search, reason filters and double-click to open.

Allow review decisions on completed rows during backups. Serialize work on the same source and destination paths. Recheck hashes and the catalog before applying decisions. Keep copying and model inference outside the SQLite statement lock. Tray exit waits for submitted reviews. Scan-only jobs allow manual decisions on Planned and Review files.

## Further proposals

Evaluate semantic search, automatic landscape recognition, perceptual duplicate grouping, persistent per-model confidence history, preview of the entire run and transactional rollback of batches. These remain proposals. No destructive migration of earlier backup trees is authorized.
