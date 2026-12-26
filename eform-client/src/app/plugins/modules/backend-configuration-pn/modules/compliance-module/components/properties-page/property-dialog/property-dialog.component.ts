import {Component, OnDestroy, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MAT_DIALOG_DATA, MatDialogActions, MatDialogContent, MatDialogRef, MatDialogTitle} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, Subject, Subscription, catchError, filter, finalize, map, of, switchMap} from 'rxjs';
import {applicationLanguagesTranslated} from 'src/app/common/const';
import {AppSettingsStateService} from 'src/app/modules/application-settings/components/store';
import {
  PropertyOverviewRow,
  PropertySaveModel,
  isLookupCvr,
} from '../../../models/compliance-properties.models';
import {complianceErrorText, requireSuccess} from '../../../services/compliance-errors';
import {CompliancePropertiesService} from '../../../services/compliance-properties.service';

export interface PropertyDialogData {
  /** Absent: "Ny ejendom". Present: "Redigér ejendom" of this row. */
  row?: PropertyOverviewRow | null;
}

/** The dialog closes with the saved property's id, or nothing when cancelled. */
export interface PropertyDialogResult {
  savedId: number;
}

/** The field errors the dialog shows after "Opret ejendom" / "Gem" (Skallen's texts). */
export interface PropertyFieldErrors {
  street?: boolean;
  zipCode?: boolean;
  city?: boolean;
  name?: boolean;
}

/** Shown when the languages for a new property could not be read: "Opret ejendom" stays off. */
export const PROPERTY_LANGUAGES_ERROR = 'Could not load languages';

/**
 * "Ny ejendom" and "Redigér ejendom" (spec R7, Dialog): Vej og nr., Postnr. (By suggested from the postcode table),
 * By, CVR, CHR, Ejer and Navn. Navn starts as the address line and follows it while it still equals the line of
 * the previous values; once edited it stays. When an 8-digit CVR is typed and Ejer is empty, the CVR lookup may fill
 * Ejer; it never overwrites a typed value and never blocks saving. No "Slet ejendom" (X7).
 */
@Component({
  selector: 'app-compliance-property-dialog',
  imports: [FormsModule, MatDialogTitle, MatDialogContent, MatDialogActions, TranslatePipe],
  templateUrl: './property-dialog.component.html',
})
export class CompliancePropertyDialogComponent implements OnDestroy {
  private dialogRef = inject<MatDialogRef<CompliancePropertyDialogComponent, PropertyDialogResult>>(MatDialogRef);
  private service = inject(CompliancePropertiesService);
  private appSettings = inject(AppSettingsStateService);
  readonly row = inject<PropertyDialogData>(MAT_DIALOG_DATA).row ?? null;
  readonly isEdit = !!this.row;

  /** An old row has only the free Address: it opens in Vej og nr. */
  street = this.row ? (this.row.street ?? this.row.address ?? '') : '';
  zipCode = this.row?.zipCode ?? '';
  city = this.row?.city ?? '';
  cvr = this.row?.cvr ?? '';
  chr = this.row?.chr ?? '';
  ownerName = this.row?.ownerName ?? '';
  name = this.row?.name ?? '';

  /** Navn follows the address while it equals the line of the values before the last change. */
  private nameFollows = this.row
    ? !!this.row.street && !!this.row.zipCode && this.row.name === this.line
    : true;
  /** The By the postcode table suggested last: replaced on a new postcode, a typed By is kept. */
  private suggestedCity: string | null = null;
  private postcodes: Readonly<Record<string, string>> | null = null;

  /** The SDK ids of the app's translated languages (as the old dialog sends them); null until read. Create only. */
  private languageIds: number[] | null = null;

  errors: PropertyFieldErrors = {};
  error: string | null = null;
  saving = false;
  lookingUp = false;

  private lookups = new Subject<string>();
  private subscriptions = new Subscription();

