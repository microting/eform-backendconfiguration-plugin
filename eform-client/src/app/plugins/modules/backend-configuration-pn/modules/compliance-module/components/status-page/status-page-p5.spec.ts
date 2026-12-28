import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {provideRouter} from '@angular/router';
import {MatDialog} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ControlStatusSetModel, ControlStatusSetRowModel} from '../../models/compliance-status.models';
import {ComplianceFeatureFlagsStore} from '../../services/compliance-feature-flags.store';
import {ComplianceLogbookStatusService} from '../../services/compliance-logbook-status.service';
import {ComplianceStatusService} from '../../services/compliance-status.service';
import {ComplianceStatusPageComponent} from './status-page.component';

const ROW: ControlStatusSetRowModel = {
  setId: 1, name: 'Miljøtilsyn', isLocked: true, propertyCount: 3,
  numbers: {done: 351, due: 363, percent: 97, notDone: 12, officeDone: 3, openFollowUps: 15, controlPoints: 30},
};

const TREE: ControlStatusSetModel = {...ROW, properties: []};

/** P5: Status as Skallen's, with the logbook rows in the same table, the office-done and follow-up chips and the chevron. */
describe('ComplianceStatusPageComponent (P5)', () => {
  let fixture: ComponentFixture<ComplianceStatusPageComponent>;
  let getSet: ReturnType<typeof vi.fn>;

  function render(logbooks: boolean): void {
    getSet = vi.fn(() => of({success: true, message: '', model: structuredClone(TREE)}));
    TestBed.configureTestingModule({
      imports: [ComplianceStatusPageComponent, TranslateModule.forRoot()],
      providers: [
        provideRouter([]),
        {provide: ComplianceStatusService, useValue: {
          getSets: vi.fn(() => of({success: true, message: '', model: [structuredClone(ROW)]})),
          getSet,
        }},
        {provide: ComplianceLogbookStatusService, useValue: {
          getLogbooks: vi.fn(() => of({success: true, message: '', model: [
            {templateId: 7, name: 'Nærved-ulykke', propertyCount: 3, entryCount: 11, deviationCount: 0, openFollowUps: 4},
          ]})),
          getEntries: vi.fn(() => of({success: true, message: '', model: []})),
        }},
        {provide: MatDialog, useValue: {open: vi.fn()}},
      ],
    });
    TestBed.inject(ComplianceFeatureFlagsStore).logbooks.set(logbooks);
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceStatusPageComponent);
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  const q = (selector: string): HTMLElement | null => fixture.nativeElement.querySelector(selector);
  const all = (selector: string): HTMLElement[] => Array.from(fixture.nativeElement.querySelectorAll(selector));
  const clean = (el: Element | null) => el?.textContent?.replace(/\s+/g, ' ').trim() ?? null;

  it('shows Udført fra kontoret as a green chip and Åbne opf. as an amber chip, the lock before the name', () => {
    render(false);

    expect(clean(q('tr[data-set-id="1"] .status-office-done'))).toBe('3');
    expect(q('tr[data-set-id="1"] .status-office-done')!.className).toContain('badge-success');
    expect(clean(q('tr[data-set-id="1"] .status-open-follow-ups'))).toBe('pending 15');
    expect(q('tr[data-set-id="1"] .status-open-follow-ups')!.className).toContain('badge-warning');
    expect(clean(q('#complianceStatusToggle-1'))).toBe('lockMiljøtilsyn');
  });

  it('the chevron opens the drill-in and turns down; again closes it', () => {
    render(false);

    q('#complianceStatusDrill-1')!.click();
    detectChanges(fixture);
    expect(getSet).toHaveBeenCalledTimes(1);
    expect(q('#complianceStatusDrill-1')!.getAttribute('aria-expanded')).toBe('true');
    expect(clean(q('#complianceStatusDrill-1'))).toBe('expand_more');

    q('#complianceStatusDrill-1')!.click();
    detectChanges(fixture);
    expect(q('#complianceStatusDrill-1')!.getAttribute('aria-expanded')).toBe('false');
    expect(clean(q('#complianceStatusDrill-1'))).toBe('chevron_right');
  });

  it('logbooks on: the logbook row is in the same table, below the sets, with the same nine columns', () => {
    render(true);

    const rows = all('#complianceStatusTable tbody > tr');
    expect(rows.map(r => r.getAttribute('data-set-id') ?? r.getAttribute('data-logbook-id'))).toEqual(['1', '7']);
    const logbook = rows[1];
    expect(logbook.querySelectorAll('td').length).toBe(all('#complianceStatusTable thead th').length);
    expect(clean(logbook.querySelector('.complianceLogbookStatusChip'))).toBe('menu_book Logbog · udfyldes ved behov');
    expect(clean(q('#complianceLogbookStatusEntries-7'))).toBe('11 registreringer');
    expect(clean(logbook.querySelector('.status-open-follow-ups'))).toBe('pending 4');

    q('#complianceLogbookStatusDrill-7')!.click();
    detectChanges(fixture);
    expect(q('#complianceLogbookStatusNoRows-7')).not.toBeNull();
  });

  it('logbooks off: only the sets', () => {
    render(false);

    expect(all('#complianceStatusTable tbody > tr').map(r => r.getAttribute('data-set-id'))).toEqual(['1']);
    expect(q('#complianceLogbookStatus')).toBeNull();
  });
});
