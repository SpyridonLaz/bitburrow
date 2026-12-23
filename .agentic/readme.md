# BitBurrow

Local, one-way backup and file organization for Windows: verified copies, categories, a review queue and a searchable catalog.

## Goal
Archive personal files to an external drive without ever losing an original, then find them again by date, type, subject or tag.
**Success looks like:** every accepted file has exactly one verified physical copy under `.bitburrow\Backup`, nothing was deleted, and any file can be found from the catalog in seconds.

## Who it's for
One person (the owner) backing up a personal Windows PC — photos, videos, documents, installers — to an external HDD. Distributed through Forge.

## Scope
| Item | What it does | Priority |
|---|---|---|
| Collect files | Pick source folders (or the destination itself) and scan them | must |
| Backup | Copy new/changed files into `.bitburrow\Backup\<category>`, verify SHA-256, keep originals | must |
| Classification | Local ONNX models flag Explicit and Motorcycles; uncertain items go to review | must |
| Review queue | Decide on uncertain media, scans, IDs, contracts and duplicates; decisions remembered by source + SHA-256 | must |
| Collections | Default (source hierarchy) and custom virtual collections, aliases, tags | must |
| Catalog search | Search by date, path, filename, tag; Timeline collection by year | must |
| Monitoring | Rescan when sources change while the app is open | should |
| Copy to… | Export a verified independent copy of a selection | should |
| Restore | Put verified copies back, also for deleted originals; never overwrites | must |
| Physical organization / migration | Apply a virtual structure to real files | later — locked (`../docs/BitBurrow_PLAN.md`) |

**Parked:** see `proposed.md`.
**Out of scope:** cloud sync, encryption of the catalog, deleting originals automatically.

## Status
Version 0.8.0, not tagged or released yet; latest release 0.7.0 (tags v0.3.0, v0.4.0, v0.5.0, v0.5.1, v0.5.2, v0.6.0, v0.7.0) — Rust + egui desktop over the C# engine; released on GitHub (`SpyridonLaz/bitburrow`) and listed in the Forge catalog. Earlier history: WPF previews (up to 0.27) (see `../docs/`).
