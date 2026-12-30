import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {Router} from '@angular/router';
import {MatDialog} from '@angular/material/dialog';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {AppSettingsStateService} from 'src/app/modules/application-settings/components/store';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {BackendConfigurationPnPropertiesService} from '../../../../services/backend-configuration-pn-properties.service';
import {WorkerListModel, WorkerListRow} from '../../models/compliance-workers.models';
import {CompliancePropertiesService} from '../../services/compliance-properties.service';
import {ComplianceWorkerGroupsService} from '../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {ComplianceWorkerResignDialogComponent} from './resign-dialog/resign-dialog.component';
import {ComplianceWorkerDialogComponent} from './worker-dialog/worker-dialog.component';
import {ComplianceWorkersPageComponent, WORKERS_SEARCH_DEBOUNCE_MS, functionsText} from './workers-page.component';

const ACTIVE: WorkerListRow = {
  siteId: 42, firstName: 'Mette', lastName: 'Lund', initials: 'MLU', employeeNo: '1021', roleId: 2,
  roleName: 'Medarbejder', phone: '12345678', email: '', timeRegistrationEnabled: true,
  tags: [{id: 7, name: 'Stald'}, {id: 8, name: 'Mark'}, {id: 9, name: 'Kontor'}],
  properties: [{id: 3, name: 'Hedegård', city: 'Grindsted'}, {id: 4, name: 'Bakkegård', city: 'Grindsted'},
    {id: 5, name: 'Skovly', city: 'Vejen'}],
  functionsOn: 4, functionsTotal: 6, languageCode: 'da', hireDate: '2026-03-15', hireDateMissing: false,
  referencePeriodMonths: 4,
};
const LEGACY: WorkerListRow = {
  ...ACTIVE, siteId: 43, firstName: 'Ivan', lastName: 'Petrenko', initials: null, employeeNo: '', roleId: null,
  roleName: null, tags: [], properties: [{id: 3, name: 'Hedegård', city: null}], languageCode: 'uk-UA',
  hireDate: null, hireDateMissing: true, referencePeriodMonths: null,
};
const RESIGNED: WorkerListRow = {
  ...ACTIVE, siteId: 44, firstName: 'Lars', lastName: 'Bjerg', initials: 'LBJ', tags: [], resignedAt: '2026-11-30',
  resignReason: 3, resignReasonText: null,
};

