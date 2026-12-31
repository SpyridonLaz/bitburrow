# Glossary

| Term | Meaning |
|---|---|
| Source | A folder the user collects files from. Never modified. |
| Destination | The backup drive/folder. All generated data lives in its `.bitburrow\` folder. |
| Backup | The physical copies under `.bitburrow\Backup`, one per accepted file, flattened per category. |
| Category | Images, Videos, Documents, Software, Generic, plus the dedicated exceptions Motorcycles and Explicit. |
| Explicit | Erotic/explicit media. Isolated from every ordinary view; wins over Motorcycles. |
| Review / Review queue | Files held for a human decision: uncertain or failed classification, scans, IDs, contracts, exact duplicates. |
| Catalog | `catalog.sqlite` at the destination. |
| Collection | A virtual tree of catalog files. **Default** mirrors the source hierarchy; custom ones are user-built. Membership never moves bytes. |
| Alias | A virtual file name stored in the catalog; the real file keeps its name. |
| Standalone folder | A folder kept whole (bypasses media classification). |
| Protected group | Content that must stay together (e.g. a program or project folder) — see `../docs/BitBurrow_PLAN.md` §5. |
| `.burrowignore` | Marker file that excludes a subtree from scanning. |
| `.burrowlink` | Folder in a source where another app asks for the backup state of its files (`integrations.md` → Status files for other apps). |
| Engine | `BitBurrow.Engine.exe`, the C# worker the desktop drives. |
| Legacy app | The WPF app of the 2.x previews (`build.ps1 -Legacy`). |
