import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {provideRouter} from '@angular/router';
import {MatDialog} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ControlReportFormModel} from '../../models/compliance-reports.models';
import {ComplianceFeatureFlagsStore} from '../../services/compliance-feature-flags.store';
import {ComplianceReportsService} from '../../services/compliance-reports.service';
import {COMPLIANCE_NOW} from '../start-dialog/start-dialog.component';
import {ComplianceReportsPageComponent} from './reports-page.component';

const SETS = [
  {id: 1, name: 'Miljøtilsyn', isLocked: true, propertyCount: 3},
  {id: 2, name: 'Egne kontroller', isLocked: false, propertyCount: 1},
];
const LOGBOOKS = [{id: 7, name: 'Nærved-ulykke', properties: [
  {id: 21, name: 'Nordgården', chr: '12345'}, {id: 22, name: 'Sydgården', chr: null},
]}];

/** P5: Rapporter opens on a list, one row per control set or logbook; a row opens its builder. */
describe('ComplianceReportsPageComponent list (P5)', () => {
  let fixture: ComponentFixture<ComplianceReportsPageComponent>;
  let getForm: ReturnType<typeof vi.fn>;

  function render(logbooks: boolean): void {
    getForm = vi.fn((setId: number | null) => of({success: true, message: '', model: {
      sets: SETS, setId, properties: setId == null ? [] : [{id: 21, name: 'Nordgården', chr: '12345'}],
      folders: [], templates: [], logbooks: LOGBOOKS,
    } as ControlReportFormModel}));
    TestBed.configureTestingModule({
      imports: [ComplianceReportsPageComponent, TranslateModule.forRoot()],
      providers: [
        provideRouter([]),
        {provide: ComplianceReportsService, useValue: {
          getForm, getSaved: vi.fn(() => of({success: true, message: '', model: []})), render: vi.fn(), preview: vi.fn(() => of({success: true, message: '', model: {documents: []}})),
        }},
        {provide: MatDialog, useValue: {open: vi.fn()}},
        // 28 December 2026, noon in Copenhagen.
        {provide: COMPLIANCE_NOW, useValue: () => new Date(Date.UTC(2026, 11, 28, 11, 0))},
      ],
    });
    TestBed.inject(ComplianceFeatureFlagsStore).logbooks.set(logbooks);
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceReportsPageComponent);
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  const q = (selector: string): HTMLElement | null => fixture.nativeElement.querySelector(selector);
  const all = (selector: string): HTMLElement[] => Array.from(fixture.nativeElement.querySelectorAll(selector));
  const clean = (el: Element | null) => el?.textContent?.replace(/\s+/g, ' ').trim() ?? null;
  const click = (selector: string) => {
    q(selector)!.click();
    detectChanges(fixture);
  };

  it('opens on the list: Kontroller, Ejendomme, Rapporter one per CHR and År til dato with its days', () => {
    render(false);

    expect(q('#complianceReportsForm')).toBeNull();
    expect(all('#complianceReportsList thead th').map(clean))
      .toEqual(['Kontroller', 'Ejendomme', 'Rapporter', 'Periode', '']);
    expect(all('#complianceReportsList tr.complianceReportsRow').map(r => Array.from(r.querySelectorAll('td')).map(clean)))
      .toEqual([
        ['lockMiljøtilsyn', '3', '3 (én pr. CHR)', 'År til dato (1. jan. 2026 – 28. dec. 2026)', 'chevron_right'],
        ['Egne kontroller', '1', '1 (én pr. CHR)', 'År til dato (1. jan. 2026 – 28. dec. 2026)', 'chevron_right'],
      ]);
    // Gemt i Arkivet stays below the list.
    expect(q('app-compliance-saved-reports-list')).not.toBeNull();
  });

  it('Alle kontroller has a positioned wrapper, so the surrounding inline hosts cannot take its clicks', () => {
    render(false);

    click('#complianceReportsOpenSet-2');
    const back = q('#complianceReportsBack');
    expect(back).not.toBeNull();
    expect(back!.parentElement!.classList).toContain('position-relative');
  });

  it('a set row opens the builder for that set; Alle kontroller goes back to the list', () => {
    render(false);

    click('#complianceReportsOpenSet-2');
    expect(q('#complianceReportsForm')).not.toBeNull();
    expect(q('#complianceReportsList')).toBeNull();
    expect(getForm).toHaveBeenLastCalledWith(2);
    expect(fixture.componentInstance.setId).toBe(2);

    click('#complianceReportsBack');
    expect(q('#complianceReportsForm')).toBeNull();
    expect(q('#complianceReportsList')).not.toBeNull();
  });

  it('reopening the loaded first set reads nothing more and starts fresh; a failed read is retried on open', () => {
    render(false);
    expect(getForm.mock.calls).toEqual([[null], [1]]);

    click('#complianceReportsOpenSet-1');
    expect(getForm.mock.calls, 'the first set\'s form was read on load').toEqual([[null], [1]]);
    fixture.componentInstance.propertyId = 21;
    click('#complianceReportsBack');
    click('#complianceReportsOpenSet-1');
    expect(fixture.componentInstance.propertyId, 'a fresh builder').toBeNull();

    // The other set's read fails: opening it again reads it again.
    getForm.mockReturnValueOnce(of({success: false, message: 'Fejl', model: null}));
    click('#complianceReportsBack');
    click('#complianceReportsOpenSet-2');
    click('#complianceReportsBack');
    click('#complianceReportsOpenSet-2');
    expect(getForm.mock.calls.slice(2)).toEqual([[2], [2]]);
  });

  it('logbooks on: a logbook row with its chip; it opens Logbogsrapport for that logbook', () => {
    render(true);

    const row = q('tr[data-logbook-id="7"]')!;
    expect(Array.from(row.querySelectorAll('td')).map(clean)).toEqual([
      'Nærved-ulykkemenu_book Logbog · udfyldes ved behov', '2', '2 (én pr. CHR)',
      'År til dato (1. jan. 2026 – 28. dec. 2026)', 'chevron_right',
    ]);

    click('#complianceReportsOpenLogbook-7');
    expect(q('#complianceLogbookReport')).not.toBeNull();
    expect(q('#complianceReportsForm')).toBeNull();
  });

  it('logbooks off: no logbook rows, even if the form had logbooks', () => {
    render(false);

    expect(q('tr[data-logbook-id]')).toBeNull();
  });
});
