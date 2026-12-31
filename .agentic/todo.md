# To do

## Waiting on the user
- [ ] Install BitBurrow 0.6.0 through Forge and confirm it starts

## Next
- [ ] Release 0.10.0 (status files for other apps): push the tag `v0.10.0` on the merge commit, when the user says so
- [ ] Status files, rare leftovers: R-79 to R-81 and S-35 in `risks.md`. R-78 and R-82 were fixed after that review (`Links::pause`, new tests); the next skeptic run can close their rows
- [ ] Small gaps from 0.9.1: copies lose the "downloaded from the internet" mark (V-9), and the double-click speed is read only at start (S-32)
- [ ] Rare cases left open in the backup safety change: R-52 to R-55 in `risks.md` (R-55 has a tested fix there)
- [ ] Walk **Delete source files…** on disposable data only: corrupt copy, changed original, missing copy, held file, unscanned file, cancel mid-run
- [ ] Decide: a blurred, opt-in preview for held files? A higher limit than 20% for "possible explicit" (a plain black photo is filed as Explicit)?
- [ ] Click through previews, the detection banner, Restore, the failure report and unplugging a real source and backup drive on disposable data (only the engine and rendered screens were checked)
- [ ] Trim `../launcher-entry.json` (description + features) and `../README.md` to what 0.5.0 does: no timeline, storage analytics or duplicate review yet (user choice 2026-12-16)
- [ ] Port the mock's compact Dashboard/Collect restyle and the "Collection by type" breakdown (`design/window-bar.html`, `#p-dash2` / `#p-collect2`)
- [ ] Click through the 2026-12-15 UI fixes on disposable data (banners, selection bar, location menu, undo, drop overlay)
- [ ] Walk the Refactor 1 acceptance checklist (`../docs/refactor-plan.md` §9) on disposable data
- [ ] Re-run `.\build.ps1 -Tests` against the egui-era engine and refresh `../docs/TEST-RESULTS.txt` (last run is from 0.27)
- [ ] Extract UI tokens from `desktop/render.rs` into `design-system.md` (`/ui-system`)
- [ ] Check the new frame reader on real phone and camera videos (HEVC, 10-bit, HDR, MKV): only generated H.264, WMV and AVI clips were tried. HEVC needs Windows' HEVC codec, which this PC lacks; without it those videos wait in Review, as before
- [ ] A notification button pressed within a fraction of a second after it appears can be lost (seen only with scripted presses)
- [ ] `src/AssemblyInfo.cs` still says 0.27.0 (only legacy and test builds use it; the engine build stamps the Cargo version)
