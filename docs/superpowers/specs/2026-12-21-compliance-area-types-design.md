# Area types: design (Compliance part 6, between 6a and 6b)

Status: approved (21 December). The builder check's questions are settled as rulings marked *(my call)*; René decided
that the page replaces the dialog and that the three Angular specs pinning the dialog, the routes and the tabs are edited to match. Builds on
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin-p6-design/docs/superpowers/specs/2026-12-20-compliance-shared-areas-all-modules-design.md`
("the 6 spec").

## Intent

The Skallen designer clarified that Skallen's "Områder" page (`adm/omraader.html` in the Skallen artifact
7c6f2e06-d227-439b-82dc-ba9d9eeb38e1) is the customer's list of **types** of areas, for example Farestald, Klimastald,
Hygiejnesluse and Gylletank. It is not a list of each stable. Each property still has its own areas: its stables,
sections, pens, rooms and outdoor places. René wants both lists managed under the same menu entry (21 December).

6a already gives every property one tree of shared areas (`PropertyLocations`), with "Bruges i" per module. This
design adds the customer-wide type list above that tree, and an optional type on each area.

Why: the same kind of stable should look and behave the same on every property. That covers its colour on eBoard,
which apps use it by default, and how it is grouped in reports. Free names are kept, so nothing that exists has to
be renamed.

## Goals

1. A customer-wide list of area types, each in one fixed category (Stald, Rum, Udendørs). Each type has a name,
   default modules ("Bruges i" for new areas), a colour, the number of properties that use it, and a close action
   ("Afslut") that keeps the history.
2. Every area can have a type. An area keeps its own name (Decided T1).
3. Both lists live under one "Områder" page, on two tabs: "Typer" (the whole customer) and "Steder på ejendommen"
   (the property chosen at the top).
4. Creating an area from a type suggests "type + designation" as its name ("Farestald 2"), and the admin can change
   it. The type's default modules are pre-ticked.

## Non-goals

- Renaming any existing area. Halebid, Kemi, Compliance, Adhoc and tank areas keep their names.
- Making a type mandatory. "Uden type" is a valid, permanent state.
- Live inheritance from type to area. A type's defaults apply when an area is created, and later changes to a
  type's modules do not change existing areas *(my call: module rows drive what each app shows, and part 6 refuses
  an untick while a module still points at the area, so live inheritance could not be applied reliably)*.
- eBoard itself. The colour is stored and edited now; eBoard reads it in its own phase (6 spec, Decided 4).
- Copying a property's areas to another property (Skallen's "kopier"). That is a later step.
- Roles: admin only.

## Anti-goals

- An existing tenant sees any change in Adhoc, the area-rule screens, tank tasks, the legacy "05. Halebid" flow or
  any menu outside "Compliance (ny)".
- A change to a type renames, moves, re-ticks or re-deploys an existing area or task.
- A second place tree.

## Constraints

- Everything new is behind `ComplianceModuleFilter` plus `[Authorize(Roles = EformRole.Admin)]`, and stays
  invisible with the module off.
- Migrations only in `eform-backendconfiguration-base`. They are additive: new tables and one nullable column.
- New constructor dependencies are optional last parameters.
- Integration tests use Testcontainers, never port 3306.

## Today

- `PropertyLocations` (6 spec, section 1): `PropertyId`, `ParentId`, `Kind` (`Stable=1`, `Room=2`, `Outdoor=3`,
  `PropertyRoot=4`), `Name`, `SortOrder`, `QrCode` and module rows. Sibling names are unique across modules, and the
  same name means the same area (6 spec, Decided 10).
- "Områder" is a dialog under "Compliance (ny)" › "Planlægning", showing one property's tree with Område, Type
  (= `Kind`) and Bruges i (6 spec, section 3).
- Halebid (6a), and later Kemi (6b), create areas from their own screens with a kind chosen by rule (6 spec,
  section 2). Those areas get no type.

## Approaches

- **A. The name is type + designation** ("Farestald 2"). This is Skallen's own model: names are uniform
  everywhere. Every existing name ("Stald A", "Kemirum", "Stald 1") would have to be renamed or turned into a
  type. Rejected by René (Decided T1).
- **B. The area keeps its own name and gains an optional type.** Chosen (Decided T1). Uniform names come from the
  suggestion on create. Nothing existing changes.
- **C. Types only as a tag or filter, without defaults or colour.** Too thin for eBoard and the default modules
  Skallen shows. Not pursued.

## Design

### 1. Data (base, migration `AreaTypes`)

- **`AreaTypes`**, one list per customer database:
  - `Name` (required, max 250).
  - `NameKey` (max 250): lowercase with spaces and hyphens removed, so "Fare stald" and "Farestald" are the same
    type, as in Skallen. Unique among live and closed types.
  - `Kind`: `Stable`, `Room` or `Outdoor`.
  - `Color` (nullable, max 7, `#rrggbb`).
  - `SortOrder`.
  - `ClosedAt` (nullable) and `ClosedByUserId`.
  - The `PnBase` columns and a version table.
