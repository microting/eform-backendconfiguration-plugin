# C1: rules 4c — number limits with operators, own task text, evidence on the follow-up, "Tilføj kommentar eller billede"

Status: design and build plan for roadmap step C1 (Compliance (ny), phase 4c, size M). Deps done: A1 (flutter-eform
with field rules, PR #1045), R4 (AdhocTaskPlaces, the follow-up carries the control's area), L2 (base release C:
`FieldRuleCondition` 6-9). Base is 11.0.26. Admin-only on the web, as the whole roadmap.

Design source: the original Skallen "Skallen for M6", `adm/kontroller_skabeloner.html` (read 27.12, Niels' update):

- A Tal field has "Grænseværdier": any number of limits, each an operator (Under `<`, Højst `<=`, Over `>`,
  Mindst `>=`) and a value, with the field's unit. Per limit: Kræv billede, Kræv kommentar, Ny adhoc opgave, Ny
  påmindelse. "Den målte værdi kommer med i opgaven."
- "Ny adhoc opgave" (limits and answers alike) has "Opgavetekst", "Tildel til medarbejdergruppe" (or "Lederen fordeler
  (Til fordeling)") and "Haster". "Opgaven oprettes, når kontrollen gemmes, med ejendom, område, billede og kommentar
  fra kontrollen."
- "Nederst i alle tjeklister: rækken 'Tilføj kommentar eller billede', hvor medarbejderen kan tilføje en kommentar og
  billeder, hvis de vil." In the phone: a collapsed row "Tilføj kommentar eller billede" that opens to "Kommentar"
  and "Billede" ("Tag billede"), with a summary ("Kommentar · 2 billeder") while collapsed.
- The phone says what a fired rule will do: "Når du gemmer, oprettes adhoc-opgaven "<tekst>" [Haster] til <gruppe |
  din leder til fordeling>." and "Når du gemmer, oprettes en påmindelse om <tid>".

## Hard rules

- No existing tenant sees a change in what they use. Everything is behind the Compliance (ny) switch, as 4b.
- **Old apps and existing rules are unchanged.** An app that does not announce the new rules capability gets exactly
  today's wire (no condition 6-9, no new field). A rule saved before C1 makes the same hit and the same follow-up as
  today (same title, no photos, same description).
- The server never refuses a completion because of a rule (4b).
- No migration: everything new fits in existing columns (`FieldRule.ConditionValue`, `FieldRule.ActionValue`, the case
  envelope JSON). No base release.

## Decisions (my calls; nothing left that only René can answer)

1. **How an app announces it (the "newer rules capability").** Reads carry no client flag today, so the app sends a
   gRPC request header on every call: `x-client-capabilities: field_rules_2` (comma-separated tokens; unknown tokens
   ignored). One interceptor in the app, no proto change per request, and it also covers the logbook RPCs L4 is
   building. The server lists `field_rules_2` in `GetServerInfo` only with `field_rules` (same switch), last (after
   `logbooks`), and only to a request that announces it, so an old app's handshake answer is today's byte for byte.
   The app uses the new paths only when the server lists it, and the server sends the new wire only when the request
   announces it.
2. **Wire for an announcing app** (`FieldRuleWire`, new optional fields; an old app never gets them):
   conditions 6-9 with `condition_value` = the invariant number ("5", "25.5"); `follow_up_title = 5` (the own text, or
   today's default title "<kontrol> – <felt>" without the control name, i.e. the field label), `urgent = 6`,
   `group_name = 7` (the worker group's name; empty = "til fordeling"), `days = 8` (CreateFollowUp: deadline days;
   SendReminder: reminder days). For a non-announcing app conditions 6-9 are left out (as an unknown condition would
   be) and fields 5-8 are never set, so its bytes are today's. ListChanges folds the client's level into the control
   row hash, so an app that upgrades gets the fields sent again.
3. **Limits are stored as rules.** One `FieldRule` per (limit, action): `Condition` 6-9, `ConditionValue` the
   invariant number (a comma is accepted and stored as a point), only on a Number field, no Min/Max needed. The 4b
   conditions (Under minimum, Over maximum, Uden for grænserne) and Min/Max stay as they are (existing rules keep
   working, and Min/Max stay the app's display hint).
4. **Own task text and "with evidence" live in `ActionValue`** (CreateFollowUp only), grammar
   `days[;g=<tag>][;u=1][;c=1][;t=<text>]`. `t=` is the rest of the string: 1..200 characters after trim, no line
   break. `c=1` means "the follow-up carries the round's photos and comment". The web editor shows it as a checkbox
   "Med billeder og kommentar fra kontrollen" on every follow-up; it is ticked by itself when a limit row (decision
   8) is made a follow-up, as Skallen's "Grænseværdier" carry photo and comment. A 4b-condition row made a follow-up
   stays bare (`"3"`) unless the admin ticks it, and a rule loaded from the database keeps its value, so a rule saved
   before C1 never gains photos or a comment by itself (hard rule; the 4b editor specs and e2e pin `"3"` and
   `"7;g=<id>;u=1"`). A value without `t=`/`c=` parses and formats exactly as 4b's.
5. **Follow-up content.** Title: the own text when set, otherwise today's "<kontrol> – <felt>". With `c=1`:
   - Photos: the round's photos, in upload order: live uploads of the round's Picture fields and the round's free
     photos (decision 6), at most 10, read from storage; a photo that cannot be read is skipped and logged (ids only),
     the follow-up is still made.
   - Comment: the description gets a second line "Kommentar: <event comment>".
   - An office registration's hits ("Registrér på kontoret") carry neither: the office has no case photos, and its
     note is already the office's own text.
   - Area: already sent since R4 (`ControlFollowUpArea`).
   The same applies to logbook follow-ups (L3) with their entry's case; a logbook has no area.
6. **Free photos ("Tilføj kommentar eller billede").** The comment of the row is the event comment that exists today
   (`SetComment` / `CompleteEventRequest.comment`), so it already counts as comment evidence. A photo of the row is an
   event photo with no field: `UploadPhotoMeta.free = 9` (with `field_id = 0`). The server then writes no
   `FieldValue` row, only the envelope entry, marked `"free": true` (the key is written only when true, so every
   other envelope is byte-identical). Accepted only on a control-template form with the switch on; otherwise
   `INVALID_ARGUMENT` before anything is stored. An old server would ignore field 9 and bind the photo to the first
   Picture field, so the app sends it only when the server lists `field_rules_2`. `RemovePhoto` works by slot as
   today. A free photo counts as photo evidence for every rule (a free photo can only come from a new app).
7. **The photo demand in the new app.** As 4b, plus: a free photo satisfies it too. On a round without a Picture
   field the demand opens the "Tilføj kommentar eller billede" row with "Billede kræves" but still does not block
   "Afslut" (René's 4b ruling Q2 "warn only" stays; the server records `EvidenceMissing` if none is given). A demanded
   comment opens the row and blocks as today.
8. **Web editor.** The existing row editor stays (no redesign into Skallen's grouped cards in C1). A Number field
   gets a second button "+ Grænse" next to "+ Betingelse": it adds a limit row whose condition list is "Under",
   "Højst", "Over", "Mindst", with a value box and the unit (Skallen's "Grænseværdier" list). "+ Betingelse" and its
   condition list stay exactly as in 4b. A follow-up gains "Opgavetekst" (placeholder: the field label) and the
   evidence checkbox (decision 4); under the field list an info line says the free row is at the bottom of every
   control in the app.

## Server (plugin)

- `ComplianceTemplateValidator.ValidateRule`: lift the 6-9 refusal; Number only (`RuleConditionNotForFieldType`
  otherwise); `ConditionValue` required and a number (`RuleLimitNotANumber`, new key); stored normalized. `t=`/`c=`
  only on CreateFollowUp (`RuleOptionsOnlyForFollowUp`), text length/line break (`RuleTextInvalid`, new key).
- `RuleActionValue`: `Text`, `CarriesEvidence`; `TryParse`/`Format` round-trip.
- `ControlRuleEvaluator`: 6-9 compare the answer with `ConditionValue`.
- `ControlFieldWire.Apply(field, facts, rules2)`; `EnrichControlFieldsAsync` and `LogbookEntryService.ListLogbooks`
  read the header through `IHttpContextAccessor` (`ClientRules.Announces`); `RowHashWithRules` and the logbook etag
  fold it in.
- `GetServerInfo`: `field_rules_2` last, with `field_rules`, only to an announcing request.
- `UploadPhoto`: `meta.Free`.
- `ControlRuleRunner.HasPhotoAsync`: or a live free photo in the envelope.
- `ControlRuleConsequences`: title, photos, comment as decision 5 (new `ControlCaseEvidence`).
- Angular: `field-rules` component and its model, i18n in da/en/de/uk.

## App (flutter-eform)

- `ClientCapabilitiesInterceptor` sends the header on every call.
- `ServerCapabilities.supportsFieldRules2`.
- `field_rules.dart`: conditions 6-9; `firedFollowUps(event)` for the notices.
- Task page: notices under a field whose CreateFollowUp/SendReminder rule fires (only when fields 5-8 are present);
  the "Tilføj kommentar eller billede" row at the bottom of a control round when the server lists `field_rules_2`
  (comment = event comment; photos = free photos, local `fieldId = -1`, uploaded with `free = true`).
- Old servers and non-control rounds: nothing new.

## Tests (new only)

One existing test is removed, as the brief's "C1 lifts it" says: `LogbookEntryStepsTests.ValidateField_LimitOperators_RuleInvalid`
pinned L3's refusal of conditions 6-9.

- Unit (`BackendConfiguration.Pn.Test`): validator 6-9 (accepted on Number, refused elsewhere, value required and a
  number, comma normalized), `RuleActionValue` grammar (round trip, 4b values unchanged, text rules), evaluator 6-9
  (each operator at, below and above the value), wire (level 1 leaves 6-9 out and sets no new field; level 2 sends
  them), header parsing.
- Integration, namespace `ControlSets` (`INT/ControlSets/Rules/ControlFollowUpC1Tests`): a limit rule fires and makes
  a hit; a follow-up with own text gets that title; with `c=1` it carries the round's photos and the comment; a rule
  without `c=1` makes today's follow-up; a free photo is stored without a field value and counts as evidence; a free
  photo on a non-control form (or naming a field) is refused; GetServerInfo lists `field_rules_2` last only to an
  announcing request with the switch on; GetEvent sends a limit rule and fields 5-8 only to an announcing app.
- Angular Vitest: the four operators, the value box, Opgavetekst, `c=1` on a new follow-up rule, a loaded rule
  unchanged.
- App: `flutter test` for the conditions, the notices, the row, the interceptor and the free upload payload.
