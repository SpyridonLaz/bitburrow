# BitBurrow — Implementation Plan

**Status:** Design and implementation plan; application changes not yet implemented.  
**Scope:** Hybrid storage, virtual organization, collection materialization, protected groups, safe file migration, undo/redo, version history, backup and context-menu consolidation.

## 1. Product direction

BitBurrow is a local-first file organization and backup application. It must allow users to reorganize existing files virtually, review alternative organizational structures, and selectively apply a structure to the real filesystem without losing data or breaking related files.

### Core requirements

- Use a hybrid architecture: ordinary, human-readable files and directories for current content, with separate internal metadata, recovery and version storage.
- Keep source files in their original locations while working in virtual organization mode.
- Allow multiple independent, coexisting hierarchical collections that reference the same files without duplicating them.
- Update collections when files, tags, metadata, classification results or physical locations change, including after rescans and successful migrations.
- Allow applying an entire collection, a branch, or a selection to the actual filesystem only after explicit review and approval.
- Treat selected folders and related file sets as indivisible items during physical organization.
- Support safe undo, redo, historical file restoration and recovery after interruption.
- Keep backup and physical organization conceptually separate. A relocation on one drive is not a backup.
- Preserve the existing BitBurrow direction: Storage Analytics layout with a file-details preview, filename search, classification-reason filters, source/destination management, per-file concurrency control and background operation in the system tray.

### Non-goals

- Using Git as the canonical storage engine for general personal files.
- Making ordinary file access depend on BitBurrow or its database.
- Automatically relocating or deleting originals merely because a scheduled scan discovers a new classification.
- Claiming that every external edit or interrupted multi-file operation is inherently recoverable without the required history, journal and backup data.

## 2. Hybrid storage architecture

Current file contents remain normal files, with their original extensions and readable names. Existing source directories remain in place until the user applies a physical organization plan. The following is an illustrative managed repository layout; the user may select other physical destinations when applying collections.

```text
F:\
├── Existing source folders\
└── .bitburrow\
    ├── Files\
    │   ├── Images\
    │   ├── Videos\
    │   ├── Documents\
    │   └── Software\
    ├── .versions\
    ├── .quarantine\
    ├── .snapshots\
    ├── .journal\
    ├── .manifests\
    ├── .staging\
    ├── .previews\
    └── repository.db
```

- `Files/`: optional default destination for managed, current files. No hash-only filenames for current content.
- `.versions/`: immutable historical content, potentially deduplicated by SHA-256.
- `.quarantine/`: recoverable removed or superseded files, where applicable. Cross-volume source quarantine should ordinarily reside on the original volume.
- `.snapshots/`: virtual and physical state references.
- `.journal/`: durable recovery information for physical transactions.
- `.manifests/`: human-readable, independently recoverable operation and version mappings.
- `.staging/`: incomplete copies and restoration work; preferably on the destination volume when finalizing a move.
- `.previews/`: disposable preview cache, not authoritative data.
- `repository.db`: file registry, collections, tags, classifications, version references and transaction metadata.

Internal repository directories must not be recursively classified or ingested as ordinary source content. Register managed current files explicitly so rescans do not create duplicate registry records. Store a stable repository identifier and resolve volumes independently of drive letters, which may change on removable drives.

**Recovery principle:** Losing the database must not make current files unreadable. Historical content and original paths must also be recoverable through exported manifests and repository metadata backups, provided those recovery materials still exist.

## 3. Two organization modes

### Mode 1 — Virtual organization (default)

Scan and index sources without moving, renaming or deleting source files. Allow the user to build, reorganize and compare collections, categories and subcategories; review proposed classifications; assign tags; inspect previews; search; and undo virtual changes.

Example collections:

```text
Content-based
├── Images
│   ├── People
│   │   ├── Self
│   │   ├── Family
│   │   └── Friends
│   ├── Landscapes
│   └── Motorcycles
├── Software
│   ├── My Projects
│   ├── Downloads
│   └── Games
├── Videos
│   ├── Camera
│   └── Movies
├── Documents
├── Private
└── Uncategorized

Timeline
├── 2024
├── 2025
└── 2026

Personal
├── Favorites
├── Memories
└── Motorcycle Trips
```

### Mode 2 — Apply organization (physical materialization)

