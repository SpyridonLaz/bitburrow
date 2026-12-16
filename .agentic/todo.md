# To do

## Waiting on the user
- [ ] Install BitBurrow 0.5.0 through the App Suite Launcher and confirm it starts

## Next
- [ ] Branch `source-cleanup` (parked): fix its open risks (V-1, R-6, R-9..R-12, see that branch's `.agentic/risks.md`), rebase onto main, then decide on merging
- [ ] Trim `../launcher-entry.json` (description + features) and `../README.md` to what 0.5.0 does: no timeline, storage analytics or duplicate review yet (user choice 2026-12-16)
- [ ] Port the mock's compact Dashboard/Collect restyle and the "Collection by type" breakdown (`design/window-bar.html`, `#p-dash2` / `#p-collect2`)
- [ ] Click through the 2026-12-15 UI fixes on disposable data (banners, selection bar, location menu, undo, drop overlay)
- [ ] Walk the Refactor 1 acceptance checklist (`../docs/refactor-plan.md` §9) on disposable data
- [ ] Re-run `.\build.ps1 -Tests` against the egui-era engine and refresh `../docs/TEST-RESULTS.txt` (last run is from 0.27)
- [ ] Extract UI tokens from `desktop/render.rs` into `design-system.md` (`/ui-system`)
- [ ] Notification delivery still needs manual verification on a real profile (`../docs/RELEASE.md`)
- [ ] `src/AssemblyInfo.cs` still says 0.27.0 (only legacy and test builds use it; the engine build stamps the Cargo version)