describe('ComplianceWorkersPageComponent', () => {
  let fixture: ComponentFixture<ComplianceWorkersPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let dialog: {open: ReturnType<typeof vi.fn>};
  let dialogResults: unknown[];

  function listModel(tab: string): WorkerListModel {
    return {rows: structuredClone(tab === 'resigned' ? [RESIGNED] : [ACTIVE, LEGACY]), activeCount: 2, resignedCount: 1};
  }

  beforeEach(() => {
    dialogResults = [];
    service = {
      list: vi.fn((request: {tab: string}) => of({success: true, message: '', model: listModel(request.tab)})),
      roles: vi.fn(() => of({success: true, message: '', model: [
        {id: 2, key: 'employee', name: 'Medarbejder', sortOrder: 2, isLeader: false},
        {id: 1, key: 'leader', name: 'Leder', sortOrder: 1, isLeader: true},
      ]})),
      rehire: vi.fn(() => of({success: true, message: ''})),
    };
    dialog = {open: vi.fn(() => ({afterClosed: () => of(dialogResults.shift())}))};
    TestBed.configureTestingModule({
      imports: [ComplianceWorkersPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceWorkersService, useValue: service},
        {provide: BackendConfigurationPnPropertiesService, useValue: {
          getAllPropertiesDictionary: vi.fn(() => of({success: true, message: '', model: [{id: 3, name: 'Hedegård'}]})),
        }},
        // P2: the towns of the property picker.
        {provide: CompliancePropertiesService, useValue: {list: vi.fn(() => of({success: false, message: ''}))}},
        {provide: ComplianceWorkerGroupsService, useValue: {
          ensureMiljoeteam: vi.fn(() => of({success: true, message: '', model: {
            state: 'ok', tagId: 1, name: 'Miljøteam', propertyCount: 1, without: [],
          }})),
          list: vi.fn(() => of({success: true, message: '', model: {groups: [{
            tagId: 7, name: 'Stald', description: null, kind: 'normal', locked: false, members: [], openTasks: [],
          }]}})),
        }},
        {provide: AppSettingsStateService, useValue: {
          getLanguages: vi.fn(() => of({success: true, message: '', model: {languages: [
            {id: 1, name: 'Danish', languageCode: 'da', isActive: true},
            {id: 2, name: 'English', languageCode: 'en-US', isActive: false},
          ]}})),
        }},
        {provide: MatDialog, useValue: dialog},
        {provide: Router, useValue: {navigate: vi.fn()}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    vi.spyOn(MatTooltip.prototype, 'show').mockImplementation(() => undefined);
  });

  afterEach(() => {
    fixture?.destroy();
    vi.useRealTimers();
    vi.restoreAllMocks();
    document.querySelector('.cdk-overlay-container')?.replaceChildren();
  });

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceWorkersPageComponent);
    await settle();
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const overlay = (): HTMLElement => document.querySelector('.cdk-overlay-container') as HTMLElement;
  /** A cell's text nodes joined by spaces: Angular drops the whitespace between elements. */
  const textParts = (node: Node): string[] => node.nodeType === Node.TEXT_NODE
    ? [node.textContent ?? '']
    : Array.from(node.childNodes).flatMap(textParts);
  const cellText = (td: Element): string => textParts(td).join(' ').trim().replace(/\s+/g, ' ');
  const cells = () => Array.from(fixture.nativeElement.querySelectorAll('#complianceWorkersTable tbody tr'))
    .map((tr: any) => Array.from(tr.querySelectorAll('td')).slice(0, -1).map(td => cellText(td as Element)));

  async function click(selector: string): Promise<void> {
    q<HTMLButtonElement>(selector)!.click();
    await settle();
  }

  it('shows Aktive with counts and the columns of the spec; legacy workers show "—"', async () => {
    await render();

    expect(service.list).toHaveBeenCalledWith({
      tab: 'active', search: '', roleId: null, tagId: null, propertyId: null, languageCode: null,
    });
    expect(q('#complianceWorkersPage')).not.toBeNull();
    expect(text('#complianceWorkersTitle')).toBe('Medarbejdere');
    // The "+" icon comes first (Skallen); the label is unchanged.
    expect(text('#complianceWorkersCreate')).toBe('addOpret medarbejder');
    expect(q('#complianceWorkersCreate mat-icon')!.getAttribute('aria-hidden')).toBe('true');
    expect(text('#complianceWorkersTab-active')).toBe('Aktive 2');
    expect(text('#complianceWorkersTab-resigned')).toBe('Ophørte 1');
    expect(q('#complianceWorkersTab-active')!.getAttribute('aria-selected')).toBe('true');
    expect(text('#complianceWorkersShowing')).toBe('Viser 2 af 2');
    expect(Array.from(fixture.nativeElement.querySelectorAll('#complianceWorkersTable thead th')).slice(0, -1)
      .map((th: any) => th.textContent.trim()))
      .toEqual(['Navn', 'Rolle', 'Mobilnummer', 'Grupper', 'Ejendomme', 'Funktioner', 'Sprog', 'Ansat', '48 t']);
    // Sprog: the visible code, then the name a screen reader reads (René, 30.12.2026: only the code is visible).
    expect(cells()).toEqual([
      ['Mette Lund MLU · 1021', 'Medarbejder', '12345678', 'Stald Mark +1', 'Grindsted 2 · Vejen 1', '4 af 6',
        'DA Dansk', '03-2026', '4 m'],
      ['Ivan Petrenko IP · —', '—', '12345678', '—', 'Hedegård', '4 af 6', 'UK Ukrainsk', '—', '—'],
    ]);
    // Roles in their order.
    expect(Array.from(q<HTMLSelectElement>('#complianceWorkersRole')!.options).map(o => o.textContent!.trim()))
      .toEqual(['Rolle: alle', 'Leder', 'Medarbejder']);
  });

  it('MM-2: Ophørt is a red chip with the date; the reason beside it, "Andet" with its text, no date only "Ophørt"', async () => {
    const other: WorkerListRow = {...RESIGNED, siteId: 45, firstName: 'Ane', lastName: 'Dal', properties: [],
      resignedAt: null, resignReason: 5, resignReasonText: 'Flyttet'};
    service.list.mockImplementation((request: {tab: string}) => of({success: true, message: '', model: {
      ...listModel(request.tab), rows: request.tab === 'resigned' ? [structuredClone(RESIGNED), other] : [],
    }}));
    await render();
    await click('#complianceWorkersTab-resigned');

    const chips = Array.from(fixture.nativeElement.querySelectorAll('.complianceWorkerResignedChip')) as HTMLElement[];
    expect(chips.map(c => c.className.split(' ').filter(x => x.startsWith('tag-')))).toEqual([['tag-red'], ['tag-red']]);
    expect(chips.map(c => c.textContent!.trim())).toEqual(['Ophørt 30-11-2026', 'Ophørt']);
    expect(cells()[1].slice(3)).toEqual(['—', '03-2026', 'Ophørt Andet Flyttet']);
    expect(q('#complianceWorkerSelect-0')).toBeNull();
  });

  it('Ophørte shows Ophørt with the reason and the note, and only Genansæt', async () => {
    await render();
    await click('#complianceWorkersTab-resigned');

    expect(service.list).toHaveBeenLastCalledWith(expect.objectContaining({tab: 'resigned'}));
    expect(text('#complianceWorkersResignedNote')).toBe(
      'Ophørte medarbejdere har ikke adgang til AppM6. Deres timer og registreringer bliver stående.');
    expect(Array.from(fixture.nativeElement.querySelectorAll('#complianceWorkersTable thead th')).slice(0, -1)
      .map((th: any) => th.textContent.trim())).toEqual(['Navn', 'Rolle', 'Grupper', 'Ejendomme', 'Ansat', 'Ophørt']);
    expect(cells()).toEqual([['Lars Bjerg LBJ · 1021', 'Medarbejder', '—', 'Grindsted 2 · Vejen 1',
      '03-2026', 'Ophørt 30-11-2026 Sæsonansættelse slut']]);
    expect(text('#complianceWorkersShowing')).toBe('Viser 1 af 1');

    await click('#actionMenu0');
    expect(overlay().querySelector('#complianceWorkerEdit-0')).toBeNull();
    (overlay().querySelector('#complianceWorkerRehire-0') as HTMLElement).click();
    await settle();
    expect(text('#complianceWorkersRehireConfirm span')).toBe('Genansæt Lars Bjerg?');
    await click('#complianceWorkersRehireConfirmBtn');
    expect(service.rehire).toHaveBeenCalledWith(44);
    expect(q('#complianceWorkersRehireConfirm')).toBeNull();
    expect(service.list).toHaveBeenCalledTimes(3);
  });

  it('filters by search (debounced) and Rolle, and Nulstil clears them', async () => {
    vi.useFakeTimers();
    await render();

    const search = q<HTMLInputElement>('#complianceWorkersSearch')!;
    search.value = 'Mette';
    search.dispatchEvent(new Event('input'));
    vi.advanceTimersByTime(WORKERS_SEARCH_DEBOUNCE_MS);
    expect(service.list).toHaveBeenLastCalledWith(expect.objectContaining({search: 'Mette'}));

    const role = q<HTMLSelectElement>('#complianceWorkersRole')!;
    role.selectedIndex = 1;
    role.dispatchEvent(new Event('change'));
    expect(service.list).toHaveBeenLastCalledWith({
      tab: 'active', search: 'Mette', roleId: 1, tagId: null, propertyId: null, languageCode: null,
    });

    detectChanges(fixture);
    q<HTMLButtonElement>('#complianceWorkersReset')!.click();
    expect(service.list).toHaveBeenLastCalledWith({
      tab: 'active', search: '', roleId: null, tagId: null, propertyId: null, languageCode: null,
    });
    // One call for Nulstil: the debounced search does not load the cleared list a second time.
    const calls = service.list.mock.calls.length;
    vi.advanceTimersByTime(WORKERS_SEARCH_DEBOUNCE_MS);
    expect(service.list).toHaveBeenCalledTimes(calls);
  });

  it('Opret and Redigér open the worker dialog with the pickers, and reload after a save', async () => {
    await render();

    dialogResults.push({saved: {siteId: 50, initials: 'ABE', warnings: []}});
    await click('#complianceWorkersCreate');
    expect(dialog.open).toHaveBeenLastCalledWith(ComplianceWorkerDialogComponent, expect.objectContaining({
      data: expect.objectContaining({
        row: null,
        tags: [{id: 7, name: 'Stald'}],
        properties: [{id: 3, name: 'Hedegård', city: null}],
        languages: [
          {languageCode: 'da', name: 'Compliance workers: Danish'},
          {languageCode: 'en-US', name: 'Compliance workers: English'},
          {languageCode: 'uk-UA', name: 'Compliance workers: Ukrainian'},
        ],
      }),
    }));
    expect(service.list).toHaveBeenCalledTimes(2);

    await click('#actionMenu0');
    (overlay().querySelector('#complianceWorkerEdit-0') as HTMLElement).click();
    await settle();
    expect(dialog.open.mock.calls.at(-1)![1].data.row.siteId).toBe(42);
  });

  it('Ophør opens the resign dialog from the menu and from Redigér, and reloads after it', async () => {
    await render();

    dialogResults.push(true);
    await click('#actionMenu0');
    (overlay().querySelector('#complianceWorkerResign-0') as HTMLElement).click();
    await settle();
    expect(dialog.open).toHaveBeenLastCalledWith(ComplianceWorkerResignDialogComponent,
      expect.objectContaining({data: {row: expect.objectContaining({siteId: 42})}}));
    expect(service.list).toHaveBeenCalledTimes(2);

    dialogResults.push({resign: true}, false);
    fixture.componentInstance.edit(fixture.componentInstance.rows[1]);
    expect(dialog.open).toHaveBeenCalledTimes(3);
    expect(dialog.open.mock.calls.at(-1)![0]).toBe(ComplianceWorkerResignDialogComponent);
    expect(dialog.open.mock.calls.at(-1)![1].data.row.siteId).toBe(43);
    expect(service.list).toHaveBeenCalledTimes(2);
  });

  it('shows the load error when the list is refused without a reason', async () => {
    service.list.mockReturnValue(of({success: false, message: ''}));
    await render();
    expect(text('#complianceWorkersError')).toBe('Medarbejderne kunne ikke hentes');
  });

  it('writes Funktioner as "n af 6"', () => {
    expect(functionsText({functionsOn: 4, functionsTotal: 6}))
      .toEqual({key: 'Compliance workers: {{on}} of {{total}}', params: {on: 4, total: 6}});
    // MED-fnstd: a worker with the role's standard reads "4 af 6 · standard" (Skallen).
    expect(functionsText({functionsOn: 4, functionsTotal: 6, followsRoleStandard: true}))
      .toEqual({key: 'Compliance workers: {{on}} of {{total}} · standard', params: {on: 4, total: 6}});
  });
});