  constructor() {
    import('../danish-postcodes').then(m => (this.postcodes = m.DANISH_POSTCODES));
    this.subscriptions.add(this.lookups.pipe(
      switchMap(cvr => {
        this.lookingUp = true;
        return this.service.cvrLookup(cvr).pipe(
          map(result => (result?.success ? result.model?.ownerName ?? null : null)),
          catchError(() => of(null)),
          finalize(() => (this.lookingUp = false)),
        );
      }),
      filter((owner): owner is string => !!owner),
    ).subscribe(owner => {
      // Never over what the user typed meanwhile.
      if (!this.ownerName.trim()) {
        this.ownerName = owner;
      }
    }));
    if (!this.isEdit) {
      this.subscriptions.add(this.appSettings.getLanguages().pipe(requireSuccess()).subscribe({
        next: result => {
          const byCode = new Map((result.model?.languages ?? []).map(l => [l.languageCode, l.id] as const));
          this.languageIds = applicationLanguagesTranslated
            .map(l => byCode.get(l.locale))
            .filter((id): id is number => id !== undefined);
        },
        error: () => (this.error = PROPERTY_LANGUAGES_ERROR),
      }));
    }
  }

  ngOnDestroy(): void {
    this.subscriptions.unsubscribe();
  }

  /** The address as typed so far: what Navn follows. */
  get line(): string {
    const town = [this.zipCode.trim(), this.city.trim()].filter(x => !!x).join(' ');
    return [this.street.trim(), town].filter(x => !!x).join(', ');
  }

  get canSave(): boolean {
    return !this.saving && (this.isEdit || this.languageIds !== null);
  }

  onStreetChange(value: string): void {
    this.changeAddress(() => (this.street = value));
  }

  onZipCodeChange(value: string): void {
    this.changeAddress(() => {
      this.zipCode = value;
      const suggestion = this.postcodes?.[value.trim()] ?? null;
      if (suggestion && (!this.city.trim() || this.city === this.suggestedCity)) {
        this.city = suggestion;
      }
      this.suggestedCity = suggestion ?? this.suggestedCity;
    });
  }

  onCityChange(value: string): void {
    this.changeAddress(() => (this.city = value));
  }

  onNameChange(value: string): void {
    this.name = value;
    this.nameFollows = value === this.line;
  }

  onCvrChange(value: string): void {
    this.cvr = value;
    if (isLookupCvr(value) && !this.ownerName.trim()) {
      this.lookups.next(value.trim());
    }
  }

  save(): void {
    if (!this.canSave) {
      return;
    }
    this.errors = {
      street: !this.street.trim(),
      zipCode: !/^[0-9]{4}$/.test(this.zipCode.trim()),
      city: !this.city.trim(),
      name: !this.name.trim(),
    };
    if (Object.values(this.errors).some(x => x)) {
      return;
    }
    const model: PropertySaveModel = {
      street: this.street.trim(),
      zipCode: this.zipCode.trim(),
      city: this.city.trim(),
      name: this.name.trim(),
      chr: this.chr.trim() || null,
      cvr: this.cvr.trim() || null,
      ownerName: this.ownerName.trim() || null,
      languageIds: this.languageIds ?? [],
    };
    this.saving = true;
    this.error = null;
    const row = this.row;
    const call: Observable<number> = row
      ? this.service.update(row.id, model).pipe(requireSuccess(), map(() => row.id))
      : this.service.create(model).pipe(requireSuccess(), map(result => result.model!.id));
    call.pipe(finalize(() => (this.saving = false))).subscribe({
      next: savedId => this.dialogRef.close({savedId}),
      error: e => (this.error = complianceErrorText(e)),
    });
  }

  cancel(): void {
    this.dialogRef.close();
  }

  /** One address field changed: Navn follows while it still equals the line. */
  private changeAddress(apply: () => void): void {
    apply();
    if (this.nameFollows) {
      this.name = this.line;
    }
  }
}