- **`AreaTypeModules`**: `AreaTypeId` and `Module` (`LocationModule`), unique on the pair, with a version table.
  These are the defaults for new areas.
- **`PropertyLocations.AreaTypeId`**: nullable, FK restrict, indexed. It is written into its version table too.

Existing rows get `AreaTypeId = NULL`, which is "Uden type". The migration deletes and renames nothing.

### 2. Rules

- **Kind follows the type.** An area with a type has the type's `Kind`; setting a type gives the area that kind (see
  "Setting a type can change the kind" below). *(My call: a type can be set on any level,
  so a "Kemirum" type of kind Rum can sit under a stable. The 21 December example page showed types on the top
  level only; this design allows more.)*
- **Allowed modules per kind** follow Skallen, for a type's defaults only: Halebid and eBoard can be defaults only on
  types of kind Stald, and the rest on every kind. An area's own "Bruges i" keeps 6a's rules unchanged, so Halebid on
  a section or pen (kind Rum, as `TailBiteAreas.cs:121` creates them) stays allowed *(my call, builder check: applying
  the rule to areas would hide Halebid on every existing section)*.
- **Setting a type can change the kind.** An area takes its type's kind. The change is refused, with a message, while
  the area is used in Compliance, because Compliance expands controls per kind ("Typen kan ikke ændres, fordi
  området bruges i Compliance og har en anden slags. Fjern det fra Compliance først."). The kind is otherwise not
  shown to the admin; the category comes from the type *(my call)*.
- **Defaults on create** are filtered by 6a's rules: modules the parent does not use (closed upward) and modules the
  property does not offer (Halebid not set up) are left out, and the answer names them ("Halebid er ikke slået til
  på ejendommen og blev ikke valgt"), as 6a's create already does with the parent's modules *(my call)*.
- **Same name on create.** When the name hits an existing sibling (6 spec, Decided 10): a sibling without a type and
  of the same kind gets the type and is linked; a sibling with another type or another kind refuses the create with
  "Der findes allerede et sted med det navn her" *(my call)*.
- **Name suggestion.** "Tilføj sted" with a type proposes `<type name>` when the property has no live area of that
  type, else `<type name> <n>` with the lowest n ≥ 2 that is free among the new area's siblings. An area named
  exactly `<type name>` counts as number 1 *(my call)*. The name rules are the 6 spec's (unique among siblings, the
  same name means the same area).
- **A type's kind is fixed** once it is created *(my call)*.
- **Closing a type** ("Afslut") sets `ClosedAt`. Areas keep the type, and it shows as "<navn> (afsluttet)". A closed
  type is not offered for new areas. It can be reopened. A type that no area points at can be deleted, and deleting it frees its name.
- **Renaming a type** changes no area name (Decided T1).
- **Count.** "Ejendomme" is the number of distinct properties with a live area of the type.
- **Colour.** The eBoard palette from Skallen: `#d04d4d`, `#5ba8ff`, `#fd9b6b`, `#9588fd`, `#fff286`, `#e6cfff`,
  `#ff88cf`, `#bfd8ff`. It is shown and editable only for types of kind Stald, as in Skallen, where eBoard is Stald
  only.
- **Areas created elsewhere** (the Halebid and Kemi screens and apps) get no type. The admin can set one in
  "Områder".

### 3. Screen

"Områder" becomes a page of its own under the "Compliance (ny)" menu, replacing part 3's dialog. It is
`compliance-module/areas`, with its own "Områder" tab, and the Planlægning "Områder" button opens it on "Steder på
ejendommen" for the chosen property. *(My call: Skallen places it under Ejendomme, but changing that menu would change what every tenant
sees. It moves to Ejendomme when the module stops being opt-in.)*