A user explicitly selects a collection, branch or item selection and a destination. BitBurrow builds a proposed physical structure, runs a dry run and safety checks, obtains approval, and executes the migration as a journaled transaction.

This is a deliberate operation, not a global switch that allows background classification to move files automatically. Virtual organization remains available after materialization. A collection can be applied again later, using a fresh preview of changes.

## 4. Collections and file identity

### 4.1 Collection model

Collections are independent persistent views, not mutually exclusive folders or fixed physical destinations. Support hierarchical nodes and the following proposed membership types:

| Type | Behavior |
| --- | --- |
| Manual | Explicit user membership |
| Dynamic | Membership computed from tags, metadata, content classification or other rules |
| Hybrid | Computed membership with explicit inclusions and exclusions |

A file may appear in multiple collections or multiple branches of a collection. A physical file need not have a permanently designated primary category. Only an individual materialization operation needs an unambiguous destination for each relocation unit.

Reevaluate affected memberships when a file is discovered, modified, moved or removed; its tags or classifications change; relevant collection rules change; or a scan or physical transaction is reconciled. Preserve user overrides across rescans until explicitly changed. Unavailable volumes must not cause temporary missing files to be mistaken for permanent deletions.

### 4.2 Persistent identity

Assign each logical file a stable internal ID. Do not use its current path or content hash as its sole identity.

- A move changes the current physical location, not the file ID.
- A content modification changes the content fingerprint and, when captured, the version reference.
- Two independent files with identical bytes can retain distinct IDs and metadata.
- External renames and replacements should be reconciled using reliable filesystem identity and other evidence where available; ambiguous cases require review.
- Collection membership references logical file or group IDs rather than fixed physical paths.

Applying a collection must update the file registry and any location-dependent rules, while preserving manual memberships and allowing other collections to reevaluate normally. It must not delete or invalidate a collection merely because another collection has been applied.

### 4.3 Applying overlapping structures

If a file belongs to multiple selected branches, show the competing destinations and require a resolution. If a subsequent collection proposes moving an already organized file elsewhere, show its current and proposed locations. Options include relocate, skip or keep virtual only.

Do not silently pick a winner, duplicate files, or establish permanent collection precedence. A copy/export operation, if added, must be explicitly distinguished from relocation.

## 5. Protected Groups — indivisible content

### 5.1 Concept

Introduce `ProtectedGroup` as a first-class entity. User-facing command: **Treat as single item**. A protected group preserves related content and internal relative paths during organization, regardless of the collection used to initiate an operation.

| Example | What stays together |
| --- | --- |
| Software projects | Source code, `.git`, assets, configuration and dependencies present in the selected tree |
| Games | Executables, libraries, assets and directory structure |
| Portable applications | Application directory and related files |
| Movies | Video, subtitles, artwork, metadata and related files |
| Photography | RAW images and XMP sidecars |
| Virtual machines | Configuration, disk images and related snapshots |
| Multipart archives | All constituent parts |
| User-defined content | Any explicitly protected folder or file set |

Example:

```text
Downloads\Interstellar\
├── Interstellar.mkv
├── Interstellar.en.srt
├── Interstellar.gr.srt
└── cover.jpg
```

The folder appears as one organizational item under `Videos/Movies/Interstellar`, rather than the classifier extracting its subtitles and artwork into separate physical categories.

### 5.2 Group types (proposed)

- **Directory group:** an entire folder and descendants, including empty directories and hidden files. New descendants inherit protection.
- **File bundle:** explicitly related files, such as a movie and its subtitles in a shared Downloads folder, without protecting unrelated neighboring files.
- **Nested group:** a protected group within a larger protected group. An outer protected directory takes precedence during migration.

Use a stable group ID, name, type, member references, root or relative paths, classification metadata, protection state, and versioned membership/manifest information. Prevent ambiguous overlapping groups unless represented as an explicit hierarchy or resolved by the user.

### 5.3 Automatic detection (proposed)

Detect likely groups using conservative heuristics, including `.git`, `composer.json`, `package.json`, game manifests, matching video/SRT names, RAW/XMP pairs and multipart archive patterns. Display the reason, confidence, member count, size and review status. Detection is not proof of completeness or relocatability.

