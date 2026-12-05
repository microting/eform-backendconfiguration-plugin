import {describe, it, expect, vi} from 'vitest';
import type {Mock} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialog, MatDialogRef} from '@angular/material/dialog';
import {TranslateService} from '@ngx-translate/core';
import {Store} from '@ngrx/store';
import {Observable, of, throwError} from 'rxjs';
import {AuthStateService} from 'src/app/common/store';
import {AppSettingsStateService} from 'src/app/modules/application-settings/components/store';
import {TimePlanningPnPayRuleSetsService, TimePlanningPnSettingsService} from 'src/app/plugins/modules/time-planning-pn/services';
import {selectAuthIsAdmin} from 'src/app/state/auth/auth.selector';
import {
  BackendConfigurationPnContactVerificationService,
  BackendConfigurationPnPropertiesService,
} from '../../../../services';
import {PropertyWorkerCreateEditModalComponent} from './property-worker-create-edit-modal.component';

const EMAIL = 'jane.doe@example.org';

const availableRow = {
  email: EMAIL, userId: 11, available: true, phone: '+4512345678', phoneConfirmed: false, emailConfirmed: false,
};

/**
 * Contact verification in the edit-worker dialog (#1560): which block is shown, and when the
 * confirmed marks are on. The block itself is WorkerContactVerificationComponent's spec.
 */
function createDialog({
  id = 5,
  isAdmin = true,
  rows = [availableRow] as unknown[],
  phoneNumber = '12345678',
  status,
}: {id?: number | null; isAdmin?: boolean; rows?: unknown[]; phoneNumber?: string; status?: Observable<unknown>} = {}): {
  component: PropertyWorkerCreateEditModalComponent;
  getStatus: Mock;
} {
  const getStatus = vi.fn().mockReturnValue(status ?? of(rows));
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    providers: [
      {provide: Store, useValue: {select: vi.fn((selector: unknown) => of(selector === selectAuthIsAdmin ? isAdmin : false))}},
      {provide: TranslateService, useValue: {stream: vi.fn((key: string) => of(key)), instant: vi.fn((key: string) => key)}},
      {provide: AuthStateService, useValue: {checkClaim: vi.fn(() => false)}},
      {provide: BackendConfigurationPnPropertiesService, useValue: {}},
      {provide: MatDialogRef, useValue: {close: vi.fn()}},
      {provide: MatDialog, useValue: {open: vi.fn()}},
      {
        provide: AppSettingsStateService,
        useValue: {getLanguages: vi.fn(() => of({success: true, model: {languages: [{languageCode: 'da', name: 'Danish', isActive: true}]}}))},
      },
      {
        provide: TimePlanningPnSettingsService,
        useValue: {
          getGlobalAutoBreakCalculationSettings: vi.fn(() => of({success: false})),
          getAssignedSite: vi.fn(() => of({success: false})),
        },
      },
      {provide: TimePlanningPnPayRuleSetsService, useValue: {getPayRuleSets: vi.fn(() => of({success: true, model: {payRuleSets: []}}))}},
      {provide: BackendConfigurationPnContactVerificationService, useValue: {getStatus}},
      {
        provide: MAT_DIALOG_DATA,
        useValue: {
          deviceUser: {id, normalId: id, userFirstName: 'Jane', userLastName: 'Doe', workerEmail: EMAIL, phoneNumber, tags: []},
          assignments: [],
          availableProperties: [],
          availableTags: [],
          alreadyUsedEmails: [],
        },
      },
    ],
  });
  const component = TestBed.runInInjectionContext(() => new PropertyWorkerCreateEditModalComponent());
  component.ngOnInit();
  return {component, getStatus};
}

describe('PropertyWorkerCreateEditModalComponent contact verification', () => {
  it('edit, admin: asks the status of the saved e-mail and shows the block', () => {
    const {component, getStatus} = createDialog();
    expect(getStatus).toHaveBeenCalledWith([EMAIL]);
    expect(component.contactStatus).toMatchObject({available: true});
    expect(component.phoneConfirmed).toBe(false);
    expect(component.emailConfirmed).toBe(false);
  });

  it('create: no status call and no block', () => {
    const {component, getStatus} = createDialog({id: null});
    expect(getStatus).not.toHaveBeenCalled();
    expect(component.contactStatus).toBeNull();
  });

  it('non-admin: no status call and no block', () => {
    const {component, getStatus} = createDialog({isAdmin: false});
    expect(getStatus).not.toHaveBeenCalled();
    expect(component.contactStatus).toBeNull();
  });

  it('hidden when the host says the worker is not available (Local mode, no central account)', () => {
    const {component} = createDialog({rows: [{...availableRow, available: false}]});
    expect(component.contactStatus).toBeNull();
  });

  it('a failing status call shows no block and raises no error', () => {
    let result: ReturnType<typeof createDialog> | undefined;
    expect(() => result = createDialog({status: throwError(() => new Error('500'))})).not.toThrow();
    expect(result!.component.contactStatus).toBeNull();
  });

  it('a confirmed phone and e-mail are marked when the field matches the portal\'s number', () => {
    const {component} = createDialog({rows: [{...availableRow, phoneConfirmed: true, emailConfirmed: true}]});
    expect(component.phoneConfirmed).toBe(true);
    expect(component.emailConfirmed).toBe(true);
  });

  it('a confirmed number that is not the one in the field is not marked', () => {
    const {component} = createDialog({rows: [{...availableRow, phone: '+4587654321', phoneConfirmed: true}]});
    expect(component.phoneConfirmed).toBe(false);
  });

  it('after a confirm the field is marked; editing the number afterwards clears the mark', () => {
    const {component} = createDialog({phoneNumber: ''});
    component.form.get('phoneNumber')!.setValue('+4512345678');
    component.onPhoneConfirmed('+4512345678');
    expect(component.phoneConfirmed).toBe(true);
    component.form.get('phoneNumber')!.setValue('+4512345679');
    expect(component.phoneConfirmed).toBe(false);
  });

  it('e-mail: needs a save when the field differs from the saved address', () => {
    const {component} = createDialog({rows: [{...availableRow, emailConfirmed: true}]});
    expect(component.emailNeedsSave).toBe(false);
    component.form.get('workerEmail')!.setValue('jane.new@example.org');
    expect(component.emailNeedsSave).toBe(true);
    expect(component.emailConfirmed).toBe(false);
    expect(component.savedEmail).toBe(EMAIL);
  });
});
