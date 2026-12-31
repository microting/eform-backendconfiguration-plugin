import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {ActivatedRoute, Router, convertToParamMap, provideRouter} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  ControlStatusNumbers,
  ControlStatusSetRowModel,
} from '../../models/compliance-status.models';
import {ComplianceStatusService} from '../../services/compliance-status.service';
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

describe('ComplianceStatusPageComponent', () => {
  let fixture: ComponentFixture<ComplianceStatusPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  // The query the route carries; a test sets it before render() (the module is already built by then).
  let query: Record<string, string>;

  beforeEach(() => {
    vi.useFakeTimers({toFake: ['Date']});
    vi.setSystemTime(new Date(2026, 11, 20, 10, 0, 0));
    query = {};
    service = {
      getSets: vi.fn(() => of({success: true, message: '', model: structuredClone(SETS)})),
      getSet: vi.fn(),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceStatusPageComponent, TranslateModule.forRoot()],
      providers: [
        provideRouter([]),
        {provide: ActivatedRoute, useValue: {snapshot: {get queryParamMap() { return convertToParamMap(query); }}}},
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
    expect(cells(1).slice(1)).toEqual(['12', '184', '412/431', '96 %', '19 smartphone', '–', 'pending 4', 'chevron_right']);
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

  it('says "Ikke kørt endnu" for a set with properties but no control point, and the number for the others', async () => {
    service.getSets.mockReturnValue(of({success: true, message: '', model: [
      ...structuredClone(SETS),
      {setId: 3, name: 'Ny samling', isLocked: false, propertyCount: 2, numbers: numbers()},
      {setId: 4, name: 'Tom samling', isLocked: false, propertyCount: 0, numbers: numbers()},
    ]}));
    await render();

    expect(cells(3).slice(1, 3)).toEqual(['2', 'Ikke kørt endnu']);
    expect(clean(q('tr[data-set-id="3"] .status-not-run'))).toBe('Ikke kørt endnu');
    expect(cells(4).slice(1, 3)).toEqual(['0', '0']);
    expect(q('tr[data-set-id="1"] .status-not-run')).toBeNull();
    // A set with control points shows the number, never the notice.
    expect(cells(2).slice(1, 3)).toEqual(['3', '9']);
  });

  it('drills into a set\'s own page, carrying the period, from the name and from the chevron', async () => {
    await render();
    const navigate = vi.mocked(TestBed.inject(Router).navigate);

    q<HTMLButtonElement>('#complianceStatusToggle-1')!.click();
    expect(navigate).toHaveBeenLastCalledWith(
      ['/plugins/backend-configuration-pn/compliance-module', 'status', 1],
      {queryParams: {preset: 'ytd', from: '2026-01-01', to: '2026-12-20'}});

    await change('#complianceStatusPeriod', 'lastYear');
    q<HTMLButtonElement>('#complianceStatusDrill-2')!.click();
    expect(navigate).toHaveBeenLastCalledWith(
      ['/plugins/backend-configuration-pn/compliance-module', 'status', 2],
      {queryParams: {preset: 'lastYear', from: '2025-01-01', to: '2025-12-31'}});

    // The list no longer unfolds a tree inline, and has no rounds panel.
    expect(q('tr[data-level="property"]')).toBeNull();
    expect(q('#complianceStatusRoundsPanel')).toBeNull();
    expect(service.getSet).not.toHaveBeenCalled();
  });

  it('opens with the period the set\'s page sent back in the query', async () => {
    query = {preset: 'custom', from: '2026-03-01', to: '2026-04-30'};
    await render();

    expect(service.getSets).toHaveBeenLastCalledWith('2026-03-01', '2026-04-30');
    expect(q<HTMLSelectElement>('#complianceStatusPeriod')!.value).toBe('custom');
  });
});
