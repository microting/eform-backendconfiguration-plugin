# Compliance (ny) Skabeloner small items (roadmap S2, phase 2g) Implementation Plan

**Scope:** plugin only, the Compliance (ny) "Skabeloner" pages only (behind `ComplianceModuleFilter` /
`complianceModuleGuard`). No base or SDK change, no migration. Context: the templates spec
`docs/superpowers/specs/2026-12-16-compliance-templates-design.md`, the control-sets spec
`docs/superpowers/specs/2026-12-17-compliance-control-sets-design.md`, and the Skallen M6 page
`adm/kontroller_skabeloner.html` (gap items SK3-SK6).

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

## Rulings (our call)

1. Three levels = depth 0, 1 and 2, as Skallen's `MAXD = 2`. Create under a depth-2 folder: 400 on the server; the
   tree's "+ Ny mappe" puts it beside the selected folder instead (as Skallen's `nyFar`). Move: refused when
   `depth(new parent) + 1 + height(folder) > 2`. Trees that are already deeper (none are expected) are shown and
   can be renamed in place; only a parent change is checked.
2. The plain `DELETE folders/{id}` is unchanged (refuses any live child). Subtree delete is a new route, so the
   existing contract and its tests stay as they are.
3. A template whose folder is not live counts as "Uden mappe", in the filter and in the count.
4. Move many: every template must be live, listed and unlocked, and the target an unlocked live folder or none;
   otherwise nothing is written. Moving does not touch the form, so it is allowed behind a live control (unlike
   `PUT templates/{id}`, which saves the form). Templates already in the target are skipped (no new version).
5. Search stays Danish, like the name search: the Danish label of every live field.
6. The presets add a single choice with two options in Danish ("OK" / "Ikke OK", "Ja" / "Nej"), translated on save
   like any option; the options stay editable. They are buttons beside "+ Felt", not entries of the field type
   picker: the picker's list is pinned by an existing test, and a preset is a starting point, not a type. The
   CheckBox type keeps its label "Ja/Nej" (also pinned by existing tests), so the two "Ja/Nej" texts stay side by
   side; renaming CheckBox to Skallen's "Tjekpunkt" is left to René.
7. "Bruges på N ejendomme": distinct live properties with a live control link of the template that is not Closed
   (`ControlTemplateUsage`). "M med egne punkter": of those, the properties with live own points for the template.
   Not shown when N is 0. The dialog lists the properties by name, each marked "Egne punkter" when it has them.
8. The checkbox for "move many" sits in the Type cell (first in the row, as in Skallen), so the table keeps its
   columns. A locked Microting template cannot be ticked.

## Tests

- Unit (Vitest): folder tree ("Uden mappe" row, delete button only on an empty unlocked folder, "+ Ny mappe" beside
  a depth-2 folder), templates page (selection, move, usage chip text, `withoutFolder` request), field editor
  presets.
- Integration (CI): depth refusals for create and move; subtree delete (empty, with a template, with a locked
  folder); `withoutFolder`; search in field labels; move many (success, locked template, locked target, nothing
  written on refusal); usage counts and the per-property list.
- Playwright (CI, shard zo, own switch on/off): three levels and the fourth refused, delete an empty tree, "Uden
  mappe", move two templates, search by a field label, a "Ja / Nej" preset saved and reloaded, and "Bruges på N
  ejendomme" on the locked "Vandsystem" after a rollout to a seeded property.