Suspected groups should block potentially destructive extraction until reviewed. Manual decisions must survive rescans. Rejecting a suggestion does not itself relocate files.

### 5.4 Operation policy

| Operation on a member | Default behavior |
| --- | --- |
| Scan, preview, search or tag | Allowed |
| Include in other virtual collections | Allowed |
| Inspect individual file versions | Allowed |
| Physically relocate or delete an individual member through organization | Blocked |
| Physically rename members in bulk | Blocked |
| Remove duplicate members | Blocked |
| Relocate or back up the entire group | Allowed subject to preflight and approval |
| Restore entire group | Allowed subject to recovery availability and conflict checks |
| Undo group relocation | Allowed subject to conflicts and recovery availability |

A photo inside a software project may appear in an image collection, but applying that collection cannot extract the photo. The planner must either skip protected members or propose a clearly identified whole-group operation for explicit approval. It must never silently expand a selection into an unexpected relocation of unrelated files.

Removing protection is explicit and undoable as a virtual action. It must not bypass the ordinary physical-operation safety checks.

### 5.5 Group migration and versioning

- Build a complete manifest of members, directories, paths, fingerprints and supported metadata.
- Lock the entire group against conflicting BitBurrow operations, including jobs targeting individual descendants.
- Check that the manifest is still current immediately before committing. Detect added, removed or modified members and require revalidation when necessary.
- Use a same-volume directory rename where appropriate; otherwise stage and verify the entire directory or bundle before removing any original member.
- Verify every required member and its relative path. A cross-volume copy of 999 out of 1,000 files is a failed group migration; no original member should be removed in that case.
- Journal each underlying step for multi-file bundles; do not claim filesystem-wide atomicity when the operation consists of multiple renames.
- Preserve group-level snapshots and manifests that reference the relevant historical file versions, so a group can be restored to a captured state. For actively modified groups, require a quiescent state or a suitable consistent filesystem snapshot before representing the version as consistent.

Installed games, applications, virtual machines and other externally referenced content may break even if their directory structure survives. Protect active or installed software from automatic relocation and require an explicit compatibility warning/review.

## 6. Safe physical migration

### 6.1 Migration preview and approval

Each application produces an immutable-for-approval migration plan with a unique ID, selected collection scope, destination, source fingerprints, proposed target paths, operation types and identified conflicts.

Show a summary with file/group counts, directory counts, bytes, estimated required temporary space, duplicates, naming conflicts, changed or missing sources, protected groups and unavailable volumes. Offer an inspectable per-item list, exclusions and resolution controls.

Revalidate approved assumptions before execution. If paths, group membership, source contents or other material conditions change, mark affected entries stale and request renewed approval rather than silently executing a materially different plan.

### 6.2 Preflight validation

- Confirm source and destination availability, volume identity, permissions and filesystem capabilities.
- Detect insufficient capacity for staging, version capture and quarantine.
- Detect existing destinations, case-insensitive collisions, reserved names, invalid paths and incompatible metadata.
- Reject self-referential moves, path traversal and destinations inside the source subtree.
- Protect system paths, repository internals, registered exclusions and dependency-sensitive directories.
- Detect symbolic links, junctions, reparse points, hardlinks, sparse files and other special objects; do not blindly traverse or rewrite them. Preserve supported semantics or block the operation for review.
- Check current fingerprints and directory manifests, including whether external applications are actively writing files.
- In strict safety mode, verify an independent recovery copy as required by the configured policy.

### 6.3 Same-volume relocation

Use a native no-overwrite rename when supported and when the source and destination are on the same filesystem volume. Avoid copying unchanged content merely to move its path.

1. Persist the intended operation and original location.
2. Acquire relevant file/group and destination locks.
3. Revalidate source identity, target path and collision conditions.
4. Perform the rename using supported atomic semantics.
5. Reconcile and verify the resulting location, identity, content and expected metadata.
6. Persist the completed operation and update the file registry.

An atomic rename is not the same as a durable multi-file transaction or independent backup. Undo requires that the content still exists and that the original path can be restored safely.

### 6.4 Cross-volume relocation

Do not implement this as a blind OS-level cut-and-paste.

