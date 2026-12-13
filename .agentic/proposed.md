# Proposed — kept ideas, not current scope

Ideas from the 2.5 specification that `../docs/refactor-plan.md` superseded (decision 2026-12-14), plus earlier proposals. None is scheduled. Bring one back only by moving it into the refactor plan or a new brief, and record it in `decisions.md`.

## From the 2.5 specification (superseded by the refactor plan)
| Idea | 2.5 rule | Why it is parked |
|---|---|---|
| Index snapshots | Optional relative symbolic links in timestamped snapshots under `.bitburrow\Index`; each view points to the archived bytes; removing a snapshot removes only the view; old snapshots are static; the integrated browser works without symlink privileges. | Refactor plan: references and symlinks alone don't count as a backup — collections are exported as real verified copies. |
| Explorer integration | Opt-in per Windows account. | Refactor plan keeps it in the legacy app, outside the new UI. |
| Storage Analytics layout | Collapsible 14-day transfer chart and backup type distribution. | Screens are now defined by the refactor plan and `design-system.md`. |
| File details preview | Resizable preview inside File details, with filename search, reason filters and double-click to open. | Same as above. |
| Timeline browsing | Ten-year mixed photo/video timeline, filter by type and subject. | Refactor plan replaces it with a virtual **Timeline** collection by year. |
| People tags | Selfie and group tags can overlap; People uses those tags. | Not in the refactor plan. |
| Manual landscape tagging | Landscape tags are set by hand (`landscapes` table). | Not in the refactor plan. |
| Tray exit | Tray exit waits for submitted reviews. | The tray belongs to the legacy WPF app. |

## Further proposals (never in scope)
- Semantic search
- Automatic landscape recognition
- Perceptual duplicate grouping
- Persistent per-model confidence history
- Preview of the entire run
- Transactional rollback of batches
