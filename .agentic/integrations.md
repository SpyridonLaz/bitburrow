# Integrations

| What | Used for | Where |
|---|---|---|
| Hugging Face model files | One-time download of `explicit.onnx` and `motorcycles.onnx`, verified by SHA-256 | `src/Models.cs` (URLs + hashes) |
| Windows Runtime (Windows.AI.MachineLearning, Storage, Media) | Local inference, thumbnails, media metadata | `src/*.cs`, referenced in `build.ps1` |
| Windows Shell / Known Folders | Folder pickers, `%LOCALAPPDATA%`, optional Explorer integration | `desktop/model.rs`, `src/` |
| GitHub Releases + Actions | Release builds | `deployment.md` |

No accounts, API keys or network calls at runtime besides the model download.

## Status files for other apps
Another app on the PC can see which of its files are backed up, without touching the catalog. First user: Candy Snatcher (`../../candy-snatcher/.agentic/integrations.md` → Bit Burrow). Code: `../desktop/links.rs`.

- **Asking for it:** the other app creates a folder `.burrowlink` directly in a source folder, with an empty `.burrowignore` inside. Both are required: without the marker every status file would count as a changed file and start a scan. Nothing is written through a linked folder.
- **File:** `.burrowlink\status-<32 hex digits>.json`, one per backup location. The digits are the location's random number (`.bitburrow\drive.id`), so they say nothing about its path and stay the same under another drive letter. Written to a `.tmp` first, then renamed over the old one.
- **When:** after every successful load, scan, backup, restore, edit and cleanup of the location that is open. It runs in the background and never affects a scan or backup. If the file can't be replaced, it is deleted, because no state is better than a wrong one.
- **Taken back:** when the source or the location is removed, or the other app deletes the `.burrowignore`. Written files are remembered in `%LOCALAPPDATA%\BitBurrow\desktop-links.json`; one that can't be deleted at that moment (drive away, file open) is tried again after every later task.

```json
{"version":1,"written":1798643700,"files":{"<sha256, lower case>":"backed_up"}}
```
`written` is the time in seconds since 1970 (UTC). The states are as of then.

| State | Meaning |
|---|---|
| `backed_up` | The copy was verified when it was made and is on the backup drive with its full size, and the file is still in the source |
| `backup_only` | The same, and the original is gone |
| `ready` | Not backed up, nothing in the way |
| `attention` | Not backed up, and the user has to act in BitBurrow: on hold, Explicit, or the copy is missing from the backup drive (if the original is still there, a full **Scan only** makes it ready again) |

- **Never delete an original because of this file.** The contents of the copies are not read again here, so damage that keeps the size goes unnoticed. Only BitBurrow's **Delete source files…** checks every copy first.
- Only files below that source are in it. A file that is not listed has not been scanned, or is ignored.
- No names, paths, categories or reasons, and Explicit and held files look the same. Keep it that way: Explicit stays isolated.
- The other app reads the file in one go and closes it. While it is held open it can be neither replaced nor deleted.
- With two BitBurrow windows open, the one that doesn't know a source yet deletes its status file; the other one's next task writes it again.
- A source marked as a Standalone folder can't be backed up with a `.burrowlink` in it, as with any ignored subfolder.