1. Persist intent and recovery paths in the journal before touching the files.
2. Lock the relevant logical files/groups and target paths. Use appropriate OS-level sharing/locking controls where available; otherwise require stable sources or a supported snapshot.
3. Capture a source manifest and content fingerprint.
4. Copy to a unique temporary path on the destination volume.
5. Flush staged content and metadata as supported; independently read/hash the staged copy and compare it with the source.
6. Verify all required files, directory paths, and supported metadata. Fail on omissions or unsupported preservation requirements.
7. Revalidate the source and check that destination paths are still free.
8. Finalize the staged copy without overwriting existing files and durably record destination commitment before source removal.
9. Recheck that the source still matches the approved state; move the original to recoverable quarantine on its own volume when possible.
10. Audit the result, persist completion and update the registry and collections.

If verification fails, the source remains intact. If a source changes or a destination conflict occurs, stop that item or group. If quarantine is unavailable, do not silently substitute permanent deletion. A failed operation may leave a safe duplicate or staged file for recovery rather than risk losing the only copy.

### 6.5 Metadata preservation

Preserve required timestamps, directory structure, attributes, and supported permissions, streams, links and other filesystem-specific metadata. Content hashing alone does not verify these properties. Incompatible target filesystems require an explicit warning and resolution; do not silently discard information.

## 7. Persistent transaction journal and recovery

Use durable write-ahead operation records, separate from ordinary diagnostic logs. SQLite transactions and filesystem operations are not one shared atomic transaction; reconcile real filesystem state with recorded intent after interruptions.

Proposed states:

```text
PENDING → STAGING → VERIFIED → DESTINATION_COMMITTED
        → SOURCE_QUARANTINED (where applicable) → COMPLETED
```

Also support `FAILED`, `CONFLICT`, `NEEDS_RECOVERY` and `ROLLED_BACK`. Same-volume operations can skip inapplicable staging/quarantine states. Persist the source, destination, staging and quarantine paths, expected identity/hash, operation dependencies and state transitions.

On restart, inspect both actual locations and journal records. Recovery must be idempotent and distinguish between completed moves, safe duplicate copies, partial staging and ambiguous/missing data. Never assume a filesystem action succeeded only because the journal says so, nor delete a copy merely because it was not expected.

Allow pause, cancellation at safe checkpoints, resume and rollback. Close the UI without interrupting an active background job. On actual application exit, complete a safe checkpoint or retain sufficient recovery state.

## 8. Undo, redo and version history

### 8.1 Separate histories

| Virtual history | Physical history |
| --- | --- |
| Collection/category creation and restructuring | Physical moves and renames |
| Tag changes and manual classifications | Collection application and group relocation |
| Rule changes and membership overrides | Recoverable deletion and file restoration |
| Group protection changes | Directory creation and migration rollback |

Undoing a virtual rule must not implicitly relocate files. Undoing a physical migration must not delete the collection that generated it. Reevaluate dependent virtual memberships after a physical rollback.

Support individual actions, bulk transactions and migration-level rollback. Undo and redo create new compensating transactions instead of erasing prior history. Reverse dependent steps in a safe order. Do not remove unrelated files or newly populated directories when rolling back a folder creation.

### 8.2 Conflict-aware restoration

Before undoing a move or restoring an older version, compare current state with the expected state. Never overwrite a new file at an old path or discard modifications made after migration. Provide options to skip, choose another destination or preserve both versions. If restoring modified content, capture the current version first when recovery storage is available and verified.

Display whether undo is fully available, partially available, conflicted or unavailable due to expired/missing recovery content.

### 8.3 Immutable file versions

Historical content is never edited in place by BitBurrow. New captured content creates a new version referencing an immutable object. Restoring an old version creates a new current version referencing the old content; it does not erase subsequent history.

Use a content hash for historical deduplication, not logical identity. Keep current files physically readable and separate from historical objects. Do not hardlink mutable current files to immutable version objects. Verify stored objects before restoration and maintain manifests mapping versions to names, paths and hashes.

Version capture must occur before destructive operations under BitBurrow's control. For external edits, an initial baseline and subsequent stable captures can preserve observed versions; filesystem monitoring alone cannot recover every intermediate version or bytes overwritten before capture. Strict historical recovery requires suitable snapshots or controlled write integration where supported.

Retention and garbage collection must be explicit, reference-aware and journaled. Do not remove objects referenced by retained versions, protected-group snapshots, quarantine, active transactions or recovery plans.

