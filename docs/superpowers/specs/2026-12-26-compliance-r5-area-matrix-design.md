# R5 (7a): Ejendomme › Opsætning matrix, read-only: design

Status: decided. This spec details step R5 of
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-ejendomme-design.md`
("the phase 7 spec"). It reopens none of René's rulings (E1-E8, X1). The phase 7 spec remains the source; this file
pins the details R5 needs and what N3 (bulk apply) builds on.

## Hard rule

As in the phase 7 spec: new, admin only, behind the Compliance (ny) module (API 404 while off), and read only. The
route `compliance-module/properties/setup` is a sibling before `compliance-module` in `backend-configuration-pn.routing.ts`,
as R9 and R11 did, so `compliance-module.routing.ts` and its spec are untouched.

## Rulings used

| Id | Ruling | Here |
|----|--------|------|
| E7 | The matrix counts typed top-level areas, with a "+n uden type" hint. | The cell rule and `untypedCount` below. |
| E2 | Compliance stays a "Bruges i" tick. | The matrix is properties × **area types**. It has no "Bruges i" (module) columns at all, so it has no Compliance, Halebid, Adhoc or eBoard column. Every open type is a column, whatever modules it is ticked for by default. |

## Screen

Route `/plugins/backend-configuration-pn/compliance-module/properties/setup`, title "Opsætning".

- Header: breadcrumb "Compliance (ny) › Ejendomme › Opsætning", then the module tabs, then the lead text
  "Antal områder af hver type på hver ejendom. Navnene kommer fra Compliance (ny) › Områder." The words
  "Compliance (ny) › Områder" link to the Områder page on its Typer tab.
- Toolbar: a search field ("Søg ejendom, adresse, CHR eller CVR") and "Viser x af y". Skallen's category chips are
  left to N3, which needs them for the column toggle.
- Matrix, as Skallen's `opsaetning.html` variant A, with horizontal header labels:
  - Header row 1: the groups Stalde, Rum and Udendørs, each spanning its types.
  - Header row 2: the type names, with the type's colour dot when it has one.
  - The first column is sticky and shows the property name, with the address under it when the address is not empty
    and not equal to the name.
  - Each cell holds the count. 0 shows empty.
  - The last column, "Uden type", shows "+n uden type" when n > 0 and is empty otherwise.
  - The column order is kind (Stald, Rum, Udendørs), then the type's sort order, then name, then id. This is the order
    of the Typer list.
- Empty states:
  - No open types: "Der er ingen områdetyper endnu. Opret dem i Compliance (ny) › Områder." Rows are still listed, so
    "+n uden type" shows.
  - No properties: "Der er ingen ejendomme."
  - No hits for the search: "Ingen ejendomme matcher søgningen."
- Paging: 200 properties per page, with mat-paginator under the matrix. It is shown only when there is more than one
  page.
- R5 has no edit controls, no draft and no "Godkend og overfør". Those are N3.

## What a cell counts (E7)

The areas are `SharedAreaStore.LiveAndOpen(db)` (live, not closed, on a live property), the property root aside. Call
that set *open*. An open area is **top level** when its parent is null, is the `PropertyRoot`, or is not open (removed
or closed). This is the rule `GetTreeAsync` uses to put an area at the top of the tree. Each open area counts in at most
one place:

- **Cell (property, type):** a top-level area whose `AreaTypeId` is an open, live type.
- **Counted nowhere:** a top-level area whose type is closed. A closed type is not a column, and "uden type" would
  misname it.
- **`untypedCount`:** every other open area. That is an area without a type (made by Halebid, Kemi or by hand), and
  any area that is not top level, such as a section or pen below a stable, whatever its type, a closed one included.

The same rule as the Typer list: a closed type's areas are not counted (AreaTypeService.UsageAsync). Unlike that
list, nested typed areas are no cell here.

## API

`GET api/backend-configuration-pn/compliance-module/area-matrix?search=&page=0&pageSize=200`

```
OperationDataResult<AreaMatrixModel>
AreaMatrixModel {
  types: [{ id, name, kind, color, sortOrder }],          // open, live types, in column order
  rows:  [{ propertyId, name, address, cells: { [typeId]: count }, untypedCount }],
  total                                                   // live properties matching the search
}
```

- `rows` holds the live properties, ordered by name then id. `cells` lists only counts above 0.
- `search` is trimmed and matches as a substring of name, address, CHR or CVR, in the database's case-insensitive
  collation.
- `page` starts at 0. `pageSize` defaults to 200 and is clamped to 1-200. A negative page is treated as 0.
- No query runs per row.

## Code layout (reusable for N3)

- `Services/SharedAreas/AreaMatrixService.cs`: the read. The top-level rule is one public static query
  (`TopLevelOpen`), so a later re-check of a cell's count reads the same rule.
- `Controllers/AreaMatrixController.cs`: GET only.
- Angular:
  - `ComplianceAreaMatrixComponent` (`components/area-matrix/`) is presentational. It takes `types` and `rows` as inputs and renders the table, and it has no service. N3 adds editable cells and outputs to the
    same component.
  - `ComplianceAreaMatrixPageComponent` (`components/area-matrix-page/`) owns loading, search and paging.
  - `ComplianceAreaMatrixService` (`services/compliance-area-matrix.service.ts`).
  - Models in `models/compliance-area-matrix.models.ts`, with a pure `groupMatrixColumns(types)`
    helper.

## Tests

- **Integration** (`ControlSets/AreaMatrixServiceTests.cs`, Testcontainers):
  - Each of these counts in its cell: a typed area at the top, one below the property root, one whose parent was
    removed, and one whose parent is closed while it is open.
  - Each of these counts in `untypedCount`: an untyped area, a typed area nested below another area, and a nested area
    of a closed type.
  - Each of these counts nowhere: a closed area, a removed area, a top-level area of a closed type, and the root. A
    closed type is no column.
  - A removed property is no row.
  - Search on name, address, CHR and CVR.
  - Paging, total and ordering.
- **Unit** (vitest): the column grouping (kind order, empty groups dropped), the matrix component (empty cell for 0,
  "+n uden type", address line, colour dot), and the page (search reloads from page 0, empty states).
- **Playwright** (shard zp, new file `compliance-ejendomme-matrix.spec.ts`, sorted after the N8 base spec, which needs
  an empty property list):
  - Set up two properties and two types, with areas through the existing endpoints.
  - Check the grouped header, the counts, the empty cells, "+n uden type" and search.
  - Save a CI screenshot `r5-area-matrix.png` into the zp screenshot folder via `captureNewPage`.
  - The teardown removes the areas, types and properties.
  - Module off is N8's: its `NEW_PAGE_PATHS`/`NEW_API_URLS` already list `properties/setup` and `area-matrix`.

## Not in R5

- Editing, the draft, category chips, column-set, copy row and "Godkend og overfør": N3.
- The Ejendomme module tab, the overview and its link to Opsætning: R7. R7 links to `properties/setup`. Until R7 is
  merged the page is reachable by URL, behind the module switch.
- Module ("Bruges i") columns of any kind. That includes Adhoc: since R14 was dropped (26 Dec), Adhoc has no areas
  of its own and uses the shared areas, so it changes no count here. The roadmap's "so the Adhoc column exists"
  concerns the card and Områder, and eBoard's column (EB2) is on those too.
