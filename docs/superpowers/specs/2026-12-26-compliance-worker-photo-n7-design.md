# N7 (phase 8h): employee photo, build design

Status: design for roadmap step N7. Size M. Deps: R9 (the Medarbejdere view, merged on stable: #1674-#1677) and N4
(`WorkerProfile.PhotoKey` in EformBackendConfigurationBase 11.0.20, already referenced by the plugin). No migration.
Rulings: X3 in the M6 answers page ("v1: upload when logged in only, no 'Slet permanent'"). Its consequence for this
step: photo upload ("Vælg fil", "Fjern billede") goes in Redigér through an authenticated, admin-only endpoint; the
key goes in `WorkerProfile.PhotoKey`; the QR / `foto.html` link without login, the ⋮ item "Tag billede med mobil",
"Slet permanent" and "Slet valgte (n)" are not built. Where this spec makes a choice X3 leaves open, it is marked
*(my call)*.

## Hard rule

**No existing tenant may see any change in what they already use.**

- Everything new sits on the R9 view, behind the Compliance (ny) switch: one new controller
  `ComplianceWorkerPhotosController` with `[Authorize(Roles = EformRole.Admin)]` and
  `[ServiceFilter(typeof(ComplianceModuleFilter))]` under `api/backend-configuration-pn/compliance-module`. The
  reflection test `ComplianceModuleControllersTests` covers it without being edited, and `AnonymousSurfaceTests`
  pins that no new action is anonymous.
- The old Medarbejdere page, its dialogs and endpoints, the Adhoc and Kemi photo code and `IAdhocPhotoStorage` are not
  touched. N7 only reads `IAdhocPhotoStorage` through DI.
- Only `WorkerProfiles` is written, and only by the new view (the `PartEightTableGuard` already enforces that).

## Storage

Same pattern as the Kemi place photo (`ChemicalInventoryService.SaveLocationPhotoAsync`): the bytes go through the
registered `IAdhocPhotoStorage` (`AdhocPhotoStorage`: S3 through `Core.PutFileToS3Storage` when the SDK setting
`s3Enabled` is true, else local disk), and the profile stores the file name.

- Key: `worker-photo-{siteId}-{guid:N}.jpg`. A new name per upload, so a cached image never shows an old
  photo. `WorkerProfile.PhotoKey` holds it.
- "Fjern billede" sets `PhotoKey = null`. Replacing a photo overwrites the key. The old object stays in the bucket,
  as removed Adhoc and Kemi photos do today: the SDK has no S3 delete and the shared storage seam has none
  *(my call; see open point 1)*.
- CI has no S3: the PR workflow's SDK fixture ships `s3Enabled=false`, so the integration tests and Playwright run the
  local-disk branch of the same `AdhocPhotoStorage`. That is how every photo test in the plugin runs today; N7 adds
  no S3 to CI (no Garage, no MinIO).

## Rules *(my call where not drawn)*

- Upload only for an **active** worker (Redigér exists only on Aktive). A resigned or unknown site answers
  `ComplianceWorkerNotFound`. A legacy worker without a profile gets one (with initials) on the first upload, through
  the same `SaveProfileAsync` path Redigér uses.
- The file must be `image/jpeg`, start with the JPEG magic bytes `FF D8 FF`, be non-empty and at most 5 MB. Anything
  else answers `ComplianceWorkerPhotoInvalid` and stores nothing. The magic-byte check is stricter than Kemi's on
  purpose: the bytes are served back to the browser as `image/jpeg`. JPEG only, because the browser always sends one
  (below). The request is capped at 5 MB plus 1 MB for the multipart envelope, as `ChemicalsController` does.
- The browser crops the chosen file to a centred square and scales it to 400 × 400 JPEG (quality 0.82) before upload,
  as Skallen does, so a phone photo of several MB is sent as about 50 KB. A file the browser cannot decode shows
  "Billedet kunne ikke læses" and sends nothing.
- "Fjern billede" loads the existing, not removed profile directly (active or resigned worker) and clears the key; it
  never calls `SaveProfileAsync`, so it never creates or revives a profile. With no photo it is a no-op success.
  Upload goes through `SaveProfileAsync` like Redigér, so an upload revives a removed profile exactly as a Redigér
  save does.
- Serving: `GET` streams the bytes as `image/jpeg` with `Cache-Control: no-store`; no photo, no profile
  or a removed profile is a bare 404. There is no public, signed or QR URL. The browser reads it with the admin's
  bearer token (`ApiBaseService.getBlobData`) and shows an object URL, as the tail-bite photos do.

## API

All under `api/backend-configuration-pn/compliance-module`, admin, 404 while the module is off. Refusals on the
writes answer HTTP 200 with `success = false` and a localised message (`ComplianceModuleResponses`), as R9 does.

| Call | Body | Answer |
|---|---|---|
| `POST workers/{siteId}/photo` | multipart `file` | `{ photoKey }` |
| `DELETE workers/{siteId}/photo` | | |
| `GET workers/{siteId}/photo` | | the image, or 404 |

Refusal keys (Resources/localization.json): `ComplianceWorkerPhotoInvalid`, `ComplianceWorkerPhotoNotFound`.

`WorkerListRow` gains `photoKey` (null without a photo; optional, `photoKey?: string | null`, in the TypeScript model so
the R9 specs' row literals still compile). The client uses it as the cache key, so the list fetches each
photo once and fetches again only after a change.

## Code

- `Services/ComplianceWorkers/ComplianceWorkerPhotoService.cs` (new): upload, remove, read, and the file rule and the
  file name as internal static methods (unit tested). It depends on `ComplianceWorkersService` (for the active-worker
  lookup and `SaveProfileAsync`, made `internal`), `IAdhocPhotoStorage`, the plugin DbContext and `IUserService`.
  `ComplianceWorkersService`'s constructor is unchanged, so the R9 integration tests are not edited. Registered in
  `ComplianceWorkersRegistrations`.
- `Controllers/ComplianceWorkerPhotosController.cs` (new).
- `ComplianceWorkersService.Row` fills `PhotoKey`.

## Screens

Skallen ("Skallen for M6 (kopi)", `adm/medarbejdere.html`) draws a photo box at the top of Redigér: a 64 px round
avatar (photo, or the initials), "Billede", the note, and the buttons "Tag billede med mobil", "Vælg fil" and, with a
photo, "Fjern billede"; the list shows the photo as a small round avatar next to the name.

Built:

- New `ComplianceWorkerAvatarComponent` (`workers-page/worker-avatar/`): the photo as a round image when the row has a
  `photoKey`, else today's initials badge, unchanged (same element, classes and ids, so the R9 tests keep passing).
  Used in the list's Navn column and in the dialog. The bytes are read through `ComplianceWorkersService` (the
  service the R9 specs already mock) and cached per `photoKey` with the tail-bite page's `TailBitePhotoBlobs`
  (imported, not moved). Nothing is fetched without a `photoKey`, so the R9 specs need no new providers.
- Redigér's photo box (`#complianceWorkerPhotoBox`) is shown for every Redigér. A legacy worker without initials shows
  an empty avatar and no initials note until its first save. It keeps the initials badge and the note "Uden billede vises initialerne MLU", adds the heading
  "Billede", "Vælg fil" (`#complianceWorkerPhotoChoose`, a file input for any image the browser can read) and, with a photo,
  "Fjern billede" (`#complianceWorkerPhotoRemove`). Upload and remove take effect at once (as Skallen does), not on
  Gem; a dialog that changed the photo closes with `photoChanged`, and the page then reloads its list.
- Not built (X3): "Tag billede med mobil" in the box and in the ⋮ menu, the QR dialog, `foto.html`.
- Opret has no photo box (Skallen draws none).
- Texts: `Compliance workers: Photo`, `…: Choose file`, `…: Remove photo`, `…: The photo could not be read`,
  `…: Photo of {{name}}` in da, en-US, de-DE and uk-UA; server key `ComplianceWorkerPhotoInvalid`.
- No module tab; no new global SCSS (the avatar's size and roundness are component styles).

## Tests

- **Unit** (`BackendConfiguration.Pn.Test`, new `WorkerPhotoTests`): JPEG accepted; PNG, another type, wrong magic
  bytes, empty and over 5 MB refused; the file name carries the site id and is new per call.
- **Unit** (vitest, new spec files only): the avatar shows the initials badge without a photo and the image with one;
  Redigér's photo box uploads the scaled file, shows "Fjern billede", removes, and closes with `photoChanged`.
- **Integration** (CI, new `ComplianceWorkers/ComplianceWorkerPhotoServiceTests` on `LederWorkerTestBase`, real
  `AdhocPhotoStorage`): upload then read round-trips and the list row carries the key; a second upload gets a new key;
  remove clears it and the read is not found, a second remove succeeds; invalid files store nothing; a legacy worker
  gets a profile with initials on its first upload; a resigned worker is refused.
- **Playwright** (CI, shard zp, new `compliance-medarbejdere-photo.spec.ts`): the photo `GET` without a token is
  refused; Redigér without a photo shows the initials and no "Fjern billede"; "Vælg fil" uploads, the dialog and then
  the list show the image; "Fjern billede" brings the initials back and the `GET` answers 404. The spec captures
  `medarbejdere-foto-uden-liste`, `medarbejdere-foto-uden-rediger`, `medarbejdere-foto-med-rediger` and
  `medarbejdere-foto-med-liste` into the folder the PR workflow uploads. Its worker's name gives initials no other zp
  spec uses.

No existing test is edited.

## Open point for René

1. Removing or replacing a photo leaves the old object in the bucket (personal data that no page shows any more).
   Deleting it needs an S3 delete in eform-sdk `Core` and a delete on the storage seam, used by Adhoc, Kemi and this
   step alike. Recommendation: ship N7 as above, then add `Core.DeleteFileFromS3Storage` in the SDK and call it from
   all three in one follow-up.

## Before and after

One claude.ai page with the four CI screenshots above: list and Redigér without a photo (before) and with one (after).
