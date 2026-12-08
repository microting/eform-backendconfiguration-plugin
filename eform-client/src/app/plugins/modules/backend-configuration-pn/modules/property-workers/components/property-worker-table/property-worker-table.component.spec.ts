import {describe, it, expect, vi} from 'vitest';
import type {Mock} from 'vitest';
import {ElementRef, SimpleChange} from '@angular/core';
import {TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {Overlay} from '@angular/cdk/overlay';
import {TranslateService} from '@ngx-translate/core';
import {Store} from '@ngrx/store';
import {NEVER, Observable, of, throwError} from 'rxjs';
import {AuthService, DeviceUserService} from 'src/app/common/services';
import {AuthStateService} from 'src/app/common/store';
import {selectAuthIsAdmin, selectCurrentUserIsFirstUser} from 'src/app/state';
import {BackendConfigurationPnContactVerificationService} from '../../../../services';
import {PropertyWorkersStateService} from '../store';
import {PropertyWorkerTableComponent} from './property-worker-table.component';
import {WorkerSetPasswordModalComponent} from '../worker-set-password-modal/worker-set-password-modal.component';

const notSkipped = of({success: true, message: '', model: false});

function createComponent(
  {skipCloudDeploy = notSkipped, isFirstUser = false, isAdmin = false, contactRows = []}: {
    skipCloudDeploy?: Observable<unknown>;
    isFirstUser?: boolean;
    isAdmin?: boolean;
    contactRows?: unknown[];
  } = {},
): {component: PropertyWorkerTableComponent; getSkipCloudDeploy: Mock; getStatus: Mock} {
  TestBed.resetTestingModule();
  const getSkipCloudDeploy = vi.fn().mockReturnValue(skipCloudDeploy);
  const getStatus = vi.fn().mockReturnValue(of(contactRows));
  TestBed.configureTestingModule({
    providers: [
      {
        provide: Store,
        useValue: {
          select: vi.fn((selector: unknown) => of(
            selector === selectCurrentUserIsFirstUser ? isFirstUser : selector === selectAuthIsAdmin ? isAdmin : false,
          )),
        },
      },
      {provide: TranslateService, useValue: {stream: vi.fn((key: string) => of(key)), instant: vi.fn((key: string) => key)}},
      {provide: AuthStateService, useValue: {}},
      {provide: PropertyWorkersStateService, useValue: {updateNameFilter: vi.fn()}},
      {provide: AuthService, useValue: {}},
      {provide: DeviceUserService, useValue: {getSkipCloudDeploy}},
      {provide: MatDialog, useValue: {open: vi.fn()}},
      {provide: Overlay, useValue: {scrollStrategies: {reposition: () => ({})}}},
      {provide: ElementRef, useValue: new ElementRef(document.createElement('div'))},
      {provide: BackendConfigurationPnContactVerificationService, useValue: {getStatus}},
    ],
  });
  const component = TestBed.runInInjectionContext(() => new PropertyWorkerTableComponent());
  component.ngOnInit();
  return {component, getSkipCloudDeploy, getStatus};
}

function fields(component: PropertyWorkerTableComponent): string[] {
  return component.tableHeaders.map(h => h.field);
}

// "Customer no & OTP" have no function when the SDK setting skipCloudDeploy is
// on (no cloud pairing), so the column is hidden then, as on core's device-users
// and units pages (eform-angular-frontend #8193).
describe('PropertyWorkerTableComponent customer no & OTP column', () => {
  it('shows the column when cloud deploy is not skipped', () => {
    const {component, getSkipCloudDeploy} = createComponent();
    expect(getSkipCloudDeploy).toHaveBeenCalledTimes(1);
    expect(fields(component)).toContain('customerOtp');
  });

  it('hides the column when cloud deploy is skipped', () => {
    const {component} = createComponent({skipCloudDeploy: of({success: true, message: '', model: true})});
    expect(fields(component)).not.toContain('customerOtp');
    expect(fields(component)).toContain('actions');
  });

  it('keeps the column hidden when the headers are rebuilt for resigned workers', () => {
    const {component} = createComponent({skipCloudDeploy: of({success: true, message: '', model: true})});
    component.showResigned = true;
    component.ngOnChanges({showResigned: new SimpleChange(false, true, false)});
    expect(fields(component)).toContain('resignedAtDate');
    expect(fields(component)).not.toContain('customerOtp');
  });

  it('shows the column when the setting cannot be read', () => {
    const {component} = createComponent({skipCloudDeploy: of({success: false, message: 'error', model: false})});
    expect(fields(component)).toContain('customerOtp');
  });
});

// The Chemistry and Halebid app columns are shown to the first user only (#1335),
// using core's isFirstUser (selectCurrentUserIsFirstUser).
describe('PropertyWorkerTableComponent Chemistry and Halebid columns', () => {
  it('shows both columns to the first user', () => {
    const {component} = createComponent({isFirstUser: true});
    expect(fields(component)).toEqual(expect.arrayContaining(['complianceApp', 'chemistryApp', 'halebidApp']));
  });

  it('hides both columns from every other user, keeping the other app columns', () => {
    const {component} = createComponent({isFirstUser: false});
    expect(fields(component)).not.toContain('chemistryApp');
    expect(fields(component)).not.toContain('halebidApp');
    expect(fields(component)).toEqual(expect.arrayContaining(['complianceApp', 'adHocApp', 'timeApp', 'archiveApp']));
  });

  it('keeps them hidden when the headers are rebuilt for resigned workers', () => {
    const {component} = createComponent({isFirstUser: false});
    component.showResigned = true;
    component.ngOnChanges({showResigned: new SimpleChange(false, true, false)});
    expect(fields(component)).toContain('resignedAtDate');
    expect(fields(component)).not.toContain('chemistryApp');
  });
});

// Contact verification (#1560): the list shows, per worker with a my.microting.com account,
// whether the phone is confirmed (the e-mail only in the dialog), from GET api/identity/contact/status.
describe('PropertyWorkerTableComponent contact confirmation status', () => {
  const rows = [
    {siteId: 1, workerEmail: 'Jane.Doe@example.org', phoneNumber: '+4512345678'},
    {siteId: 2, workerEmail: 'john.doe@example.org', phoneNumber: '87654321'},
    {siteId: 3, workerEmail: 'local.user@example.org', phoneNumber: ''},
    {siteId: 4, workerEmail: '', phoneNumber: '20 00 00 01'},
  ] as any[];
  const statusRows = [
    {key: 'Jane.Doe@example.org', email: 'jane.doe@example.org', userId: 11, available: true, phone: '+4512345678', phoneConfirmed: true, emailConfirmed: true},
    {key: 'john.doe@example.org', email: 'john.doe@example.org', userId: 12, available: true, phone: '+4587654321', phoneConfirmed: false, emailConfirmed: false},
    {key: 'local.user@example.org', email: 'local.user@example.org', userId: 13, available: false, phone: null, phoneConfirmed: false, emailConfirmed: false},
    {key: '004520000001', email: '', userId: 14, available: true, phone: '+4520000001', phoneConfirmed: true, emailConfirmed: false},
  ];

  function withRows(component: PropertyWorkerTableComponent): void {
    component.sitesDto = rows;
    component.ngOnChanges({sitesDto: new SimpleChange(undefined, rows, false)});
  }

  it('asks the status of every row\'s contact key when the rows change (admin): e-mail, else "00" + E.164', () => {
    const {component, getStatus} = createComponent({isAdmin: true, contactRows: statusRows});
    withRows(component);
    expect(getStatus).toHaveBeenCalledWith(['Jane.Doe@example.org', 'john.doe@example.org', 'local.user@example.org', '004520000001']);
  });

  it('a phone-only worker gets the row of its number key', () => {
    const {component} = createComponent({isAdmin: true, contactRows: statusRows});
    withRows(component);
    const status = component.contactStatus(rows[3])!;
    expect(status).toMatchObject({key: '004520000001', userId: 14});
    expect(component.phoneConfirmed(rows[3], status)).toBe(true);
  });

  it('gives each row its status, matching the key without case', () => {
    const {component} = createComponent({isAdmin: true, contactRows: statusRows});
    withRows(component);
    expect(component.contactStatus(rows[0])).toMatchObject({phoneConfirmed: true, emailConfirmed: true});
    expect(component.contactStatus(rows[1])).toMatchObject({phoneConfirmed: false, emailConfirmed: false});
  });

  it('shows nothing for a worker the host says is not available (Local mode, no central account)', () => {
    const {component} = createComponent({isAdmin: true, contactRows: statusRows});
    withRows(component);
    expect(component.contactStatus(rows[2])).toBeNull();
  });

  it('marks the phone confirmed only for the number on the row', () => {
    const {component} = createComponent({isAdmin: true, contactRows: statusRows});
    withRows(component);
    const jane = component.contactStatus(rows[0])!;
    expect(component.phoneConfirmed(rows[0], jane)).toBe(true);
    expect(component.phoneConfirmed({...rows[0], phoneNumber: '12345678'}, jane)).toBe(true);
    expect(component.phoneConfirmed({...rows[0], phoneNumber: '+4511223344'}, jane)).toBe(false);
    expect(component.phoneConfirmed(rows[1], component.contactStatus(rows[1])!)).toBe(false);
  });

  it('drops the old marks as soon as a reload starts', () => {
    const {component, getStatus} = createComponent({isAdmin: true, contactRows: statusRows});
    withRows(component);
    expect(component.contactStatus(rows[0])).not.toBeNull();
    getStatus.mockReturnValue(NEVER);
    withRows(component);
    expect(component.contactStatus(rows[0])).toBeNull();
  });

  it('a failing status call leaves no marks and no error', () => {
    const {component, getStatus} = createComponent({isAdmin: true, contactRows: statusRows});
    withRows(component);
    expect(component.contactStatus(rows[0])).not.toBeNull();
    getStatus.mockReturnValue(throwError(() => new Error('500')));
    expect(() => withRows(component)).not.toThrow();
    expect(component.contactStatus(rows[0])).toBeNull();
  });

  it('does not ask for non-admins (the endpoint is admin only)', () => {
    const {component, getStatus} = createComponent({isAdmin: false, contactRows: statusRows});
    withRows(component);
    expect(getStatus).not.toHaveBeenCalled();
    expect(component.contactStatus(rows[0])).toBeNull();
  });

  it('reloads the status after the edit dialog is cancelled (a confirm may have happened there)', () => {
    const {component, getStatus} = createComponent({isAdmin: true, contactRows: statusRows});
    withRows(component);
    getStatus.mockClear();
    const dialog = TestBed.inject(MatDialog) as unknown as {open: Mock};
    dialog.open.mockReturnValue({afterClosed: () => of(false)});
    component.openEditModal(rows[0]);
    expect(getStatus).toHaveBeenCalledTimes(1);
  });

  it('leaves the status reload to the new rows when the dialog saved', () => {
    const {component, getStatus} = createComponent({isAdmin: true, contactRows: statusRows});
    withRows(component);
    getStatus.mockClear();
    const updateTable = vi.spyOn(component.updateTable, 'emit');
    const dialog = TestBed.inject(MatDialog) as unknown as {open: Mock};
    dialog.open.mockReturnValue({afterClosed: () => of(true)});
    component.openEditModal(rows[0]);
    expect(updateTable).toHaveBeenCalled();
    expect(getStatus).not.toHaveBeenCalled();
  });
});

// #1562: "Set password" follows the login (hasLogin) and names it by loginKey; a phone-only worker's key is a
// synthetic address that the dialog must not show.
describe('PropertyWorkerTableComponent set password', () => {
  function openWith(row: Record<string, unknown>): Mock {
    const {component} = createComponent({isAdmin: true});
    const dialog = TestBed.inject(MatDialog) as unknown as {open: Mock};
    dialog.open.mockReturnValue({componentInstance: {userPasswordSet: of()}, close: vi.fn()});
    component.openSetPasswordModal(row as any);
    return dialog.open;
  }

  it('a phone-only worker: the login key goes to the call, the phone is what the dialog shows', () => {
    const open = openWith({hasLogin: true, loginKey: '4520000001@phone.invalid', workerEmail: '', phoneNumber: '20 00 00 01'});
    expect(open).toHaveBeenCalledTimes(1);
    expect(open.mock.calls[0][0]).toBe(WorkerSetPasswordModalComponent);
    expect(open.mock.calls[0][1].data).toEqual({email: '4520000001@phone.invalid', contact: '20 00 00 01'});
  });

  it('an e-mail worker: the login key is its user name, the dialog shows the e-mail', () => {
    const open = openWith({hasLogin: true, loginKey: 'jane.doe@example.org', workerEmail: 'jane.doe@example.org', phoneNumber: ''});
    expect(open.mock.calls[0][1].data).toEqual({email: 'jane.doe@example.org', contact: 'jane.doe@example.org'});
  });

  it('no login, or no key: no dialog', () => {
    expect(openWith({hasLogin: false, loginKey: null, workerEmail: 'jane.doe@example.org'})).not.toHaveBeenCalled();
    expect(openWith({hasLogin: true, loginKey: null, workerEmail: 'jane.doe@example.org'})).not.toHaveBeenCalled();
  });
});
