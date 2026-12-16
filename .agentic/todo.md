# To do

## Waiting on the user
- [ ] Install BitBurrow 0.5.0 through the App Suite Launcher and confirm it starts

## Next
- [ ] Fix CR-16 (pre-existing, HIGH): a file changed after its first backup can never be copied again ("Conflict or failed verification"); blocks cleanup of reused camera names
- [ ] Skeptic re-check of the CR-13/CR-14/CV-2/CR-15 follow-up fixes, then decide on merging `source-cleanup` into main
- [ ] Walk **Delete source files…** on disposable data only: corrupt copy, changed original, missing copy, held file, unscanned file, cancel mid-run
- [ ] Cleaned-up files stay listed in the Folders tree as backed-up entries; decide whether to mark or hide them
- [ ] Trim `../launcher-entry.json` (description + features) and `../README.md` to what 0.5.0 does: no timeline, storage analytics or duplicate review yet (user choice 2026-12-16)
- [ ] Port the mock's compact Dashboard/Collect restyle and the "Collection by type" breakdown (`design/window-bar.html`, `#p-dash2` / `#p-collect2`)
- [ ] Click through the 2026-12-15 UI fixes on disposable data (banners, selection bar, location menu, undo, drop overlay)
- [ ] Walk the Refactor 1 acceptance checklist (`../docs/refactor-plan.md` §9) on disposable data
- [ ] Re-run `.\build.ps1 -Tests` against the egui-era engine and refresh `../docs/TEST-RESULTS.txt` (last run is from 0.27)
- [ ] Extract UI tokens from `desktop/render.rs` into `design-system.md` (`/ui-system`)
- [ ] Notification delivery still needs manual verification on a real profile (`../docs/RELEASE.md`)
- [ ] `src/AssemblyInfo.cs` still says 0.27.0 (only legacy and test builds use it; the engine build stamps the Cargo version)
