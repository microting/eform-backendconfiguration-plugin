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

const PHONE_KEY = '004520000001';

const availableRow = {
  key: EMAIL, email: EMAIL, userId: 11, available: true, notLinked: false, phone: '+4512345678',
  phoneConfirmed: false, emailConfirmed: false, smsPending: false, emailPending: false,
};

const phoneOnlyRow = {
  ...availableRow, key: PHONE_KEY, email: '', phone: '+4520000001',
};

/**
 * Contact verification in the edit-worker dialog (#1560): which block is shown, and when the
 * confirmed marks are on. The block itself is WorkerContactVerificationComponent's spec.
 */
function createDialog({
  id = 5,
  isAdmin = true,
  rows = [availableRow] as unknown[],
  workerEmail = EMAIL,
  phoneNumber = '12345678',
  status,
}: {
  id?: number | null; isAdmin?: boolean; rows?: unknown[]; workerEmail?: string; phoneNumber?: string;
  status?: Observable<unknown>;
} = {}): {
  component: PropertyWorkerCreateEditModalComponent;
  getStatus: Mock;
  createSingleDeviceUser: Mock;
} {
  const getStatus = vi.fn().mockReturnValue(status ?? of(rows));
  const createSingleDeviceUser = vi.fn().mockReturnValue(of({success: true, model: 77}));
  TestBed.resetTestingModule();
  TestBed.configureTestingModule({
    providers: [
      {provide: Store, useValue: {select: vi.fn((selector: unknown) => of(selector === selectAuthIsAdmin ? isAdmin : false))}},
      {provide: TranslateService, useValue: {stream: vi.fn((key: string) => of(key)), instant: vi.fn((key: string) => key)}},
      {provide: AuthStateService, useValue: {checkClaim: vi.fn(() => false)}},
      {provide: BackendConfigurationPnPropertiesService, useValue: {createSingleDeviceUser}},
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
          deviceUser: {id, normalId: id, userFirstName: 'Jane', userLastName: 'Doe', workerEmail, phoneNumber, tags: []},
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
  return {component, getStatus, createSingleDeviceUser};
}

/** The access toggles re-set the e-mail validators after a 50 ms debounce. */
const settle = () => new Promise(resolve => setTimeout(resolve, 80));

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

  it('a phone-only worker: the status is asked with the number as "00" + E.164 digits and matched by key', () => {
    const {component, getStatus} = createDialog({workerEmail: '', phoneNumber: '20 00 00 01', rows: [phoneOnlyRow]});
    expect(getStatus).toHaveBeenCalledWith([PHONE_KEY]);
    expect(component.contactKey).toBe(PHONE_KEY);
    expect(component.contactStatus).toMatchObject({key: PHONE_KEY});
    expect(component.emailConfirmed).toBe(false);
  });

  it('a phone-only worker whose e-mail the portal calls confirmed still has no confirmed e-mail', () => {
    const {component} = createDialog({workerEmail: '', phoneNumber: '20000001', rows: [{...phoneOnlyRow, emailConfirmed: true}]});
    expect(component.emailConfirmed).toBe(false);
  });

  it('a row for another key is not this worker\'s', () => {
    const {component} = createDialog({rows: [{...availableRow, key: 'john.doe@example.org'}]});
    expect(component.contactStatus).toBeNull();
    expect(component.contactNotLinked).toBe(false);
  });

  it('a worker with neither e-mail nor phone asks nothing', () => {
    const {getStatus} = createDialog({workerEmail: '', phoneNumber: ''});
    expect(getStatus).not.toHaveBeenCalled();
  });

  it('not linked: no block, but the not-linked hint', () => {
    const {component} = createDialog({rows: [{...availableRow, available: false, notLinked: true}]});
    expect(component.contactStatus).toBeNull();
    expect(component.contactNotLinked).toBe(true);
  });

  it('smsPending counts only when the field holds the portal\'s number', () => {
    expect(createDialog({phoneNumber: '12345678', rows: [{...availableRow, smsPending: true}]}).component.smsPending).toBe(true);
    expect(createDialog({phoneNumber: '87654321', rows: [{...availableRow, smsPending: true}]}).component.smsPending).toBe(false);
  });

  it('emailPending counts only for the portal\'s address', () => {
    expect(createDialog({rows: [{...availableRow, emailPending: true}]}).component.emailPending).toBe(true);
    expect(createDialog({rows: [{...availableRow, email: 'john.doe@example.org', emailPending: true}]}).component.emailPending)
      .toBe(false);
  });

  it('rows are matched by key without case', () => {
    const {component} = createDialog({rows: [{...availableRow, key: 'JANE.DOE@example.org'}]});
    expect(component.contactStatus).not.toBeNull();
  });

  it('an available worker is not "not linked"', () => {
    const {component} = createDialog();
    expect(component.contactNotLinked).toBe(false);
  });
});

describe('PropertyWorkerCreateEditModalComponent e-mail or phone', () => {
  function createEmpty() {
    const dialog = createDialog({id: null, workerEmail: '', phoneNumber: ''});
    dialog.component.form.patchValue({userFirstName: 'Jane', userLastName: 'Doe'});
    return dialog;
  }

  it('no e-mail and no phone: invalid with emailOrPhoneRequired', () => {
    const {component} = createEmpty();
    expect(component.form.hasError('emailOrPhoneRequired')).toBe(true);
    expect(component.form.invalid).toBe(true);
  });

  it('no e-mail with a phone: valid, and saved with workerEmail ""', () => {
    const {component, createSingleDeviceUser} = createEmpty();
    component.form.patchValue({phoneNumber: '20 00 00 01'});
    expect(component.form.hasError('emailOrPhoneRequired')).toBe(false);
    expect(component.form.get('workerEmail')!.errors).toBeNull();
    expect(component.form.valid).toBe(true);
    component.createDeviceUser();
    expect(createSingleDeviceUser).toHaveBeenCalledTimes(1);
    expect(createSingleDeviceUser.mock.calls[0][0]).toMatchObject({workerEmail: '', phoneNumber: '20 00 00 01'});
  });

  it('an e-mail without a phone is still valid', () => {
    const {component} = createEmpty();
    component.form.patchValue({workerEmail: 'jane.doe@example.org'});
    expect(component.form.valid).toBe(true);
  });

  it('no e-mail and no phone: nothing is sent', () => {
    const {component, createSingleDeviceUser} = createEmpty();
    component.createDeviceUser();
    expect(createSingleDeviceUser).not.toHaveBeenCalled();
  });

  it('access switched on: an empty e-mail with a phone is valid; an "invalid" address is still refused', async () => {
    const {component} = createEmpty();
    component.form.patchValue({phoneNumber: '20000001', enableMobileAccess: true, webAccessEnabled: true});
    await settle();
    expect(component.form.get('workerEmail')!.errors).toBeNull();
    expect(component.form.valid).toBe(true);
    component.form.patchValue({workerEmail: 'jane_doe_1234_invalid@example.org'});
    expect(component.form.get('workerEmail')!.hasError('invalidEmail')).toBe(true);
    expect(component.form.invalid).toBe(true);
  });

  it('access switched on: a typed e-mail must be an address', async () => {
    const {component} = createEmpty();
    component.form.patchValue({phoneNumber: '20000001', enableMobileAccess: true});
    await settle();
    component.form.patchValue({workerEmail: 'not-an-address'});
    expect(component.form.get('workerEmail')!.invalid).toBe(true);
  });
});
