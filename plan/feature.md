# Feature: text filters in the monitor grids (GitHub #182)

Branch: `feature/monitor-grid-filters`, from `origin/master` (`a53fffa`). UI only, no public API change: a patch on
the 2.26 line (no `MAJOR_MINOR` bump).

## Goal

On the monitor's Calls tab, the Collections, Functions and Operations filters are multi-select drop-downs above the
grid. They grow with every collection and function seen, are slow to use with many values, and are rebuilt on every
`CallChanged` event. On the Collections tab, the Database column has a text filter in the grid as well as the
Databases drop-down above it, two filters for one field.

## Scope

**Calls tab (`CallView.razor`)**
- Remove the Collections, Functions and Operations drop-downs, their `Selected*` properties, their option lists in
  `UpdateFilterOptions` and their clauses in `ReloadDataAsync`.
- Turn on the grid's own filtering (`AllowFiltering="true"`; `FilterMode.Simple` and case-insensitive are already set).
  - Filterable: **Collection**, **Function**, **Operation**, and **Configuration** (shown only with more than one
    configuration, and there is no drop-down for it; the Collections tab filters it the same way).
  - Not filterable: Start, Count, Elapsed (no filter asked for), Source and Database (the drop-downs above stay, so a
    column filter would duplicate them), Exception and the button column (already off).
  - Operation is an enum with four values: the grid's filter for an enum is a pick-list of its values, not a text
    box. That is bounded and quick, so it stays as Radzen draws it (checked in the browser).
- Keep the Type select bar and the Sources and Databases drop-downs as they are.

**Collections tab (`CollectionView.razor`)**
- `Filterable="false"` on the Database column; the Databases drop-down above the grid stays.

## Behaviour to accept

- A column filter belongs to the grid, so it lasts while the grid does: switching between Last, Slow and Ongoing keeps
  it; switching to Queue and back clears it (the grid is rebuilt), where the drop-down selections used to survive.
- The paging summary ("N calls") counts the filtered rows, as it does on the Collections tab.

## Out of scope

- Any other filter or column change; filters on the Queue view.

## Acceptance criteria

- A source-scan test (`BlazorMonitorGridFilterTests`, no server, like `BlazorDisplayTimeZoneTests`): the Calls tab has
  no Collections, Functions or Operations drop-down, still has the Sources and Databases ones, its grid allows
  filtering, and exactly Configuration, Collection, Function and Operation are filterable; the Collections tab's
  Database column is not filterable and its Collection column is.
- In the browser, on the sample host: typing part of a collection or function name, in any case, narrows the Calls
  grid; the Operation filter narrows it to one operation; the drop-downs are gone; the Collections tab's Database
  column has no filter box.
- Full suite and CI set stay green; build 0 warnings.