## 9. Backup and deletion safety

Keep backup functionality distinct from organizing a source in place.

- **Virtual organization:** references existing files; no independent copy is created.
- **Physical organization:** moves existing files into a chosen readable structure; this is not backup if only one physical copy remains.
- **Backup:** creates and verifies a recoverable copy while preserving the original, preferably on another independent storage device.

Proposed Strict Safety Mode is enabled by default and requires an independently verified recovery copy before a migration permanently removes the only other copy, or before purging protected recovery material under that policy. It should warn clearly about same-drive organization without an independent backup; stricter blocking of all such moves is a policy choice to confirm. A second folder or partition on the same physical disk does not protect against disk failure.

Quarantine retention options (proposed): manual purge, 7, 30 or 90 days. Prefer manual purge by default until the retention policy is explicitly selected. An expired retention period is not sufficient authorization to delete the last recoverable copy; verify applicable safety conditions before purging. Expose capacity and recoverability warnings.

Keep independent backups of repository metadata and recovery manifests, and provide recovery/export instructions that do not require a functioning BitBurrow installation. Do not equate hash verification with protection against future hardware failure.

## 10. Context menus

### 10.1 Windows Explorer shell integration

Remove the redundant standalone **Back up here...** command. Keep the command once, inside the **BitBurrow** submenu. Show only actions applicable to the selected location.

Right-click empty folder space (proposed):

```text
BitBurrow >
    Back up here...
    Open repository
    Manage sources and destinations
```

Right-click a folder (proposed):

```text
BitBurrow >
    Add as source...
    Back up here...
    Treat as single item
    Exclude from scanning
    Open in BitBurrow
```

For a protected folder, replace **Treat as single item** with **Remove group protection** or expose group management. Do not display duplicate BitBurrow actions outside the submenu. Shell integration should call the same application commands and authorization pipeline as the main UI, not implement independent destructive behavior.

### 10.2 In-app folder and group context menu

Ordinary folder:

```text
Open
Open in Explorer
Properties
-------------------------
Add to collection
Manage tags
Reclassify
-------------------------
Treat as single item
Exclude from classification
-------------------------
View history
```

Protected group:

```text
Open
Open in Explorer
Properties
-------------------------
Add to collection
Manage tags
Reclassify group
-------------------------
Manage group
Remove group protection
-------------------------
View history
```

Collection or collection branch:

```text
Open
Rename
Edit rules
Create subcategory
View physical locations
-------------------------
Preview physical structure
Apply collection here...
Apply selected files here...
-------------------------
View application history
Undo last application
```

Exact labels, availability and menu order can be refined during implementation. The user-facing group flag and removal of the duplicate backup command are requirements.

## 11. UI and background behavior

- Retain the selected Storage Analytics layout, with preview inside file details.
- Display virtual and physical paths distinctly. Show group badges, member count, protection reason and review status in lists and details.
- Support filename search, classification-reason filtering (including explicit-content classification), confidence, tags, type, group membership and physical/virtual status. Preserve existing manual classification overrides.
- Provide a collection tree with multiple independent structures and a migration review view with per-file/group conflicts and planned destinations.
- Provide operation history, undo/redo, version browsing, restore controls and visible recovery availability.
- Provide a source/destination management menu in the relevant source/backup folder area.
- Keep BitBurrow running in the system tray after closing its window; an explicit tray **Exit** command terminates it safely.
- Keep twice-daily scheduled backup for configured, authorized backup pairs. Background scans, indexing and classification can run independently. A scheduled backup must not materialize collections, relocate sources, propagate destructive deletions, or purge versions unless a separately approved policy explicitly permits it.
- Use per-file/group locking and a persistent job queue so unrelated operations can continue during scans. Avoid a global scan lock. Serialize conflicting source, group and destination operations; stale scanner observations must not overwrite committed registry state.
- If a repository is disconnected, defer its work safely rather than treating its files as deleted. Resume only after validating repository/volume identity.

## 12. Proposed technical components

Reuse the existing stack and code conventions where possible. The following are logical responsibilities, not a mandatory class or framework naming scheme.

