# Compliance (ny): "Klar til drift" on the property card and the overview tag (N5, phase 8d)

Parent spec: `/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-medarbejdere-design.md`
(section "Step N5"), with the card in
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-26-compliance-property-card-r6-design.md`
(R6), the overview in
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-26-compliance-r7-property-overview-design.md`
(R7) and Miljøteam in
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-26-compliance-grupper-r11-design.md`
(R11). The items and their rules are Skallen's (`klar(e)` in "Skallen for M6 (kopi)" › adm/ejendomme.html). This file
turns them into one server rule. Where it makes a choice that the sources leave open, the choice is marked *(my call)*.

## Hard rule

No existing tenant sees a change. Everything is read-only and lives on the Compliance (ny) pages only (the card and
the overview behind `complianceModuleGuard`, the endpoints behind `ComplianceModuleFilter`). No migration, no write,
and no existing endpoint, page or test is changed.

## The items

The server works out each item. The eBoard item ("Medarbejdere på eBoardet") stays hidden until the eBoard phase, so
there are five items and the card shows "Klar til drift: n af 5". Each item is true when the tab or page that its
button points to would show something. That way the checklist can never disagree with the card it sits on.

| Key | Text | True when | Button |
|---|---|---|---|
| `masterData` | Stamdata (adresse, CHR, CVR) | the property has an address (the structured Vej og nr. + Postnr. + By, else the free `Address`), a CHR and a CVR (Skallen: `e.chr && e.cvr`) | "Ret stamdata": opens R7's "Redigér stamdata" dialog, as the header button does *(my call: the Stamdata tab is read-only)* |
| `areas` | Stalde og områder | the property has at least one area that the overview's Områder column and the matrix count (live and open, a live and open type, not the root, top level: R7's rule) *(my call, so the tag and the Områder column on the same row agree)* | "Sæt op i Opsætning ejendomme": `compliance-module/properties/setup` |
| `workers` | Medarbejdere med adgang | an active worker has access: a live `PropertyWorker` whose site is live and has a non-resigned worker. This is the rule of R9's list, which the Medarbejdere tab shows | "Giv adgang": opens the Medarbejdere tab |
| `miljoeteam` | Mindst én fra Miljøteam | R11's banner rule: Miljøteam is `ok` (a live `WorkerGroupSetting` with `Kind = Miljoeteam` on a live tag) and the tag has a live member with access to the property (`GetLiveMemberSiteIdsByPropertyAndTagAsync`). While Miljøteam is `missing` or `deletedOutside`, the item is false. The read never runs Ensure, so the GET writes nothing | "Vælg fra Miljøteam": R11's "Tildel Miljøteam på ‹ejendom›" dialog when Miljøteam is `ok`, else the Grupper page (which runs Ensure) |
| `controls` | Kontroller sat op (Compliance) | the card's Kontroller tab lists a rollout: a live rollout covers the property (live `ControlRolloutProperty`), or a live rollout still has live controls on it (a `ControlTaskLink` that is not removed and not closed) | "Sæt op i Compliance": `compliance-module/program` |

## One service, no N+1

`PropertyReadinessService` (`Services/CompliancePropertyCard/`) owns the rule. `ForPropertiesAsync(propertyIds)`
answers every requested property in a fixed number of queries, whatever the number of properties:

- the properties (address, CHR, CVR);
- the property ids that have a counted area (R7's query, moved to one shared `internal static` so both use it);
- the live `PropertyWorker` links, then one SDK query for which of their sites are active;
- the Miljøteam setting and its tag (R11's lookup is private to the Grupper service, so its two-line read is
  repeated here rather than changing R11), then R11's batched membership lookup;
- the covering rollouts, and the live controls of live rollouts.

The card's readiness GET and the overview both call it, so the card and the tag can never disagree. The overview calls it
once for the rows it shows.

## API

All calls are under `api/backend-configuration-pn/compliance-module`. They are admin only and answer 404 while the
module is off.

- `GET properties/{id}/readiness` → `{ readyCount, readyTotal, items: [{ key, ok }], miljoeteamTagId }` on the new
  `CompliancePropertyReadinessController`. A missing or removed property answers 404 (`ComplianceLocationPropertyNotFound`,
  as the card). Items come in the table's order. `miljoeteamTagId` is set while Miljøteam is `ok`, so the button can
  open R11's dialog. The texts are the client's i18n keys.
- `GET properties` (R7): each row gets `readyCount` and `readyTotal`. They are filled in the controller, after R7's
  `IndexAsync`, from the same service. R7's area query moves to an
  `internal static` with no change in behaviour; R7's constructor and its tests stay as they are. No
  test builds `CompliancePropertiesController` by hand, so its new constructor argument breaks none.

## Screen

**Card.** In R6's slot `#compliancePropertyCardReadiness`, a box shows "Klar til drift: n af 5", a progress bar and
an expand toggle. Below it come the five items, each with a tick or an empty circle, and the item's button when the
item is missing. The box starts open when something is missing and closed when everything is there (Skallen). With
all five done, the box gets the "ok" colour and the `task_alt` icon. The box is read again after every save on the
card (its dialogs and actions). The slot stays empty when the read fails or has not arrived yet.

**Overview.** After the property's name link, a tag shows "n af 5", or "Klar" in the ok colour. It is shown only when
the row carries `readyTotal`: R7's existing unit spec mocks rows without it and pins the name cell's text, and
that spec is not edited.

Texts (da): "Klar til drift: {{n}} af {{m}}", "{{n}} af {{m}}", "Klar", "Stamdata (adresse, CHR, CVR)",
"Stalde og områder", "Medarbejdere med adgang", "Mindst én fra Miljøteam", "Kontroller sat op (Compliance)",
"Ret stamdata", "Sæt op i Opsætning ejendomme", "Giv adgang", "Vælg fra Miljøteam", "Sæt op i Compliance".

## Tests

- **Integration** (Testcontainers; `ComplianceWorkers` namespace with the `ComplianceModuleSwitchOn` prefix, because
  the service reads `WorkerGroupSettings` (PartEightTableGuard) and the rollout and area tables (NewTableGuard); this
  is R11's pattern). There is one test per item, true and false:
  - CHR or CVR missing;
  - no area and one counted area (the area rule itself is R7's, tested there);
  - no link, a removed link, a resigned worker;
  - Miljøteam missing (false, and the read writes no setting), a member with access;
  - a covering rollout, a removed rollout, live controls only, closed controls.

  Other tests: a fully ready property counts 5 of 5; several properties in one call each get their own answer; a
  removed property answers 404.
- **Unit** (C#): the controller has the module filter and admin role (covered by the existing reflection test, not
  edited).
- **Unit** (vitest): the readiness box (open or closed by default, the buttons per missing item, "Klar til drift:
  n af m") and the overview tag ("n af m", "Klar", none without `readyTotal`).
- **Playwright** (CI): a new property without CHR and CVR shows "0 af 5" in the overview, and the card's box is
  open and lists all five items with their buttons. After CHR and CVR are filled through "Ret stamdata", the box
  says "Klar til drift: 1 af 5" and the overview tag says "1 af 5". Each run uses unique names, CHR and CVR. Screenshots are taken for the before/after page.

## Left for later

- The eBoard item (EB phase): it goes into the same service and makes it "n af 6".
