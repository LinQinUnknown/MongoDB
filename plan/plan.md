# Plan: text filters in the monitor grids (#182)

## Steps

- [x] 0. Confirm this plan with the user (the issue exists: #182); no code before this
- [x] 1. NuGet pass: `dotnet outdated`, expect only the known baseline (driver held for #158)
- [x] 2. Test, red first: `BlazorMonitorGridFilterTests` (source scan of `CallView.razor` and `CollectionView.razor`)
- [x] 3. `CallView.razor`: remove the three drop-downs and their state, turn on grid filtering, set `Filterable` per
       column; `CollectionView.razor`: Database column not filterable
- [~] 4. Verify in the browser on the sample host (Calls tab filters, Operation pick-list, Collections tab Database
       column), on the machine the user is at
- [x] 5. Verify: full suite, CI set, build warnings, samples compile, `dotnet outdated`
- [x] 6. Docs: check the Blazor README and the monitoring article for mentions of the removed drop-downs
- [ ] 7. Close-out: archive to `done/monitor-grid-filters.md` with an Outcome, Done entry in `planned/README.md`,
       `git rm -r plan`, push and open the PR (after the user's go-ahead)

## Notes

- Step 0: plan written and confirmed 2026-12-26, including the Configuration column filter and the Operation pick-list.
- Step 1: `dotnet outdated` shows the known baseline only.
- Step 2: `BlazorMonitorGridFilterTests` (3, no server). Red: all 3 failed (Calls grid not filtering, the three
  drop-downs bound, the Collections tab's Database column filterable).
- Step 3: `CallView`: the drop-down row, `_collections`/`_functions`/`_operations`, their `Selected*` properties, their
  lines in `UpdateFilterOptions` and their clauses in `ReloadDataAsync` removed; `AllowFiltering="true"`;
  `Filterable="false"` on Start, Source, Database, Count, Elapsed. `CollectionView`: Database column not filterable.
  The three scan tests and the two older Blazor scan tests pass.
- Step 4: sample host (`Tharga.TemplateBlazor.Web`, http://localhost:5205) in the Jupiter browser. Seen: Collections
  tab Database column has no filter box, Configuration and Collection do; Calls tab has no Collections, Functions or
  Operations drop-down, text boxes on Collection and Function, and Operation is a pick-list of Create, Read, Update,
  Delete. Typing into a filter not yet checked: the Chrome extension started refusing actions on the tab
  ("Couldn't determine which page this action targets").
- Step 5: build 0 warnings, samples included; CI set 635 per framework (632 + 3); full suite 1081 per framework,
  1073 passed, 8 skipped; `dotnet outdated` unchanged.
- Step 6: no doc mentions the removed drop-downs (README, Blazor README, monitoring article); nothing to change.
