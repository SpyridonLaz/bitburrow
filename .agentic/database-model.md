# Database model

One SQLite file per destination: `<destination>\.bitburrow\catalog.sqlite`. It is the source of truth for paths, hashes, tags and review decisions. Local and unencrypted.

Tables are created in code (no migration files):

| Table | Created in | Holds |
|---|---|---|
| `items` | `src/Catalog.cs:146` | One row per scanned/backed-up file: paths, SHA-256, category, status, dates |
| `profiles` | `src/Catalog.cs:152` | Drive profiles |
| `repository` | `src/Catalog.cs:153` | Version repository objects |
| `history`, `sizes`, `backup_details`, `transfers` | `src/Catalog.cs:155–158` | Run history, size stats, per-backup details, transfer counters (analytics) |
| `registry` | `src/Catalog.cs:160` | File identity (GUIDs + Windows file-handle evidence) |
| `captures`, `journal`, `edits` | `src/Catalog.cs:163–165` | Version captures, operation journal, virtual edits (undo/redo) |
| `landscapes` | `src/Archive.cs:41` | Manual landscape tags |
| `relocations` | `src/TrialMigration.cs:24` | Trial-migration records (`#if TEST`, never in the shipped engine) |
| `desktop_rejected`, `desktop_skipped` | `desktop/Engine.cs` (`Tables`) | Files the last scan couldn't take, and those of them the user skipped or excluded (the minute check doesn't try these again) |
| `desktop_checked` | `desktop/Engine.cs` (`Tables`) | Video check scores by SHA-256: rules version (`FrameSearch.Rules`), level, explicit and motorcycle scores, people flags. No names or paths; written as each video finishes |
| `desktop_files`, `desktop_folders`, `desktop_private`, `desktop_decisions` | `desktop/Engine.cs:369–372` | Data used by the egui desktop: collected files (path + JSON payload of `Entry`, Engine.cs:13-19), user folders, hashes of Explicit files, manual decisions by identity + hash |

⚠ `src/Backup.cs:375` queries a `routed` name that no `CREATE TABLE` defines — check whether it is a view or alias before relying on it.

⚠ TBD: column-level detail — read the `CREATE TABLE` statements at the lines above when needed rather than copying them here.