```
Områder                                         [Ejendom: Gården Nørremark ▾]
[ Typer (hele kunden) ] [ Steder på ejendommen ]

Typer                      (one section per category, with "Standard for nye")
Navn          eBoard Adhoc Halebid  Farve   Ejendomme
Farestald       ✓     ✓      ✓      ●       4          [Afslut]
[Nyt navn, fx Kalvehytte] [Tilføj]
▸ Afsluttede (2)

Steder på ejendommen       (6a's tree, with a type column)
Sted              Type          Bruges i
▾ Stald A         Farestald     Halebid, Adhoc
    Sektion 4     —             Halebid
  Kemirum         Uden type     Kemi
[Type ▾] [Navn: Farestald 2] [Tilføj sted]
```

The second tab is 6a's tree with a Type column and a type picker, both in the row editor and when adding an area.
The first tab follows Skallen's `adm/omraader.html` with the columns mapped to our modules. Its module columns are the modules
that can be offered on some property in this release: Compliance and Halebid. Kemi joins in 6b, Adhoc and Flydelag
when the 6c switch is on, eBoard in its own phase. Compliance is a default like any other module. The "Steder" tab
keeps 6a's per-property availability *(my call)*.

### 4. API (admin, `ComplianceModuleFilter`)

| Endpoint | Purpose |
|---|---|
| `GET area-types` | Live and closed types with their modules, colour and counts |
| `POST area-types`, `PUT area-types/{id}` | Create, rename, recolour, set default modules, sort |
| `PUT area-types/{id}/close`, `PUT area-types/{id}/reopen`, `DELETE area-types/{id}` | Close, reopen, delete (only when unused) |
| `PUT shared-locations/{id}/type` | Set or clear an area's type |
| 6a's `GET properties/{id}/shared-locations` | Each node also carries `areaTypeId` |
| 6a's create route | Takes an optional `areaTypeId` and applies the type's kind and default modules |

Refusals answer 200 + message, like 6a's part-3 refusals.

### 5. Apps and service

No app or service change. The gRPC wire stays the same.

## Release

This ships as its own release between 6a and 6b, with base migration `AreaTypes`, the plugin, and the usual cascade version bump of the service (no service code change).
No app ships with it. It needs 6a merged first, because it extends 6a's tree and routes.

## Tests

- Baseline: with the module off, the new routes answer 404 and no existing recording changes.
- Name keys: "Fare stald" and "Farestald" collide. A closed type's name stays taken; a deleted type's is freed.
- Kind change through a type is refused while the area is used in Compliance.
- Defaults filtered on create are named in the answer.
- Suggestion: with "Farestald" and "Farestald 3" among the siblings, the next is "Farestald 2".
- Kind rules: a type of another kind changes the area's kind, and Halebid is refused as a default on a Rum type.
- Create from type: the name is suggested, the kind and modules are applied, and the 6 spec's same-name rule still
  links to an existing sibling.
- Closing a type keeps the type on its areas and removes it from the picker.
- Counts span properties correctly, and removed areas do not count.

## Decided by René

- T1 (21 December): an area keeps its own name and gains a type ("keep their own names and gain a type").
- T2 (21 December): no customer uses the new Halebid or Kemi apps in production. The old eForm-based Halebid flow is
  in use and stays untouched.

## Open questions

None.