| Component | Responsibility |
| --- | --- |
| FileRegistry | Stable file IDs, locations, metadata and reconciliation |
| CollectionService | Hierarchical manual/dynamic/hybrid views and overrides |
| ClassificationEngine | Tags, proposed classifications, reasons and confidence |
| ProtectedGroupService | Group definitions, discovery, membership and constraints |
| MigrationPlanner | Expand selections, resolve group constraints, detect conflicts and build preview |
| SafetyValidator | Preflight, source revalidation, filesystem and backup checks |
| MigrationExecutor | Journaled same-volume and cross-volume execution |
| LockManager | File, group and destination coordination |
| TransactionJournal | Durable intent and progress; recovery state |
| RecoveryService | Reconciliation, resume, rollback and export |
| VersionStore | Immutable historical objects and group/file manifests |
| UndoRedoService | Compensating virtual and physical transactions |
| BackupService | Independent copy verification and scheduled backups |
| ShellIntegration | Single context-sensitive BitBurrow submenu |
| BackgroundScheduler | Persistent scan, indexing and authorized backup jobs |

SQLite with WAL, FTS5 and SHA-256 historical object identifiers are proposed options subject to compatibility with the actual application and repository filesystem. Avoid opening a WAL database from multiple hosts on an unsupported network filesystem. Test journal durability on supported storage configurations; choose a different database/journal placement if required. Store an independent, consistent metadata backup rather than copying an active database file without its required transaction state.

## 13. Implementation phases

### Phase 0 — Audit existing implementation

- Locate the current source, persistence schema, scanner, backup flow, context-menu installer, tray lifecycle, UI and tests.
- Identify existing data migrations, command IDs, source/destination models and filesystem abstractions.
- Establish a disposable test repository and fixtures. Do not test destructive operations on personal data.
- Confirm target platforms, supported filesystems and backup/recovery guarantees.

### Phase 1 — Registry and virtual organization

- Introduce stable file IDs and location reconciliation.
- Implement hierarchical, coexisting collections and membership evaluation.
- Add tagging, manual overrides, virtual undo and collection snapshots.
- Ensure virtual actions never modify source content or paths.

### Phase 2 — Protected groups and context menus

- Add manual folder protection and group management.
- Enforce group inheritance and prevent member extraction at the service/planner layer, not just the UI.
- Add related-file bundles, nested groups and conservative detection with review.
- Consolidate the Explorer menu and remove any legacy duplicate registrations safely.

### Phase 3 — Recovery foundation and migration dry run

- Implement durable journals, recoverable manifests, locking and job coordination.
- Implement migration planning, destination conflict detection and approval UI.
- Add strict safety validation and group-aware preflight.
- Deliver dry-run functionality before enabling physical execution.

### Phase 4 — Versioning, backup verification and physical execution

- Implement immutable version storage, initial baselines, restore previews and integrity checks.
- Add independent backup verification and quarantine policies.
- Implement same-volume moves, then cross-volume staged copies and group migration.
- Add physical undo/redo, post-migration audit and restart recovery.
- Keep physical execution behind a feature gate until safety tests pass; never ship an active destructive move path without recovery and verification.

### Phase 5 — UI integration and scheduled workflows

- Integrate collection application, history, file previews, group badges and filters into Storage Analytics layout.
- Wire safe scheduler and tray behavior; retain twice-daily authorized backups.
- Expose rescan/reapply previews, recovery warnings and storage usage/retention controls.

### Phase 6 — Reliability and release

- Run fault-injection tests at every journal transition and before/after actual filesystem mutations.
- Test real supported filesystems, removable-drive disconnects, external edits and application crashes.
- Validate upgrades from existing schemas and removal of old shell-menu registrations.
- Publish recovery instructions and enable physical operations only after acceptance criteria pass.

## 14. Acceptance criteria and mandatory tests

