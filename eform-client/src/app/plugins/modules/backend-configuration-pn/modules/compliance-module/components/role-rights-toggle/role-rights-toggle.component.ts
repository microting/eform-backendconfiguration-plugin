import {Component, EventEmitter, Input, Output, inject} from '@angular/core';
import {MatDialog} from '@angular/material/dialog';
import {MatSlideToggle} from '@angular/material/slide-toggle';
import {TranslatePipe} from '@ngx-translate/core';
import {EMPTY, Observable, catchError, filter, finalize, map, of, switchMap} from 'rxjs';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {ComplianceRoleRightsService} from '../../services/compliance-role-rights.service';
import {ComplianceRoleRightsDialogComponent, RoleRightsDialogData} from './role-rights-dialog.component';

/** Shown when the switch could not be read or written. */
export const ROLE_RIGHTS_ERROR = 'Compliance role rights: The role rights could not be changed';

/**
 * The "Rolle-rettigheder" toggle of Medarbejdere › Opsætning (R17a). Turning it on shows the preview ("who gains
 * what") first, with Annullér and Slå til; turning it off asks for a plain confirmation. The toggle shows the server's
 * state: a click is put back until the write succeeded, and then `changed` asks the page to read again.
 */
@Component({
  selector: 'app-compliance-role-rights-toggle',
  imports: [MatSlideToggle, TranslatePipe],
  providers: [ComplianceRoleRightsService],
  template: `
    <div class="d-flex flex-wrap align-items-center gap-12" id="complianceRoleRights">
      <mat-slide-toggle #toggle id="complianceRoleRightsToggle" [checked]="enabled" [disabled]="busy"
                        (change)="toggle.checked = enabled; onToggle()">
        {{ 'Compliance role rights: Role rights' | translate }}
      </mat-slide-toggle>
      <span class="helper-text" id="complianceRoleRightsHint">
        {{ 'Compliance role rights: A role from Afsnitsleder up makes the worker a leader in the app.' | translate }}
      </span>
      <span class="helper-text" id="complianceRoleRightsStandardsHint">
        {{ 'Compliance role rights: A worker without an own choice gets the role standard functions.' | translate }}
      </span>
      @if (error) {
        <span class="text-danger" role="alert" id="complianceRoleRightsError">{{ error | translate }}</span>
      }
    </div>
  `,
})
export class ComplianceRoleRightsToggleComponent {
  private service = inject(ComplianceRoleRightsService);
  private dialog = inject(MatDialog);

  @Input({required: true}) enabled = false;
  @Output() changed = new EventEmitter<void>();

  busy = false;
  error: string | null = null;

  onToggle(): void {
    const target = !this.enabled;
    this.error = null;
    this.busy = true;
    const preview$: Observable<Pick<RoleRightsDialogData, 'workers' | 'keepCount'>> = target
      ? this.service.preview().pipe(requireSuccess(),
        // keepCount only when the server sent one (R17b): an older answer gives the R17a dialog unchanged.
        map(({model}) => ({workers: model.workers, ...(model.keepCount ? {keepCount: model.keepCount} : {})})))
      : of({workers: []});
    preview$.pipe(
      switchMap(preview => this.dialog.open<ComplianceRoleRightsDialogComponent, RoleRightsDialogData, boolean>(
        ComplianceRoleRightsDialogComponent, {data: {mode: target ? 'on' : 'off', ...preview}, autoFocus: false})
        .afterClosed()),
      filter(confirmed => !!confirmed),
      switchMap(() => this.service.set(target).pipe(requireSuccess())),
      catchError(e => {
        this.error = complianceErrorText(e, ROLE_RIGHTS_ERROR);
        return EMPTY;
      }),
      finalize(() => (this.busy = false)),
    ).subscribe(() => {
      this.enabled = target;
      this.changed.emit();
    });
  }
}
