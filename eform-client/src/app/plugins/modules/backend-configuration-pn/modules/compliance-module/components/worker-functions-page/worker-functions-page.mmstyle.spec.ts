import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {provideRouter} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {WorkerFunctionsModel} from '../../models/compliance-worker-functions.models';
import {ComplianceWorkerFunctionsService} from '../../services/compliance-worker-functions.service';
import {ComplianceWorkerGroupsService} from '../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {ComplianceWorkerFunctionsPageComponent} from './worker-functions-page.component';

const MODEL: WorkerFunctionsModel = {
  draftScope: 'mmstyle',
  rows: [
    {siteId: 1, firstName: 'Mette', lastName: 'Lund', initials: 'MLU', employeeNo: '1021', roleId: 5,
      roleName: 'Medarbejder', tagIds: [], compliance: true, adhoc: true, archive: false, halebid: false,
      chemical: false, timeRegistration: false, locks: {chemical: 'Medarbejderen har ingen ejendom.'}},
    {siteId: 2, firstName: 'Ivan', lastName: 'Petrenko', initials: 'IPE', employeeNo: '1022', roleId: 5,
      roleName: 'Medarbejder', tagIds: [], compliance: false, adhoc: false, archive: false, halebid: false,
      chemical: false, timeRegistration: false, locks: {}},
  ],
};

/**
 * The Skallen look of Medarbejdere › Opsætning (adm/opsmed.html): the bordered matrix with sticky name column and
 * header rows, "Name INI · Rolle" on one line, the blue tick (a locked one too), the shaded block for a function that is
 * not in this version, and the legend. The rendered look is checked in the browser by the zp spec
 * compliance-medarbejdere-skallen-stil.spec.ts.
 */
describe('ComplianceWorkerFunctionsPageComponent, the Skallen look', () => {
  let fixture: ComponentFixture<ComplianceWorkerFunctionsPageComponent>;

  beforeEach(() => {
    window.sessionStorage.clear();
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerFunctionsPageComponent, TranslateModule.forRoot()],
      providers: [
        provideRouter([]), {provide: MatDialog, useValue: {open: vi.fn()}},
        {provide: ComplianceWorkersService, useValue: {roles: () => of({success: true, model: [
          {id: 5, key: 'employee', name: 'Medarbejder', sortOrder: 5, isLeader: false}]})}},
        {provide: ComplianceWorkerGroupsService, useValue: {list: () => of({success: true, model: {groups: []}})}},
      ],
    });
    TestBed.overrideComponent(ComplianceWorkerFunctionsPageComponent, {
      set: {providers: [{provide: ComplianceWorkerFunctionsService, useValue: {
        get: vi.fn(() => of({success: true, message: '', model: structuredClone(MODEL)})), apply: vi.fn(),
      }}]},
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceWorkerFunctionsPageComponent);
    detectChanges(fixture);
  });

  afterEach(() => {
    fixture?.destroy();
    window.sessionStorage.clear();
    vi.restoreAllMocks();
  });

  const el = (): HTMLElement => fixture.nativeElement;
  const q = (selector: string) => el().querySelector(selector) as HTMLElement | null;
  const text = (node: Element | null) => node?.textContent?.replace(/\s+/g, ' ').trim() ?? null;

  it('frames the matrix as Skallen: a scrolling frame, the table classes, no inline sticky styles', () => {
    const frame = q('#complianceWorkerFunctionsMatrix')!;
    expect(frame.classList).toContain('compliance-matrix-frame');
    expect(frame.classList).toContain('compliance-setup-frame');
    const table = frame.querySelector('table')!;
    expect(table.classList).toContain('compliance-table');
    expect(table.classList).toContain('compliance-matrix');
    expect(table.getAttribute('style')).toBeNull();
    const nameHeader = table.querySelector('thead th[rowspan="2"]') as HTMLElement;
    expect(nameHeader.classList).toContain('compliance-matrix__name');
    expect(nameHeader.getAttribute('style')).toBeNull();
    const nameCell = q('#complianceWorkerFunctionsRow-1 td')!;
    expect(nameCell.classList).toContain('compliance-matrix__name');
    expect(nameCell.getAttribute('style')).toBeNull();
  });

  it('puts the name and "INI · Rolle" on one line, the whole name in the title', () => {
    const line = q('#complianceWorkerFunctionsRow-1 .compliance-matrix__line')!;
    expect(line.tagName).toBe('SPAN');
    expect(line.getAttribute('title')).toBe('Mette Lund');
    expect(text(line.querySelector('.worker-function-name'))).toBe('Mette Lund');
    const sub = line.querySelector('.worker-function-sub')!;
    expect(sub.tagName).toBe('SPAN');
    expect(sub.classList).toContain('compliance-matrix__sub');
    expect(text(sub)).toBe('MLU · Medarbejder');
  });

  it('draws every tick, the locked one too, with the compliance-tick class', () => {
    const ticks = Array.from(el().querySelectorAll('.worker-function-tick')) as HTMLInputElement[];
    expect(ticks.length).toBeGreaterThan(0);
    expect(ticks.every(t => t.classList.contains('compliance-tick'))).toBe(true);
    const locked = q('#complianceWorkerFunctionsRow-1 [data-fn="chemical"] input') as HTMLInputElement;
    expect(locked.disabled).toBe(true);
    expect(Array.from(el().querySelectorAll('td.worker-function-cell'))
      .every(td => td.classList.contains('compliance-matrix__cell'))).toBe(true);
  });

  it('heads the function columns with the matrix class and an unstyled icon', () => {
    const header = q('#complianceWorkerFunctionsColumn-adhoc')!;
    expect(header.classList).toContain('compliance-matrix__fn');
    expect(header.style.minWidth).toBe('');
    expect(header.querySelector('mat-icon')!.getAttribute('style')).toBeNull();
  });

  it('shows a function that is not in this version as one shaded block, and the legend under the grid', () => {
    const off = q('#complianceWorkerFunctionsUnavailable-eboard')!;
    expect(off.classList).toContain('compliance-matrix__off');
    expect(off.getAttribute('rowspan')).toBe('2');
    expect(off.getAttribute('style')).toBeNull();
    expect(q('#complianceWorkerFunctionsLegend')!.classList).toContain('compliance-matrix-legend');
  });

  it('words the legend as Skallen, with the copy icon inline', () => {
    const legend = q('#complianceWorkerFunctionsLegend')!;
    expect(legend.querySelector('mat-icon')!.textContent!.trim()).toBe('content_copy');
    expect(legend.textContent!.trim().replace(/\s+/g, ' ')).toBe('Blå = gives adgang · Rød = fjernes. Klik på en funktion i '
      + 'toppen for at give/fjerne den for alle viste medarbejdere; content_copy ved en medarbejder kopierer rækken til '
      + 'alle viste. Uden eget valg har medarbejderen rollens standard.');
  });
});
