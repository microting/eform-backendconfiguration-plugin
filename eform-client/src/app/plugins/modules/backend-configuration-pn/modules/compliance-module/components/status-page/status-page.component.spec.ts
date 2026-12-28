import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {Router, provideRouter} from '@angular/router';
import {MatDialog} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  ControlRoundsModel,
  ControlStatusNumbers,
  ControlStatusSetModel,
  ControlStatusSetRowModel,
} from '../../models/compliance-status.models';
import {ComplianceStatusService} from '../../services/compliance-status.service';
import {ComplianceOfficeRegistrationDialogComponent} from '../office-registration-dialog/office-registration-dialog.component';
import {ComplianceStatusPageComponent} from './status-page.component';

function numbers(extra: Partial<ControlStatusNumbers> = {}): ControlStatusNumbers {
  return {done: 0, due: 0, percent: null, notDone: 0, openFollowUps: 0, controlPoints: 0, ...extra};
}

// In the server's order: locked sets first (ControlStatusAggregator.Tree).
const SETS: ControlStatusSetRowModel[] = [
  {
    setId: 1, name: 'Miljøtilsyn', isLocked: true, propertyCount: 12,
    numbers: numbers({done: 412, due: 431, percent: 96, notDone: 19, openFollowUps: 4, controlPoints: 184}),
  },
  {setId: 2, name: 'Egne kontroller', isLocked: false, propertyCount: 3, numbers: numbers({controlPoints: 9})},
];

const SET: ControlStatusSetModel = {
  ...SETS[0],
  properties: [{
    id: 11, name: 'Ejendom A', chr: '12345', numbers: numbers({done: 5, due: 7, percent: 71}),
    groups: [{
      folderId: 3, name: 'Kontrolplan', numbers: numbers({done: 5, due: 7, percent: 71}), areas: [],
      controls: [{linkId: 21, name: 'Gyllebeholder – Tank 2', stateText: 'Kører',
        numbers: numbers({done: 5, due: 7, percent: 71, notDone: 2, openFollowUps: 1})}],
    }],
  }],
};

const ROUNDS: ControlRoundsModel = {
  linkId: 21, controlName: 'Gyllebeholder – Tank 2', propertyName: 'Ejendom A', subControls: [], rounds: [],
};

