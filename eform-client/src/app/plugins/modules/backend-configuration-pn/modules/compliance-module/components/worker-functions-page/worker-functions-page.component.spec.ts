import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {provideRouter} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {firstValueFrom, of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {WorkerFunctionsModel, workerFunctionsDraftStorageKey} from '../../models/compliance-worker-functions.models';
import {ComplianceWorkerFunctionsService} from '../../services/compliance-worker-functions.service';
import {ComplianceWorkerGroupsService} from '../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {ApproveTransferData} from '../approve-transfer-dialog/approve-transfer-dialog.component';
import {ComplianceWorkerFunctionsPageComponent} from './worker-functions-page.component';

const MODEL: WorkerFunctionsModel = {
  draftScope: 'abc123',
  rows: [
    {siteId: 1, firstName: 'Mette', lastName: 'Lund', initials: 'MLU', employeeNo: '1021', roleId: 5,
      roleName: 'Medarbejder', tagIds: [7], compliance: true, adhoc: false, archive: true, halebid: true,
      chemical: false, timeRegistration: true, locks: {}},
    {siteId: 2, firstName: 'Ivan', lastName: 'Petrenko', initials: 'IPE', employeeNo: '1022', roleId: 6,
      roleName: 'Elev', tagIds: [], compliance: false, adhoc: false, archive: false, halebid: false,
      chemical: false, timeRegistration: false,
      locks: {adhoc: 'Medarbejderen har ingen ejendom.', archive: 'Arkiv kræver en e-mail til login.',
        chemical: 'Medarbejderen har ingen ejendom.'}},
  ],
};
const KEY = workerFunctionsDraftStorageKey('abc123');

describe('ComplianceWorkerFunctionsPageComponent (R12)', () => {
  let fixture: ComponentFixture<ComplianceWorkerFunctionsPageComponent>;
  let service: {get: ReturnType<typeof vi.fn>; apply: ReturnType<typeof vi.fn>};
  let dialog: {open: ReturnType<typeof vi.fn>};
  let closeWith: unknown;

  beforeEach(() => {
    window.sessionStorage.clear();
    service = {
      get: vi.fn(() => of({success: true, message: '', model: structuredClone(MODEL)})),
      apply: vi.fn(() => of({success: true, message: '', model: {applied: 1, refused: [
        {siteId: 1, fn: 'chemical', reason: 'ComplianceWorkerFunctionsNoProperty', message: 'Medarbejderen har ingen ejendom.'}]}})),
    };
    closeWith = undefined;
    dialog = {open: vi.fn(() => ({afterClosed: () => of(closeWith)}))};
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerFunctionsPageComponent, TranslateModule.forRoot()],
      providers: [
        provideRouter([]), {provide: MatDialog, useValue: dialog},
        {provide: ComplianceWorkersService, useValue: {roles: () => of({success: true, model: [
          {id: 5, key: 'employee', name: 'Medarbejder', sortOrder: 5, isLeader: false},
          {id: 6, key: 'apprentice', name: 'Elev', sortOrder: 6, isLeader: false}]})}},
        {provide: ComplianceWorkerGroupsService, useValue: {list: () => of({success: true, model: {groups: [
          {tagId: 7, name: 'Foder'}]}})}},
      ],
    });
    TestBed.overrideComponent(ComplianceWorkerFunctionsPageComponent, {
      set: {providers: [{provide: ComplianceWorkerFunctionsService, useValue: service}]},
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => {
    fixture?.destroy();
    window.sessionStorage.clear();
    vi.restoreAllMocks();
  });

  function render(): void {
    fixture = TestBed.createComponent(ComplianceWorkerFunctionsPageComponent);
    detectChanges(fixture);
  }

  const el = (): HTMLElement => fixture.nativeElement;
  const text = (selector: string) => (el().querySelector(selector) as HTMLElement | null)?.textContent
    ?.replace(/\s+/g, ' ').trim() ?? null;
  const box = (siteId: number, fn: string) =>
    el().querySelector(`#complianceWorkerFunctionsRow-${siteId} .worker-function-cell[data-fn="${fn}"] input`) as HTMLInputElement;

  it('shows the read-only cells as they are and cannot change them; eBoard says "kommer senere"', () => {
    render();
    expect(box(1, 'compliance').checked).toBe(true);
    expect(box(1, 'compliance').disabled).toBe(true);
    expect(box(1, 'halebid').disabled).toBe(true);
    expect(box(1, 'timeRegistration').checked).toBe(true);
    expect(box(1, 'timeRegistration').disabled).toBe(true);
    expect(text('#complianceWorkerFunctionsUnavailable-eboard')).toBe('kommer senere');
    expect(text('#complianceWorkerFunctionsUnavailable-messages')).toBe('Ikke en del af denne version');
    expect(box(1, 'adhoc').disabled).toBe(false);
    expect(box(2, 'archive').disabled, 'a locked cell').toBe(true);
  });

  it('keeps a change in the tab and restores it after a reload; a stale entry is pruned', () => {
    window.sessionStorage.setItem(KEY, JSON.stringify({'9|adhoc': {siteId: 9, fn: 'adhoc', value: true}}));
    render();
    expect(window.sessionStorage.getItem(KEY), 'a worker who is gone').toBeNull();
    box(1, 'adhoc').click();
    detectChanges(fixture);
    expect(JSON.parse(window.sessionStorage.getItem(KEY)!)['1|adhoc'].value).toBe(true);
    expect(text('#complianceDraftBarTotals')).toContain('+1 · −0 i kladden på 1 medarbejdere');

    fixture.destroy();
    render();
    expect(box(1, 'adhoc').checked, 'restored after a reload').toBe(true);
  });

  it('the column header skips locked cells and says so', () => {
    render();
    (el().querySelector('#complianceWorkerFunctionsColumn-chemical') as HTMLElement).click();
    detectChanges(fixture);
    expect(box(1, 'chemical').checked).toBe(true);
    expect(box(2, 'chemical').checked).toBe(false);
    expect(text('#complianceWorkerFunctionsSkipped')).toBe('1 celler er låst og ikke ændret.');
  });

  it('filters by role and group; the row copy acts on the shown rows only', () => {
    render();
    fixture.componentInstance.tagId = 7;
    detectChanges(fixture);
    expect(el().querySelectorAll('.worker-function-row').length).toBe(1);
    expect(text('#complianceWorkerFunctionsShown')).toBe('1 af 2 medarbejdere');
    fixture.componentInstance.onRowCopy(fixture.componentInstance.rows[0]);
    expect(fixture.componentInstance.draft, 'no other shown row').toEqual({});
  });

  it('approve shows the diff per worker, sends the changes, then clears the draft and reads again', async () => {
    render();
    box(1, 'adhoc').click();
    box(1, 'archive').click();
    detectChanges(fixture);
    closeWith = true;
    fixture.componentInstance.approve();
    const data = dialog.open.mock.calls[0][1].data as ApproveTransferData;
    expect(data.groups).toEqual([{title: 'Mette Lund', items: [
      {label: 'Adhoc', change: 'add', count: 1}, {label: 'Arkiv', change: 'remove', count: 1}]}]);

    const outcome = await firstValueFrom(data.apply());
    expect(service.apply).toHaveBeenCalledWith([{siteId: 1, fn: 'adhoc', value: true}, {siteId: 1, fn: 'archive', value: false}]);
    expect(outcome.summary.params, 'Kemi on Mette refused; Adhoc and Arkiv went').toEqual({applied: 1, workers: 1});
    expect(outcome.refused).toEqual([{title: 'Mette Lund', label: 'Kemi', message: 'Medarbejderen har ingen ejendom.'}]);
    expect(window.sessionStorage.getItem(KEY)).toBeNull();
    expect(service.get).toHaveBeenCalledTimes(2);
  });
});
