# Compliance (ny): where the build differs from Skallen M6 (for Niels)

Date: 25 December (roadmap step N1). One list for Ejendomme, Medarbejdere, Skabeloner and logbook, and eBoard.
Each entry says what Skallen draws, what we build, why (René's ruling, by id), and what we need from you, if
anything. All rulings are final; this list is about updating the design, not about reopening them.

Background for every entry: existing customers must not see any change in what they already use. Everything new
sits inside the Compliance (ny) module, which is for administrators only and switched on per customer.

The build specs behind this list:
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-ejendomme-design.md`
and
`/home/rene/Documents/workspace/microting/eform-backendconfiguration-plugin/docs/superpowers/specs/2026-12-25-compliance-medarbejdere-design.md`.

## What blocks work

Only these entries hold up a build step. Everything else is a design update with no build block.

| Entry | What we need | Blocks |
|-------|--------------|--------|
| 23 (Q-EB1) | Redraws of Dagens overblik, the app's "Mine opgaver" and Rapport on the hold plan | EB0, EB6, EB7, EB8 |
| 27 (Q-EB4) | Stald picker with a taken stald; sketch of two holds per stald for later | EB4, EB10 |
| 16 (Q-S3) | Kontrolplan and Miljøteknologi checklists, Gyllebeholdere / Fodersystem content, new help texts | S3 |
| 9, 10 (X5, M1) | Final role names and rights per role, including who may change checklists | R17 |

## Ejendomme

**1. Areas keep their own names (E1).**
- Skallen: an area is "type + betegnelse"; renaming or closing a type changes every area; "afviger" and "Brug
  standard"; "Gemt – slår igennem alle steder"; area 1 is renamed "… 1" when area 2 is added. The eBoard mockups
  assume the same live model.
- We build: every area keeps its own name. A type gives the starting name, the kind and the default "Bruges i"
  (copied once when the area is made) and the colour (read live, also by eBoard later). A "Betegnelse" helper
  suggests "Slagtesvin 3", which the user may change. Closing a type ends no area. Area 1 is never renamed; new ones
  become "‹type› 2", "‹type› 3".
- Why: René kept ruling T1, so nothing that exists has to be renamed.
- From you: drop "afviger", "Brug standard" and "slår igennem alle steder", do not rename area 1, and show the area's
  own name with the type as a small label on the card and in eBoard.

**2. Compliance is a "Bruges i" column (E2).**
- Skallen: "Bruges i" columns eBoard, Adhoc, Halebid.
- We build: Compliance (first), Halebid; Adhoc once the Adhoc work is done; eBoard only in the eBoard phase.
- Why: the Compliance tick is how Compliance knows which areas get controls.
- From you: add Compliance as the first column on Områder, on the card and in Opsætning.

**3. Unticking a cell with several areas (E3).**
- Skallen: unticking a matrix cell sets it to 0 and closes every area of that type in one click.
- We build: a cell with 2 or more areas opens a short list of those areas with "Afslut" per area. Bulk never
  closes live controls; a refused cell is named in the result.
- Why: closing keeps history and must not end controls silently.
- From you: draw the per-area list for a cell with 2+ areas, and the refused cells in the result dialog.

**4. Ejer is a normal field (E4).**
- Skallen: "Ejer: ‹org› · Fra M6-CRM", read-only; "Navnet er adressen".
- We build: "Ejer (organisation)" is an editable field in Ny / Redigér ejendom. When a CVR is typed we try to
  prefill it from the CVR register; saving never depends on that. Navn is prefilled from the address and can be
  changed (old farm names stay).
- Why: there is no M6-CRM link now, and the CVR service is not reliable enough to depend on.
- From you: draw Ejer as an editable field, drop "Fra M6-CRM", and show Navn as a prefilled, editable field.

**5. No property import (E5).**
- Skallen: "Importér ejendomme" (from M6-CRM), the "Kilde" column, the "Ny" tag.
- We build: only "Ny ejendom". The empty list says "Der er ingen ejendomme endnu. Brug Ny ejendom."
- Why: import is postponed until a working register source exists.
- From you: mark the import flow and "Kilde" as later.

**6. The Opsætning draft lives in the browser (E7).**
- Skallen: the "kladde" is saved on the account.
- We build: the draft is kept in this browser tab until "Godkend og overfør". The server re-checks every cell, and a
  cell that someone else changed meanwhile is refused.
- Why: René chose a browser draft; nothing new is stored.
- From you: change "gemt på kontoen" wording, and draw the "antallet er ændret siden du åbnede siden" refusal.

**7. No "Slet ejendom" on the new page (X7).**
- Skallen: "Slet ejendom" in Redigér ejendom.
- We build: no delete on the new page. Deleting stays on the old Ejendomme page, which removes the property's areas
  as today (and now retries a failed clean-up).
- Why: René kept delete on the old page.
- From you: remove "Slet ejendom" from the new dialog.

## Medarbejdere

**8. No QR photo and no permanent delete (X3).**
- Skallen: "Tag billede med mobil" with a QR code and a phone page without login; "Slet permanent" and "Slet valgte
  (n)" on Ophørte.
- We build: the photo box has only "Vælg fil" and "Fjern billede", for a logged-in administrator. Ophørte offers only
  "Genansæt".
- Why: a photo link without login is a personal-data risk; permanent delete is out of v1.
- From you: remove the QR flow, foto.html and "Slet permanent", and drop "eller slettes derfra" from the Ophør text.

**9. Role names (X5).**
- Skallen: the role list has six names; Teamleder appears in the function standards and the eBoard data but not in
  the list; Produktionschef replaced Driftsdirektør on 21 December.
- We build: a role list that can grow, seeded with Ejer, Produktionschef, Driftsleder, Afsnitsleder, Medarbejder,
  Elev/medhjælper. Renaming later is a data change.
- Why: the names still move between files, so René did not want them fixed in code.
- From you: the final role names, and whether Teamleder is a role.

**10. Roles give no rights yet (M1).**
- Skallen: "Hverken hold eller grupper giver rettigheder – det gør rollen"; only Produktionschef or Ejer may change
  checklists; Driftsledelse makes its own eBoard tasks.
- We build: one role per employee, shown and filterable, with no effect on rights. The page stays for
  administrators only. The old Leder flag is unchanged and not shown.
- Why: rights per role are decided later with you (step R17).
- From you: the rights per role, including who may change checklists, and OK to hide the "det gør rollen" text until
  then.

**11. No "gruppe påkrævet" on import (M8).**
- Skallen: "Alle medarbejdere skal være i mindst én medarbejdergruppe"; a row without a group is "Fejl".
- We build: a row without a group is "Klar" with a warning, as Opret already allows.
- Why: import follows Opret.
- From you: remove the rule and the error from the import page.

**12. No welcome SMS (X4).**
- Skallen: "Send velkomst-sms med link til AppM6" on Opret and import.
- We build: nothing.
- Why: René: "Don't do anything here."
- From you: mark the SMS as not part of this build.

**13. Standard groups are offered, not seeded (M3).**
- Skallen: the eight standard groups are created automatically, and the old stable groups are deleted with their
  tasks moved.
- We build: an "Opret standardgrupper" button with a preview that skips names that already exist. Nothing is
  deleted or merged.
- Why: existing customers must not lose or see changed groups.
- From you: draw the preview and remove "De gamle stald-grupper slettes".

**14. Opsætning (Funktioner) switches only three things (M5).**
- Skallen: nine functions, all tickable, with "rollens standard" when there is no own choice; "gælder i WebM6 og
  AppM6".
- We build: Adhoc, Arkiv and Kemi can be ticked. Timeregistrering is set in Redigér, Halebid follows the property,
  Compliance follows the groups (all three read-only). eBoard says "kommer senere". Beskeder and Udstyr are not in
  this module. No role standard.
- Why: v1 writes only the switches that exist today.
- From you: show the read-only columns as such and drop "rollens standard" and "gælder i WebM6 og AppM6".

**15. "Ansættelsesdato" is required on Opret only (HIRE).**
- Skallen: "Ansættelsesdato *" on Opret and Redigér.
- We build: required on Opret. On Redigér an employee without a date can still be saved and sees "Ansættelsesdato
  mangler".
- Why: employees made before this page have no date, and editing them must not be blocked.
- From you: show it as a warning, not an error, on Redigér.

## Skabeloner and logbook

**16. Microting's Miljøtilsyn checklists are read-only (Q-S3).**
- Skallen: Microting checklists "kan redigeres og kopieres, men ikke slettes"; the konsol says "kunden kan rette det
  bagefter".
- We build: read-only with "Kopiér til egen". Microting's legal fixes update them for every customer in place.
- Why: René kept the built model.
- From you: redraw the help text, the row tooltip and the konsol text; and deliver the Kontrolplan and Miljøteknologi
  checklists plus the Gyllebeholdere and Fodersystem content (this blocks step S3).

**17. A logbook is placed on a property (Q-S1).**
- Skallen: every logbook is on every Compliance property with no setup.
- We build: a logbook is put on chosen properties in Program, like a control with no frequency and no deadline. The
  app's "Hvilken logbog?" shows only that property's logbooks.
- Why: René's ruling.
- From you: draw the logbook placement in Program.

**18. The "+" in the app holds only "Opret logbog" (Q-S5).**
- Skallen: "+" with Opret logbog, Stempl ind, Ny adhoc opgave, Scan udstyr, Foto til arkivet.
- We build: the field-worker app gets "Opret logbog" only. The others stay in their own apps for now.
- Why: René chose the field-worker app, with new entries behind a capability.
- From you: redraw the "+" sheet with one entry.

**19. "Andet …" frequency is built, with "Altid" as the default (Q-S6).**
- Skallen: "Vis feltet" with "Andet …"; a new field starts as "Hver dag".
- We build: "Hver N dage / uger / måneder" (days 1-365, weeks 1-52, months 1-24). A new field still starts as
  "Altid".
- Why: René asked for the day unit and free N. "Hver dag" as a default would make the whole control run daily,
  because the most frequent field decides how often a control runs.
- From you: change the default to "Altid", and consider a hint that "Hver N. dag" makes the control daily.

**20. "Logbog" next to "00. Logbøger" (Q-S8).**
- Skallen: uses "Logbog" for unplanned registrations.
- We build: as drawn. The new logbook goes over the app's new connection and is never put in the old "00. Logbøger"
  device folder.
- Why: re-checked on René's request: "00. Logbøger" appears only as a folder name in the old admin pages.
- From you: nothing. The word is free to use in the app.

**21. Translation into every active language (Q-S9).**
- Skallen: English and Ukrainian only ("rumænsk og polsk droppet").
- We build: every language the customer has active.
- Why: otherwise a worker with another app language gets Danish checklists.
- From you: update the translation text.

**22. Logbooks come before eBoard (Q-S10).**
- Skallen: the three checklist types appear equal and at once.
- We build: Ejendomme and Medarbejdere first, then logbooks, then role rights, then eBoard. "eBoard-opgave" is not
  offered in "Ny tjekliste" until the eBoard phase.
- Why: René's order.
- From you: nothing, for planning only.

## eBoard

**23. The hold plan is the model; three screens need redraws (Q-EB1).**
- Skallen: the Plan uses the hold plan (grupper.html), but Dagens overblik, the app and Rapport use the old
  per-employee board.
- We build: the hold plan only. Each task is a placement in a hold's column: Ledig → Taget (first to take it gets
  it) → Udført, with done delopgaver.
- Why: René's ruling.
- From you: redraw Dagens overblik, the app's "Mine opgaver" (and say whether arbejdsopgaver-uge goes or becomes
  "Min uge") and Rapport (grouped by stald, then by hold) on that model, and define "Giv til …" for it. This blocks
  EB0, EB6, EB7 and EB8.

**24. The old board is not built (kalender-ny).**
- Skallen: kalender-ny.html with its stald leader and tablet mode, and arbejdsopgaver-uge.html in its current form.
- We build: neither.
- Why: follows from entry 23 (Q-EB1).
- From you: nothing, unless parts of it should live on in the redraws.

**25. Ret hold gives no access (Q-EB2).**
- Skallen: Ret hold lists "Uden adgang til ‹ejendom›" with "Får adgang, hvis du tilføjer dem".
- We build: only people who already have access to the property can be added. One line instead: "Giv adgang til
  ejendommen under Medarbejdere først".
- Why: access is granted in one place only.
- From you: remove "Får adgang …"; show people without access greyed with a pointer to Medarbejdere, if at all.

**26. Done points are kept when a checklist changes (Q-EB3).**
- Skallen: does not say; the mockup keeps done delopgaver by position.
- We build: open tasks show the newly published points; done points and done tasks keep what was ticked, also a
  point that was later removed.
- Why: René's ruling.
- From you: draw a removed-but-done point (for example struck through, "fjernet fra tjeklisten") in the app redraw.

**27. One hold per stald for now (Q-EB4).**
- Skallen: the text says "ét hold, én stald", but the mockup lets two holds share a stald.
- We build: the data allows several holds per stald later; the screens and the server allow one in v1.
- Why: René: design for several, allow one for now.
- From you: draw how the stald picker shows a stald that already has a hold (blocks EB4), and sketch a stald with two
  holds on Plan, Dagens overblik and Rapport, so v2 is only a design job (EB10).

**28. Fravær is entered by hand (Q-EB5).**
- Skallen: "indtil eBoard er koblet på Microting Time".
- We build: as drawn. Fravær entered in eBoard is not sent to Microting Time in v1.
- Why: René's ruling.
- From you: keep the text.

**29. No eBoard tick per employee (Q-EB7).**
- Skallen: "funktionen eBoard" per employee in Opsætning (role default or own choice); the card's Medarbejdere tab
  says "adgang til ejendommen og funktionen eBoard".
- We build: being on a hold is the eBoard access. The Opsætning eBoard column is read-only: "Hold: ‹navn›" with the
  link "Ret i Hold" (until then "kommer senere").
- Why: René's ruling.
- From you: change the tab text to "medlemmer af ejendommens hold" and draw the column as read-only. Note: this is
  not the area's "eBoard" tick in "Bruges i" (entry 2), which stays and comes with the eBoard phase.

## Mockup bugs

**30. D1: a Driftsleder's eBoard task lands in a missing folder.**
- Skallen: "Ny eBoard-opgave" and "Kopiér" by a Driftsleder put the task in the folder "eb", which the seed deletes.
  The task then shows only under "Alle skabeloner", not under "Uden mappe".
- We build: tasks always belong to a folder that exists, or to "Uden mappe".
- From you: fix the mockup.

**31. D2: a field copied into a logbook can stay hidden.**
- Skallen: "Kopiér som Logbog" keeps each field's "Vis feltet". The logbook editor hides that setting, so a field
  set to "Aldrig" stays hidden with no way to change it.
- We build: copying or switching to Logbog clears the field frequencies.
- From you: fix the mockup.

**32. D3: Opsætning offers logbooks as planned controls.**
- Skallen: the template picker in kontroller_opsaet.html (19 December copy) lists Logbog templates, against "Ingen
  frekvens".
- We build: only planned controls can be picked; logbooks are placed through their own link (entry 17).
- From you: fix the mockup.
