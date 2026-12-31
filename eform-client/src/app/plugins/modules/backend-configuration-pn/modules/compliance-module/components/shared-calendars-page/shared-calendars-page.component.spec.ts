import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {Router} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {SharedCalendarRowModel} from '../../../../public/shared-calendar/shared-calendar.models';
import {ComplianceSharedCalendarsService} from '../../services/compliance-shared-calendars.service';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {ComplianceSharedCalendarsPageComponent} from './shared-calendars-page.component';

const ROWS: SharedCalendarRowModel[] = [
  {
    propertyId: 11, propertyName: 'Ejendom A', chr: '12345',
    // The server's order: the locked Microting set first, then by name.
    sets: [
      {controlSetId: 1, name: 'Miljøtilsyn', isLocked: true, controlCount: 4, runningCount: 3},
      {controlSetId: 5, name: 'Egen', isLocked: false, controlCount: 2, runningCount: 1},
      {controlSetId: 6, name: 'Ældre', isLocked: false, controlCount: 1, runningCount: 0},
    ],
    shownSetIds: [1],
    link: null,
  },
  {
    propertyId: 12, propertyName: 'Ejendom B', chr: null,
    sets: [{controlSetId: 1, name: 'Miljøtilsyn', isLocked: true, controlCount: 2, runningCount: 0}],
    shownSetIds: [1],
    link: null,
  },
];

describe('ComplianceSharedCalendarsPageComponent', () => {
  let fixture: ComponentFixture<ComplianceSharedCalendarsPageComponent>;
  let service: {getSharedCalendars: ReturnType<typeof vi.fn>; saveSets: ReturnType<typeof vi.fn>};
  let router: {navigate: ReturnType<typeof vi.fn>};

  const el = (): HTMLElement => fixture.nativeElement;
  const text = (node: Element | null): string => node!.textContent!.replace(/\s+/g, ' ').trim();

  beforeEach(() => {
    service = {
      getSharedCalendars: vi.fn(() => of({success: true, message: '', model: structuredClone(ROWS)})),
      saveSets: vi.fn(() => of({success: true, message: '', model: [1, 5]})),
    };
    router = {navigate: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceSharedCalendarsPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceSharedCalendarsService, useValue: service},
        {provide: Router, useValue: router},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceSharedCalendarsPageComponent);
  });

  afterEach(() => fixture?.destroy());

  it('lists properties with sets and shown sets, Miljøtilsyn first, and "Ingen kører endnu" when nothing runs', () => {
    detectChanges(fixture);

    expect(service.getSharedCalendars).toHaveBeenCalledTimes(1);
    expect(text(el().querySelector('#complianceSharedCalendarsLead'))).toBe(
      'Hver ejendom har én fælles kalender over frister for de opgaver, der kører. Vælg, hvilke kontrolsamlinger den ' +
      'viser. Kalenderen kan deles med et link og ses uden login – den viser kun opgaver, frister og om de er ' +
      'udført, ingen navne.');
    const heads = Array.from(el().querySelectorAll('#complianceSharedCalendarsTable thead th')).map(text);
    expect(heads.slice(0, 3)).toEqual(['Ejendom', 'Kontrolsamlinger med opgaver, der kører', 'Vises i den fælles kalender']);
    expect(el().querySelector('#complianceModuleTab-calendar')!.classList.contains('mdc-tab--active')).toBe(true);

    const rows = Array.from(el().querySelectorAll('#complianceSharedCalendarsTable tbody tr')) as HTMLElement[];
    expect(rows).toHaveLength(2);
    const [a, b] = rows.map(r => Array.from(r.querySelectorAll('td')));
    // Name and CHR are two blocks (bold name, CHR line below), so the cell text has no space between them.
    expect(text(a[0])).toBe('Ejendom ACHR 12345');
    expect(text(a[0].querySelector('b'))).toBe('Ejendom A');
    expect(text(a[0].querySelector('.helper-text'))).toBe('CHR 12345');
    expect(Array.from(a[1].querySelectorAll('.chip')).map(text)).toEqual(['Miljøtilsyn', 'Egen']);
    // A colour square before each name, the same colour for the same set on every row.
    expect(Array.from(a[1].querySelectorAll('.chip .compliance-set-dot')).map(d => d.getAttribute('data-dot')))
      .toEqual(['0', '1']);
    expect(Array.from(a[2].querySelectorAll('.chip')).map(text)).toEqual(['✓ Miljøtilsyn']);
    expect(text(b[0])).toBe('Ejendom B');
    expect(b[1].querySelectorAll('.chip')).toHaveLength(0);
    expect(text(b[1])).toBe('Ingen kører endnu');

    (rows[1].querySelector('#complianceSharedCalendarShow-12') as HTMLButtonElement).click();
    expect(router.navigate).toHaveBeenCalledWith([`${COMPLIANCE_MODULE_URL}/calendar`, 12]);
  });

  it('has icons on the buttons, and "Vis kalender" is off while the calendar shows nothing', () => {
    service.getSharedCalendars.mockReturnValue(of({
      success: true, message: '', model: [{...structuredClone(ROWS[0]), shownSetIds: []}, structuredClone(ROWS[1])],
    }));
    detectChanges(fixture);

    const setUp = el().querySelector('#complianceSharedCalendarSetUp-11')!;
    expect(text(setUp)).toBe('tuneOpsæt kalender');
    expect(text(el().querySelector('#complianceSharedCalendarShow-11'))).toBe('calendar_monthVis kalender');
    expect((el().querySelector('#complianceSharedCalendarShow-11') as HTMLButtonElement).disabled).toBe(true);
    expect((el().querySelector('#complianceSharedCalendarShow-12') as HTMLButtonElement).disabled).toBe(false);
    expect(text(el().querySelector('tr[data-property-id="11"] td:nth-child(3)'))).toBe('Ingen – kalenderen er tom');
  });

  it('says so outside the table when no property has a planned control', () => {
    service.getSharedCalendars.mockReturnValue(of({success: true, message: '', model: []}));
    detectChanges(fixture);

    expect(text(el().querySelector('#complianceSharedCalendarsEmpty')))
      .toBe('Der er ingen planlagte ejendomme endnu. Opsæt og start opgaver under Program og Planlægning.');
    expect(el().querySelector('#complianceSharedCalendarsTable')).toBeNull();
  });

  it('opens "Opsæt kalender" under the row and shows the saved choice in the row', () => {
    detectChanges(fixture);

    (el().querySelector('#complianceSharedCalendarSetUp-11') as HTMLButtonElement).click();
    detectChanges(fixture);
    const panelRow = el().querySelector('tr[data-sets-panel-for="11"]')!;
    expect(panelRow.previousElementSibling!.getAttribute('data-property-id')).toBe('11');

    (panelRow.querySelector('#complianceSharedCalendarSet-5') as HTMLInputElement).click();
    detectChanges(fixture);
    (panelRow.querySelector('#complianceSharedCalendarSetsSaveBtn') as HTMLButtonElement).click();
    detectChanges(fixture);

    expect(service.saveSets).toHaveBeenCalledWith(11, [1, 5]);
    const shown = el().querySelectorAll('tr[data-property-id="11"] td:nth-child(3) .chip');
    expect(Array.from(shown).map(text)).toEqual(['✓ Miljøtilsyn', '✓ Egen']);

    (el().querySelector('#complianceSharedCalendarSetUp-11') as HTMLButtonElement).click();
    detectChanges(fixture);
    expect(el().querySelector('tr[data-sets-panel-for]')).toBeNull();
  });
});