| ID | Scenario | Expected result |
| --- | --- | --- |
| A01 | Create or restructure virtual collections | Source files and paths remain untouched |
| A02 | Same file belongs to multiple collections | Independent views update without creating copies |
| A03 | Add a tag, rescan or apply a collection | Relevant dynamic memberships reevaluate; manual overrides survive |
| A04 | Apply only a selected branch | Only approved relocation units are affected |
| A05 | One file has competing destinations | Preview requires resolution; no silent duplicate or overwrite |
| A06 | Protect a software or movie folder | All descendants retain their relative layout |
| A07 | Apply an image collection containing a protected project's image | Individual extraction is blocked; skip or explicit whole-group proposal |
| A08 | Protect movie/SRT bundle in a mixed folder | Related files stay together; unrelated files remain independent |
| A09 | New descendant appears in protected directory | Protection inherited; stale migration plan revalidated |
| A10 | Group cross-volume copy missing one member | No original member removed |
| A11 | Destination hash or metadata validation fails | Original preserved; operation reports failure |
| A12 | Source changes between planning and execution | Stale operation blocked and revalidated |
| A13 | Destination appears after preflight | No overwrite; conflict recorded |
| A14 | Crash after move but before database update | Restart reconciles actual state without duplicate destructive action |
| A15 | Power loss or disconnect during staging | Source preserved or recoverable; partial staging identified |
| A16 | Undo when original path is occupied | Existing file preserved; conflict presented |
| A17 | Undo after destination file was edited | New content not silently discarded; safe resolution required |
| A18 | Restore previous captured version | Correct bytes restored; previous history retained |
| A19 | External edit without captured prior version | No false claim of recoverability |
| A20 | Database loss | Current files readable in Explorer; independent manifests usable when available |
| A21 | Rescan with disconnected source drive | Items marked unavailable, not falsely deleted |
| A22 | Scheduled scan/backup | No unauthorized source relocation or permanent deletion |
| A23 | Scan and migration overlap | Unrelated work proceeds; conflicting file/group operations serialized |
| A24 | Same physical disk used as both locations | Not reported as independent backup |
| A25 | Quarantine expires without verified recovery copy | Strict safety policy prevents unsafe purge |
| A26 | Junction/symlink cycle or self-referential destination | No recursion loop or unintended traversal/move |
| A27 | Explorer context menu after install/upgrade | One BitBurrow submenu; no duplicate standalone Back up here command |
| A28 | Close main application window | Authorized jobs continue in tray; explicit exit is safe |
| A29 | Legacy filenames, case collisions and unsupported metadata | Safe handling or clear preflight rejection |
| A30 | Nested protected groups and concurrent child operations | Outer-group integrity preserved; conflicts serialized |

## 15. Decisions and open questions

### Agreed requirements

- Hybrid readable filesystem plus internal history and recovery storage.
- Virtual organization followed by explicitly applied physical organization.
- Coexisting, continuously updated collections; selective application of collections or branches.
- Ability to flag folders as single items so their contents cannot be physically split by organization.
- Safe relocation, undo and restoration of earlier captured file versions.
- Remove the duplicate backup command from the Explorer context menu.

### Proposed implementation decisions to confirm

- Keep **Back up here...** inside the BitBurrow submenu and remove the standalone command, rather than the reverse.
- Use `ProtectedGroup` internally and **Treat as single item** in the UI.
- Support file bundles, nested groups, automatic group detection and protective handling of unconfirmed detections.
- Separate virtual and physical histories; implement compensating transactions.
- Use SHA-256, whole-file historical deduplication initially, SQLite where appropriate, and independent recovery manifests.
- Default to strict safety and manual quarantine purge; determine whether strict mode blocks every physical move lacking a verified independent backup or only permanent removal of another recoverable copy.
- Do not automatically enforce materialized collection structures. Reapplication is manual by default.
- Use `.bitburrow/Files/` as an illustrative default destination, while allowing user-selected destinations.

### Constraints and limitations

- No application source code was available when drafting this plan. Existing implementation details, compatibility, schema migrations and shell registration changes have not been verified.
- No code, tests, filesystem migrations or shell-menu changes have been performed by this planning document.
- A filesystem rename is not an independent backup; a content hash is not a guarantee of future storage integrity.
- External writes cannot be fully controlled by application-local locks. Historical versions and consistent group snapshots are only guaranteed when the required capture and recovery data exist.
- Multi-file and cross-volume changes are not universally atomic. The safety design depends on staged verification, durable journals, conservative failure behavior and independent recovery copies.
- Preserving folder contents cannot guarantee that relocated installed software continues to work.

**Release gate:** Never enable destructive physical organization on real user files until dry-run, group protection, source revalidation, destination verification, no-overwrite behavior, recovery journaling and undo have passed the mandatory safety tests.
