# Compliance (ny) Skabeloner small items (roadmap S2) — design

**Scope.** Plugin only, the Compliance (ny) "Skabeloner" pages only, behind `ComplianceModuleFilter` /
`complianceModuleGuard`. No base or SDK change, no migration. A tenant with the module off sees nothing new; the
existing folder and template routes keep their contract (new routes live in their own controller,
`ComplianceTemplateLibraryController`, so `ComplianceModuleBaselineTemplatesTests` stays as recorded).

Context: `docs/superpowers/specs/2026-12-16-compliance-templates-design.md`,
`docs/superpowers/specs/2026-12-17-compliance-control-sets-design.md`, and Skallen M6 `adm/kontroller_skabeloner.html`
(gap items SK3–SK6). Implementation plan: `docs/superpowers/plans/2026-12-25-compliance-templates-s2-small-items.md`.

## Items

| Gap | Item | Layer |
|---|---|---|
| SK3 | Three folder levels: create and move refuse a fourth level (400 `ComplianceFolderTooDeep`) | API + Angular |
| SK3 | Delete an empty folder tree: `DELETE folders/{id}/tree` removes the folder and its subfolders when no live template is anywhere in it and none of it is locked | API + Angular |
| SK3 | "Uden mappe": a row in the tree and `GET templates?withoutFolder=true` | API + Angular |
| SK3 | Move many: tick rows, "Flyt til mappe …" → `POST templates/move` (all or nothing) | API + Angular |
| SK4 | Search matches the Danish name and the Danish field labels ("punkter") | API |
| SK5 | "+ OK / Ikke OK" and "+ Ja / Nej" beside "+ Felt" in the editor | Angular |
| SK6 | "Bruges på N ejendomme · M med egne punkter" on the row, and a dialog listing the properties (`GET templates/{id}/usage`) | API + Angular |

## Rulings

1. Three levels = depth 0, 1 and 2 (Skallen's `MAXD = 2`). Creating under a depth-2 folder is a 400 on the server;
   the tree's "+ Ny mappe" puts the new folder beside the selected one instead (Skallen's `nyFar`). Move is refused
   when `depth(new parent) + 1 + height(folder) > 2`. Trees already deeper are shown and can be renamed; only a
   parent change is checked.
2. The plain `DELETE folders/{id}` is unchanged (refuses any live child). Subtree delete is a new route.
3. A template whose folder is not live counts as "Uden mappe", in the filter and in the count.
4. Move many: every template must be live, listed and unlocked, and the target an unlocked live folder or none;
   otherwise nothing is written. Moving does not touch the form, so it is allowed behind a live control. Templates
   already in the target are skipped (no new version).
5. Search stays Danish, like the name search: the Danish label of every live field.
6. The presets add one single choice with two Danish options ("OK" / "Ikke OK", "Ja" / "Nej"), translated on save
   like any option and still editable. They are buttons beside "+ Felt", not field types: the type picker's list
   is pinned by an existing test, and a preset is a starting point, not a type. CheckBox keeps its label "Ja/Nej";
   renaming it to Skallen's "Tjekpunkt" is left to René.
7. "Bruges på N ejendomme": distinct live properties with a live control link of the template that is not Closed.
   "M med egne punkter": of those, the properties with live own points for the template. Hidden when N is 0. The
   dialog lists the properties by name, each marked "Egne punkter" when it has them.
8. The "move many" checkbox sits in the Type cell (first in the row, as in Skallen), so the table keeps its columns.
   A locked Microting template cannot be ticked.

## Routes (all under `api/backend-configuration-pn/compliance-module`, admin only, 404 while the module is off)

- `DELETE folders/{id:int}/tree`
- `POST templates/move` — body `{ templateIds: int[], folderId: int | null }`
- `GET templates/{id:int}/usage` — `[{ propertyId, propertyName, hasOwnPoints }]`
- `GET templates` gains `withoutFolder`; list rows gain `propertyCount` and `ownPointsPropertyCount`.

## Tests

- Unit (Vitest): folder tree ("Uden mappe" row, delete only on an empty unlocked folder, "+ Ny mappe" beside a
  depth-2 folder), templates page (selection, move, usage chip, `withoutFolder` request), editor presets.
- Integration: depth refusals for create and move; subtree delete (empty, with a template, with a locked folder);
  `withoutFolder`; search in field labels; move many (success, locked template, locked target, nothing written on
  refusal); usage counts and the per-property list; the new routes answer 404 while the module is off.
- Playwright (shard zo, own switch on/off): three levels and the fourth refused, delete an empty tree, "Uden mappe",
  move two templates, search by a field label, a "Ja / Nej" preset saved and reloaded, and "Bruges på N ejendomme".

## Existing tenants

No change: every route and page above is behind the module switch, and no existing route, test or seeded data is
changed.
