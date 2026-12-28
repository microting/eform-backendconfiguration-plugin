import {Component, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {ToastrService} from 'ngx-toastr';
import {Subscription, catchError, finalize, from, of, switchMap} from 'rxjs';
import {CommonDictionaryModel} from 'src/app/common/models';
import {
  DEFAULT_ROLE_KEY,
  WorkerCoverageModel,
  WorkerLanguageOption,
  WorkerListRow,
  PropertyTownGroup,
  WorkerPropertyRefModel,
  WorkerReferencePeriod,
  WorkerRoleModel,
  WorkerSaveModel,
  WorkerSaveResultModel,
  WorkerTakeoverChoice,
  WorkerTakeoverModel,
  applyRefusal,
  isReferencePeriod,
  languageShortCode,
  propertyTownGroups,
  workerFullName,
} from '../../../models/compliance-workers.models';
import {
  RoleChangePreviewModel,
  roleStandardFunctionLabel,
} from '../../../models/compliance-role-rights.models';
import {complianceErrorText, requireSuccess} from '../../../services/compliance-errors';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';
import {squareJpeg} from '../worker-photo/worker-photo-image';
import {ComplianceWorkerPhotoComponent} from '../worker-photo/worker-photo.component';
import {ComplianceWorkerTakeoverComponent} from '../takeover/takeover.component';

/** squareJpeg could not decode the chosen file: nothing was sent. */
const PHOTO_UNREADABLE = Object.freeze({photoUnreadable: true});


export interface WorkerDialogData {
  /** Absent: "Opret medarbejder". Present: "Redigér" of this row. */
  row?: WorkerListRow | null;
  roles: WorkerRoleModel[];
  tags: CommonDictionaryModel[];
  /** Every live property; the picker groups them by town. */
  properties: WorkerPropertyRefModel[];
  /** "Sprog i appen" (workerLanguageOptions): Dansk, Engelsk and Ukrainsk first. */
  languages: WorkerLanguageOption[];
}

/**
 * What the dialog closes with: the save's result, or "Ophør medarbejder" asked from Redigér; `photoChanged` when a photo
 * was uploaded or removed (that takes effect at once, so even a cancel may leave the list stale).
 */
export interface WorkerDialogResult {
  saved?: WorkerSaveResultModel;
  resign?: true;
  photoChanged?: true;
}

/**
 * "Opret medarbejder" and "Redigér", sections Person, Kontakt, Adgang og grupper and Tid (spec R9, Screens; P2: the
 * property picker searches and groups by town, the 48 t period is two radios, 4 måneder for Opret). Opret requires
 * Fornavn, Efternavn, Mobilnummer, Ansættelsesdato and at least one property; Redigér the same without Mobilnummer
 * and Ansættelsesdato, and warns when the worker has no hire date yet. A worker in no group can be saved,
 * with a note. Save posts once; a refusal keeps the dialog open with the server's reason (the host also toasts it);
 * warnings of a successful save are shown as toasts. When Redigér would leave a group without coverage (R10), the
 * dialog shows "Vælg, hvem der overtager" in place of the form and saves again with the takeovers.
 */
@Component({
  selector: 'app-compliance-worker-dialog',
  imports: [
    FormsModule, MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe, ComplianceWorkerPhotoComponent,
    ComplianceWorkerTakeoverComponent,
  ],
  templateUrl: './worker-dialog.component.html',
})
export class ComplianceWorkerDialogComponent {
  private dialogRef = inject<MatDialogRef<ComplianceWorkerDialogComponent, WorkerDialogResult>>(MatDialogRef);
  private service = inject(ComplianceWorkersService);
  private toastr = inject(ToastrService);
  readonly data = inject<WorkerDialogData>(MAT_DIALOG_DATA);

  readonly row = this.data.row ?? null;
  readonly isEdit = !!this.row;
  readonly fullName = this.row ? workerFullName(this.row) : '';

  firstName = this.row?.firstName ?? '';
  lastName = this.row?.lastName ?? '';
  employeeNo = this.row?.employeeNo ?? '';
  roleId: number | null = this.row ? this.row.roleId ?? null : this.defaultRoleId();
  hireDate = this.row?.hireDate ?? '';
  phoneNumber = this.row?.phone ?? '';
  email = this.row?.email ?? '';
  languageCode = this.row?.languageCode || this.data.languages[0]?.languageCode || 'da';
  /** Opret starts at 4 måneder; Redigér shows what is stored (none for a worker made on the old page). */
  referencePeriodMonths: WorkerReferencePeriod | null = this.row ? this.initialPeriod() : 4;
  tagIds = new Set<number>(this.row?.tags.map(t => t.id) ?? []);
  propertyIds = new Set<number>(this.row?.properties.map(p => p.id) ?? []);

  /** "Søg ejendom". */
  propertySearch = '';

  readonly shortCode = languageShortCode;
  /** "Referenceperiode for 48 timers reglen". */
  readonly periods: {months: WorkerReferencePeriod; label: string}[] = [
    {months: 4, label: 'Compliance workers: 4 months'},
    {months: 12, label: 'Compliance workers: 12 months'},
  ];

  saving = false;
  error: string | null = null;
  /** R17b, Redigér: what saving the chosen role changes in the worker's functions; null until asked. */
  roleChange: RoleChangePreviewModel | null = null;
  private roleChangeRequest?: Subscription;
  /** R10: the gaps the server answered with; the takeover step is shown while set. */
  coverage: WorkerCoverageModel | null = null;
  /** R10: the choices of the takeover step, kept across "Tilbage" and a second coverage refusal. */
  kept: WorkerTakeoverModel[] = [];

  /** Redigér's photo (N7): uploaded and removed at once, not on Gem. */
  photoKey = this.row?.photoKey ?? null;
  photoBusy = false;
  private photoChanged = false;
  /** The crop and scale before upload; a spec swaps it, since jsdom cannot decode images. */
  scalePhoto: (file: Blob) => Promise<Blob> = squareJpeg;

  /** Redigér of a worker made before the view: no "Ansættelsesdato" yet. */
  get hireDateMissing(): boolean {
    return !this.hireDate && !!this.row?.hireDateMissing;
  }

  get canSave(): boolean {
    return !this.saving
      && !!this.firstName.trim()
      && !!this.lastName.trim()
      && this.propertyIds.size > 0
      && (this.isEdit || (!!this.phoneNumber.trim() && !!this.hireDate));
  }

  get model(): WorkerSaveModel {
    return {
      firstName: this.firstName.trim(),
      lastName: this.lastName.trim(),
      employeeNo: this.employeeNo.trim(),
      phoneNumber: this.phoneNumber.trim(),
      email: this.email.trim(),
      languageCode: this.languageCode,
      roleId: this.roleId,
      hireDate: this.hireDate || null,
      referencePeriodMonths: this.referencePeriodMonths,
      // In the pickers' order, so the request does not depend on the order of the clicks.
      propertyIds: this.data.properties.map(p => p.id).filter(id => this.propertyIds.has(id)),
      tagIds: this.data.tags.map(t => t.id).filter(id => this.tagIds.has(id)),
    };
  }

  /** "+ Arkiv, − Kemi": the functions the role change moves to the new role's standard. */
  get roleChangeText(): string {
    return (this.roleChange?.changes ?? [])
      .map(x => `${x.value ? '+' : '−'} ${roleStandardFunctionLabel(x.fn)}`).join(', ');
  }

  readonly functionLabel = roleStandardFunctionLabel;

  /** R17b, Redigér: asks what the new role would change (nothing while the switch is off). */
  onRoleChange(): void {
    this.roleChange = null;
    this.roleChangeRequest?.unsubscribe();
    if (!this.row) {
      return;
    }
    const roleId = this.roleId;
    this.roleChangeRequest = this.service.roleChange(this.row.siteId, roleId).pipe(
      requireSuccess(),
      catchError(() => of(null)),
    ).subscribe(result => {
      if (roleId === this.roleId) {
        this.roleChange = result?.model ?? null;
      }
    });
  }

  /** The property picker: the properties the search finds, by town. */
  get propertyGroups(): PropertyTownGroup[] {
    return propertyTownGroups(this.data.properties, this.propertySearch);
  }

  /** "Vælg alle viste": every property the search shows gets access. */
  selectAllShown(): void {
    this.propertyGroups.flatMap(g => g.properties).forEach(p => this.propertyIds.add(p.id));
  }

  toggle(set: Set<number>, id: number): void {
    if (!set.delete(id)) {
      set.add(id);
    }
  }

  save(): void {
    if (!this.canSave) {
      return;
    }
    this.send(this.model);
  }

  /** R10: "Overtag og gem" / "Gem uden at tildele". */
  takeOver(choice: WorkerTakeoverChoice): void {
    this.kept = choice.takeovers;
    this.send({...this.model, ...choice});
  }

  /** R10: "Tilbage" from the takeover step. */
  backToForm(kept: WorkerTakeoverModel[]): void {
    this.kept = kept;
    this.coverage = null;
  }

  private send(model: WorkerSaveModel): void {
    this.saving = true;
    this.error = null;
    const call = this.row ? this.service.update(this.row.siteId, model) : this.service.create(model);
    call.pipe(requireSuccess(), finalize(() => (this.saving = false))).subscribe({
      next: result => {
        for (const warning of result.model?.warnings ?? []) {
          this.toastr.warning(warning);
        }
        this.close({saved: result.model});
      },
      error: e => applyRefusal(this, e, complianceErrorText),
    });
  }

  /** "Vælg fil": the centred square as a 400 × 400 JPEG, stored at once. */
  choosePhoto(event: Event): void {
    const input = event.target as HTMLInputElement;
    const file = input.files?.[0];
    input.value = '';
    if (!file || !this.row) {
      return;
    }
    const siteId = this.row.siteId;
    this.photoBusy = true;
    this.error = null;
    from(this.scalePhoto(file).catch(() => {
      throw PHOTO_UNREADABLE;
    })).pipe(
      switchMap(jpeg => this.service.uploadPhoto(siteId, new File([jpeg], 'photo.jpg', {type: 'image/jpeg'}))),
      requireSuccess(),
      finalize(() => (this.photoBusy = false)),
    ).subscribe({
      next: result => {
        this.photoKey = result.model?.photoKey ?? null;
        this.photoChanged = true;
      },
      error: e => (this.error = e === PHOTO_UNREADABLE
        ? 'Compliance workers: The photo could not be read'
        : complianceErrorText(e)),
    });
  }

  /** "Fjern billede". */
  removePhoto(): void {
    if (!this.row) {
      return;
    }
    this.photoBusy = true;
    this.error = null;
    this.service.removePhoto(this.row.siteId).pipe(requireSuccess(), finalize(() => (this.photoBusy = false)))
      .subscribe({
        next: () => {
          this.photoKey = null;
          this.photoChanged = true;
        },
        error: e => (this.error = complianceErrorText(e)),
      });
  }

  /** "Ophør medarbejder": the page opens the resign dialog. */
  resign(): void {
    this.close({resign: true});
  }

  cancel(): void {
    this.close();
  }

  private close(result?: WorkerDialogResult): void {
    this.dialogRef.close(this.photoChanged ? {...result, photoChanged: true} : result);
  }

  private defaultRoleId(): number | null {
    return this.data.roles.find(r => r.key === DEFAULT_ROLE_KEY)?.id ?? null;
  }

  private initialPeriod(): WorkerReferencePeriod | null {
    const months = this.row?.referencePeriodMonths;
    return isReferencePeriod(months) ? months : null;
  }
}
