# BitBurrow 0.7.0

**Windows x64**

BitBurrow is a local, one-way backup tool for Windows. It scans source folders, copies new and changed files to an external drive or folder under `.bitburrow\Backup`, and verifies every copy with SHA-256. Originals are never deleted, and deleted sources and older versions are kept. Files are sorted into categories (Images, Videos, Documents, Software, Generic), with on-device media classification, and uncertain items, scans, IDs, contracts and duplicates are held for review. A local SQLite catalog lets you search by date, path, filename and tag, browse a photo/video timeline, build virtual collections and see storage analytics. Nothing leaves your computer.

## Running

Run `bitburrow.exe` to open the Rust + egui dashboard. Keep `BitBurrow.Engine.exe` and the `Models` folder beside it. The C# worker handles local scanning, media classification, SQLite, Windows folder selection, monitoring and verified copies.

1. Select the destination on **Dashboard** or use **Add backup**. Downloads is the default.
2. Open **Collect files**. Drop source folders or choose **Open folder**. **Scan only** uses the destination itself when the source list is empty. Source changes can trigger a rescan of the current backup while the app is open.
3. Use **Collections > Default** for the source hierarchy, or create a collection from the two-pane picker. Right-click a file to edit its alias or classification.
4. Review the copy scope. **Start backup** writes into `.bitburrow\Backup` at the destination. **Copy to** exports an independent copy to a chosen folder. The worker checks SHA-256 and retains originals. A copy on the same drive will not protect you against drive failure. Scan again to recheck cached status. Files that could not be copied are listed with the reason; the rest are still backed up.
5. To get files back, right-click them and choose **Restore**. They go to their original folders or to a folder you pick, and nothing is overwritten.

## Explicit content

Explicit is separate. Its eye button affects all Explicit image previews for this session. Marking a file isolates it in the current catalog. Check old physical copies separately. Automatic detection can miss material. Standalone folders bypass media classification. Use `.burrowignore` to exclude a subtree.

Catalog metadata and files are local and unencrypted. This preview does not delete originals. Background monitoring runs for the active backup while open.

## Developer build

Build from the project directory with `.\build.ps1` (Rust toolchain and cached dependencies required). Use `.\build.ps1 -Legacy` for the WPF app. The first desktop build preserves the previous executable as `bitburrow-before-egui.exe`.

---

# Legacy documentation: BitBurrow 0.27

**Windows x64.** Read `docs\ORGANIZE.md` for the new features, release limits and recovery steps.

Use the top tabs during a scan. The active source and destination stay fixed until the job finishes. **Archive** groups copies by original folder. **Organize** shows indexed source folders and virtual collections. Select a source folder to select its indexed contents.

In **Sources & schedules**, choose both folders, check **Monitor file changes while open** and click **Save pair**. Scheduling is independent. **Activity** lists up to 500 recent changes for this session. Tray alerts hide filenames by default. Windows can suppress notifications or miss events during bursts. Run a scan to reconcile changes. Monitoring alone does not copy files.

In **Workspace**, choose **Backup coverage**, **Recent changes**, **Scan progress** or **Transfer history** on the left. Scan progress opens automatically until you choose a view. Use **Group by** on the right to compare sizes by type, reason, tag, status, source folder or extension. Coverage reflects catalog records. Verify important copies before relying on them.

Select a file to see its preview and paths in **File details**. Drag the divider to resize or use **Hide preview**. Double-click a row or thumbnail to open supported files. Windows thumbnail support varies by format and codec.

## Live review

Start a normal backup and open **Review** as soon as the first result appears. You can inspect, copy or skip completed rows while later files are scanned. Each submitted row shows *Processing*. Other rows remain available.

Two review workers can run alongside the scanner. Extra decisions wait their turn. **Stop** cancels scanning. Already submitted decisions finish before another batch starts or the app exits. **Scan only** allows manual copy and exclusion on Ready and Review files.

The app rechecks the SHA-256 hash before applying a decision. A changed source needs a new scan. A competing decision for the same source version reuses the first completed decision.

Extract to a permanent writable folder. Keep `Models` beside `bitburrow.exe`. If upgrading, exit the previous app and refresh existing Explorer commands by disabling and re-enabling integration in **Drive & Explorer**.

