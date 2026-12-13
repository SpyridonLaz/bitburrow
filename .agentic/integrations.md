# Integrations

| What | Used for | Where |
|---|---|---|
| Hugging Face model files | One-time download of `explicit.onnx` and `motorcycles.onnx`, verified by SHA-256 | `src/Models.cs` (URLs + hashes) |
| Windows Runtime (Windows.AI.MachineLearning, Storage, Media) | Local inference, thumbnails, media metadata | `src/*.cs`, referenced in `build.ps1` |
| Windows Shell / Known Folders | Folder pickers, `%LOCALAPPDATA%`, optional Explorer integration | `desktop/model.rs`, `src/` |
| GitHub Releases + Actions | Release builds | `deployment.md` |

No accounts, API keys or network calls at runtime besides the model download.