describe('ComplianceStatusPageComponent', () => {
  let fixture: ComponentFixture<ComplianceStatusPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;

  beforeEach(() => {
    vi.useFakeTimers({toFake: ['Date']});
    vi.setSystemTime(new Date(2026, 11, 20, 10, 0, 0));
    service = {
      getSets: vi.fn(() => of({success: true, message: '', model: structuredClone(SETS)})),
      getSet: vi.fn(() => of({success: true, message: '', model: structuredClone(SET)})),
      getRounds: vi.fn(() => of({success: true, message: '', model: structuredClone(ROUNDS)})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceStatusPageComponent, TranslateModule.forRoot()],
      providers: [
        provideRouter([]),
        {provide: ComplianceStatusService, useValue: service},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
  });

  afterEach(() => {
    fixture?.destroy();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceStatusPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const all = <T extends HTMLElement>(selector: string): T[] => Array.from(fixture.nativeElement.querySelectorAll(selector));
  const clean = (el: Element | null) => el?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const cells = (setId: number) => all(`tr[data-set-id="${setId}"] td`).map(clean);

  /** As the user picks: ngModel reads a select on "change" and a date input on "input". */
  async function change(selector: string, value: string): Promise<void> {
    const el = q<HTMLInputElement | HTMLSelectElement>(selector)!;
    el.value = value;
    el.dispatchEvent(new Event(el instanceof HTMLSelectElement ? 'change' : 'input'));
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  it('lists sets locked first with a lock icon, and shows bar, n/N, %, Ikke udført and Åbne opf.', async () => {
    await render();

    expect(clean(q('#complianceStatusTitle'))).toBe('Egenkontrol');
    expect(clean(q('#complianceModuleTab-status .compliance-module-tab__label'))).toBe('Status');
    expect(q('#complianceModuleTab-status')!.classList.contains('mdc-tab--active')).toBe(true);
    expect(all('#complianceStatusTable thead th').map(clean)).toEqual(
      ['Kontroller', 'Ejendomme', 'Kontrolpunkter', 'Udført', 'Udført %', 'Ikke udført', 'Udført fra kontoret', 'Åbne opf.', '']);

    expect(all('#complianceStatusTable tr[data-set-id]').map(r => r.getAttribute('data-set-id'))).toEqual(['1', '2']);
    expect(clean(q('tr[data-set-id="1"] mat-icon.status-lock'))).toBe('lock');
    expect(q('tr[data-set-id="2"] mat-icon.status-lock')).toBeNull();

    expect(clean(q('tr[data-set-id="1"] .status-name b'))).toBe('Miljøtilsyn');
    expect(cells(1).slice(1)).toEqual(['12', '184', '412/431', '96 %', '19 phone_android', '–', 'pending 4', 'chevron_right']);
    expect(q<HTMLElement>('tr[data-set-id="1"] .progress > span')!.style.width).toBe('96%');
    expect(clean(q('tr[data-set-id="2"] .status-name b'))).toBe('Egne kontroller');
    expect(cells(2).slice(1)).toEqual(['3', '9', 'Ingen udførte endnu', '–', '–', '–', '–', 'chevron_right']);
    expect(q('tr[data-set-id="2"] .progress')).toBeNull();
  });

  it('resolves År til dato, Kalenderår and Valgfri periode to from/to, and does not fetch while Fra is after Til',
    async () => {
      await render();

      expect(clean(q('label[for="complianceStatusPeriod"]'))).toBe('Periode');
      expect(all('#complianceStatusPeriod option').map(clean))
        .toEqual(['År til dato', 'Kalenderår 2026', 'Kalenderår 2025', 'Valgfri periode']);
      expect(service.getSets).toHaveBeenLastCalledWith('2026-01-01', '2026-12-20');
      expect(q('#complianceStatusFrom')).toBeNull();

      await change('#complianceStatusPeriod', 'thisYear');
      expect(service.getSets).toHaveBeenLastCalledWith('2026-01-01', '2026-12-31');
      await change('#complianceStatusPeriod', 'lastYear');
      expect(service.getSets).toHaveBeenLastCalledWith('2025-01-01', '2025-12-31');

      await change('#complianceStatusPeriod', 'custom');
      expect(clean(q('label[for="complianceStatusFrom"]'))).toBe('Fra');
      expect(clean(q('label[for="complianceStatusTo"]'))).toBe('Til');
      expect(q<HTMLInputElement>('#complianceStatusFrom')!.value).toBe('2025-01-01');
      expect(q<HTMLInputElement>('#complianceStatusTo')!.value).toBe('2025-12-31');
      const calls = service.getSets.mock.calls.length;

      // An error of the last read is not left standing under a period that is not read.
      fixture.componentInstance.error = 'Vælg en gyldig periode';
      await change('#complianceStatusFrom', '2026-03-01');
      expect(q('#complianceStatusError')).toBeNull();
      await change('#complianceStatusTo', '2026-02-01');
      expect(service.getSets).toHaveBeenCalledTimes(calls);
      // The numbers of the earlier period are not shown under an invalid one.
      expect(q('tr[data-set-id]')).toBeNull();
      await change('#complianceStatusTo', '');
      expect(service.getSets).toHaveBeenCalledTimes(calls);

      await change('#complianceStatusTo', '2026-04-30');
      expect(service.getSets).toHaveBeenCalledTimes(calls + 1);
      expect(service.getSets).toHaveBeenLastCalledWith('2026-03-01', '2026-04-30');
    });

  it('opens a set into its tree, and the rounds of a control in the side panel, for the chosen period', async () => {
    await render();

    q<HTMLButtonElement>('#complianceStatusToggle-1')!.click();
    detectChanges(fixture);
    expect(service.getSet).toHaveBeenCalledWith(1, '2026-01-01', '2026-12-20');
    expect(clean(q('tr[data-property-id="11"]'))).toContain('Ejendom A · CHR 12345');

    q<HTMLButtonElement>('#complianceStatusDone-21')!.click();
    detectChanges(fixture);
    expect(service.getRounds).toHaveBeenCalledWith(21, '2026-01-01', '2026-12-20');
    expect(clean(q('#complianceStatusRoundsPanel'))).toContain('Gyllebeholder – Tank 2');

    // Another period reloads the open set and closes the panel: its rounds belong to the old period.
    await change('#complianceStatusPeriod', 'lastYear');
    expect(service.getSet).toHaveBeenLastCalledWith(1, '2025-01-01', '2025-12-31');
    expect(q('#complianceStatusRoundsPanel')).toBeNull();
  });

  it('opens Udfør fra kontoret from a round\'s red chip, then reloads the set and the panel and shows the follow-ups and warnings',
    async () => {
      const round = {
        complianceId: 501, date: '2026-12-06', due: true, done: false, doneDate: null, workerInitials: null,
        registeredByOffice: false, registeredByName: null, deviations: [], remindOn: null, canRegister: true,
      };
      service.getRounds.mockReturnValue(of({success: true, message: '', model: {...structuredClone(ROUNDS), rounds: [round]}}));
      let dialogResult: unknown;
      const dialog = {open: vi.spyOn(TestBed.inject(MatDialog), 'open')
        .mockImplementation(() => ({afterClosed: () => of(dialogResult)}) as never)};
      await render();
      q<HTMLButtonElement>('#complianceStatusToggle-1')!.click();
      detectChanges(fixture);
      q<HTMLButtonElement>('#complianceStatusDone-21')!.click();
      detectChanges(fixture);

      // Annuller: nothing is reloaded.
      dialogResult = undefined;
      q<HTMLButtonElement>('#complianceStatusRegister-501')!.click();
      detectChanges(fixture);
      expect(dialog.open).toHaveBeenCalledWith(ComplianceOfficeRegistrationDialogComponent,
        expect.objectContaining({data: {complianceId: 501}}));
      expect(service.getSets).toHaveBeenCalledTimes(1);
      expect(service.getRounds).toHaveBeenCalledTimes(1);
      expect(q('#complianceStatusRegistered')).toBeNull();

      dialogResult = {
        caseId: 9001, followUpTaskIds: [41], alreadyRegistered: false,
        warnings: ['Opfølgningen kunne ikke oprettes – den oprettes ved næste forsøg'],
      };
      q<HTMLButtonElement>('#complianceStatusRegister-501')!.click();
      detectChanges(fixture);
      expect(service.getSets).toHaveBeenCalledTimes(2);
      expect(service.getSet).toHaveBeenLastCalledWith(1, '2026-01-01', '2026-12-20');
      expect(service.getRounds).toHaveBeenCalledTimes(2);
      expect(service.getRounds).toHaveBeenLastCalledWith(21, '2026-01-01', '2026-12-20');
      expect(q('#complianceStatusRoundsPanel')).not.toBeNull();
      expect(clean(q('#complianceStatusRegistered'))).toBe('#41 Åbn i Adhoc');
      expect(q('#complianceStatusRegisteredAdhoc-41')).not.toBeNull();
      expect(all('.complianceStatusRegisteredWarning').map(clean))
        .toEqual(['Opfølgningen kunne ikke oprettes – den oprettes ved næste forsøg']);

      // Closing the panel takes the notice with it.
      q<HTMLButtonElement>('#complianceStatusPanelClose')!.click();
      detectChanges(fixture);
      expect(q('#complianceStatusRegistered')).toBeNull();
      expect(q('.complianceStatusRegisteredWarning')).toBeNull();
    });
});