## Sources & schedules

Choose both folders, check **Enable scheduled backups** and click **Save pair**. Both daily times apply to all scheduled pairs. Defaults are 09:00 and 21:00. This list is separate from the drive's manual **Back up all** profiles.

Schedules and last results live in `%LOCALAPPDATA%\BitBurrow\schedule.xml`. Review the **Result** column. Load a pair and start a manual backup to handle pending decisions. Destination IDs help handle changes in drive letters. Source folders on other drives use absolute paths. After sleep or a missed slot the most recent due run is picked up once. Offline destinations retry after five minutes. Jobs run sequentially.

Close the window to keep backing up in the tray. Double-click its icon to restore it. Right-click > **Close BitBurrow** to quit. Restart the app after signing into Windows. The app does not set a Windows startup entry.

Filename search matches substrings including extensions. The **Explicit** tab includes assigned files and possible matches. **Possible explicit** narrows it to flagged matches. **Clear** resets the filters and tab. The Type chart counts backups assigned to Explicit in their own category.

## One-click organization

1. Open **Drive & Explorer** and enable the current-user Explorer menu.
2. Open the drive root in File Explorer, for example `F:\`.
3. Right-click empty space and choose **BitBurrow > Back up here**. On Windows 11 check **Show more options**. The in-app **Back up here** button does the same job for the root selected under Drive & Explorer.

This registers the selected location as both source and default destination. Copies go to `F:\.bitburrow\Backup\<category>\<file>`. Ordinary folders called `Backup` and `Index` are included in scanning. Generated `.bitburrow` trees, old `.stillport` trees, the recycle bin and System Volume Information are excluded. The originals remain. Allow room for independent copies. A drive failure can destroy both sets of files.

## Separate source

Initialize a root under **Drive & Explorer**. Right-click a source folder and select **bitburrow > Add as backup source** or **Start backup**. A Downloads source writes to `F:\.bitburrow\Backup\Downloads\<category>\<file>`. Nested paths are flattened. Different files with the same name get numbered suffixes.

Open **Scan progress** for model setup, video sampling, **Scan only** and **Start backup**. **Save source** stores the sample interval. Scan only leaves payloads uncopied. Start backup reuses completed analysis from the current list when file hashes and sampling intervals match. Existing copies are verified before reuse. Progress is measured per source after counting files. Empty folders appear in **All files** but do not count as files or create backup payloads.

Use **Back up all**, **History**, **Verify** and **Rebuild index** under Drive & Explorer. The destination is remembered by drive ID. External source letters are absolute. Relative source paths on that destination follow the drive.

The app registers Explorer commands only after opt-in. Turn off the same checkbox before moving or deleting `bitburrow.exe`. The app creates a local copy of its embedded guide when opened. Existing `.stillport` catalogs are imported once if no new catalog exists. Existing files are left in place. Keep earlier backup folders and `.bitburrow` together.

Drag the divider to adjust the right preview. **Hide preview** and **Show preview** toggle it. Click a column header to sort. Hover over **Types/reasons** for the badge legend and **Status** for the status legend. Full review reasons appear on selection.

Select a row or use arrow keys to preview. Double-click a row or thumbnail, or press Enter on a selected row, to open the saved copy when available or the source for pending files. Windows can show a generic icon if no thumbnail provider is available. Programs, scripts and unrecognized file types are selected in Explorer instead of launched.

**Skip current file** applies only to this run. **Pause** waits at the next safe checkpoint. **Resume** continues the scan. **Stop** also works while paused. A model call or final file commit may finish first. **Exclude** remembers your decision for that content and path.

## Get started

1. Extract the complete ZIP to a writable folder on a recent Windows 11 PC (24H2 or newer recommended). Open `bitburrow.exe`. It uses .NET Framework 4.8, Windows ML, Windows OCR, the Windows media codecs and Windows SQLite.
2. Select **Set up models** with internet access. This fetches two ONNX files from Hugging Face into `Models` beside the executable, checks both SHA-256 digests and runs a blank input through each model. Look for the message that both models passed. If you see a setup error, review the details. A checksum alone cannot confirm compatibility with this Windows build.
3. You can now disconnect. The scanner runs locally on the CPU. For an offline PC, copy the folder including `Models` from a connected PC after setup. **Check models** runs locally when both verified files are present.
4. Choose one source folder and a separate folder on the external drive. Choose a short destination path. Start with a small representative folder so you can check classification quality and scan speed.
5. **Start backup** copies ordinary files immediately. During scanning, open **Review**, select a row and use **Show in folder** to inspect the source. Pick a destination or **Exclude**. Exclude remembers that decision for this content at this path. Pending items have no backup until approved. Check **Errors** for inaccessible files. Run again to retry unresolved items.

## Backup behavior

Category folders sit under the backup root described above. The source stays in place. Source deletions keep previous copies, and those files stay listed as **Backup only**. Different content at a taken name gets a numbered suffix. The app hashes files with SHA-256 and verifies temporary copies before renaming them. Stop can take time during decoding or inference. Abrupt shutdown or disconnect can leave `.part` files. Rerun after reconnecting.

The drive's `.bitburrow` folder stores the SQLite catalog, including source paths, hashes, tags and decisions. Keep it with the backup. Paths and file contents are unencrypted. Each run lists current source files and backed-up files whose originals are gone. Previous versions remain accessible in File Explorer.

Repeat runs reread files for integrity checks and reuse verified results. Changing the video interval affects new or pending scans. Existing verified copies retain their classifications. A new empty backup root gives a fresh scan. Duplicate review links each additional match to the first known match. Keep the extra path by choosing a copy destination, or skip it.

## Scanning limits

The app recognizes media by extension. It holds recognized media for review if models, codecs or decoding fail. Unknown extensions, archives and embedded media inside documents can bypass visual detection. Links, cloud placeholders and inaccessible files can appear under **Errors**. The app copies file contents and last-write times. It does not preserve NTFS permissions, alternate streams or empty directories.

The explicit classifier uses a broad NSFW score:

| Score | Result |
|---|---|
| NSFW ≥ 0.90 | Suggests Explicit (ahead of Motorcycles) |
| NSFW 0.20 to < 0.90 | Requires review |
| Motorcycle ≥ 0.55 | Routes matching media to Motorcycles |

Other review reasons can hold any match. These thresholds are initial choices. False positives and missed content are possible. Video sampling checks a frame near the middle of each interval and can miss brief scenes. Multi-frame images go to review after the first frame. Group tags use two or more detected faces. Selfie tags use a large face as an approximation and can also label close portraits. No face identity database is created.

ID and contract screening uses filename and text cues, English and Greek where Windows OCR languages are installed. It checks still images, up to three PDF pages, DOCX body text and the first 512,000 characters of common text files. Some other document types go straight to review. A match is a suggestion. Text in videos is outside this check.

## Models and manual setup

The trained weights are separate downloads. To install manually, create `Models` next to `bitburrow.exe` and save the following files with these names. Then select **Check models** or **Set up models**. Expected SHA-256 values are in `src\Models.cs`. The bundled test fixtures cannot pass these checks.

**`Models\explicit.onnx`** — Marqo NSFW image detection 384, ONNX conversion by KanariKanaru

- https://huggingface.co/KanariKanaru/nsfw-image-detection-384-onnx
- https://huggingface.co/KanariKanaru/nsfw-image-detection-384-onnx/resolve/main/model.onnx

**`Models\motorcycles.onnx`** — OpenCV Zoo YOLOX, COCO motorcycle class

- https://huggingface.co/opencv/object_detection_yolox
- https://huggingface.co/opencv/object_detection_yolox/resolve/main/object_detection_yolox_2022nov.onnx

## Build and test

In PowerShell 7 from this extracted folder, run:

```powershell
.\build.ps1
.\build.ps1 -Tests
```

The build uses the built-in 64-bit Framework C# compiler, WPF and system WinMetadata. Edit `src\Main.xaml` and rebuild to change the layout. No Python installation is needed for use, compilation or the included tests. `tests\fixtures.py` can regenerate the tiny deterministic ONNX test graphs. The tests use temporary folders, a generated still and a synthetic MP4.

These graphs exercise inference plumbing and routing. They provide no evidence of trained-model accuracy. The build workspace blocked downloads, so real model installation and accuracy remain unverified in this preview.
