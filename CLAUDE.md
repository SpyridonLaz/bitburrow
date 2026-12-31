<!-- agentic:start (managed by /project-kickoff and /agentic-sync) -->
# BitBurrow

Local, one-way backup and file organization for Windows (Rust + egui desktop over a C# engine), v0.10.0.

Shared knowledge lives in `.agentic/` next to this file. Start at `.agentic/AGENT.md`; it has the reading order, hard rules and build commands. Open questions are in `.agentic/decisions.md` → Open. Long-form plans and the legacy 2.x docs are in `docs/`.

Codex and other agents enter through `AGENTS.md` (same pointers). Workspace-wide preferences and lessons: `../.agentic/AGENT.md`.
<!-- agentic:end -->

# File Organization — BitBurrow 2.5

Reconstructed from the December 1 project discussion and later filter decisions. These are the standing safety, archive-layout and review rules.

## Confirmed behavior

Use an external HDD as a one-way archive. Retain deleted sources and older versions. Keep one physical file per accepted copy. All generated data lives under .bitburrow. Back up here uses .bitburrow/Backup/<category> when the source is the root. Separate sources use .bitburrow/Backup/<source>/<category>. Exclude generated and legacy state from recursion. Flatten nested files under each category in that source folder. Use numbered suffixes for conflicting content. Categories include Images, Videos, Documents, Software and Generic. Motorcycles and Explicit are dedicated physical exceptions. Existing Files trees remain readable in place.

Run visual classification locally. A one-time model download or offline transfer is allowed. Keep explicit/erotic media out of shared browsing views. Prioritize Explicit over Motorcycles. Hold uncertain or failed recognized media scans, IDs, contracts and exact duplicates for review. Remember decisions by source and SHA-256. Never delete originals during review.

Use SQLite for paths, hashes, tags and decisions. Derive dates from image EXIF where available and preserved modification times otherwise. Search by date, path, filename and tags. Count newly committed bytes once per physical copy.

Allow review decisions on completed rows during backups. Serialize work on the same source and destination paths. Recheck hashes and the catalog before applying decisions. Keep copying and model inference outside the SQLite statement lock. Scan-only jobs allow manual decisions on Planned and Review files.

## Proposals and precedence

Where this file and `docs/refactor-plan.md` disagree on screens and flows, the refactor plan wins. Superseded 2.5 ideas and future proposals are kept in `.agentic/proposed.md`. No destructive migration of earlier backup trees is authorized.


## Agent skills

### Issue tracker

Issues live in GitHub Issues on SpyridonLaz/bitburrow (gh CLI). See `docs/agents/issue-tracker.md`.

### Triage labels

Default five labels: needs-triage, needs-info, ready-for-agent, ready-for-human, wontfix. See `docs/agents/triage-labels.md`.

### Domain docs

Single-context, kept in the existing `.agentic/glossary.md` and `.agentic/decisions.md` (no root GLOSSARY.md, no docs/adr/). See `docs/agents/domain.md`.
