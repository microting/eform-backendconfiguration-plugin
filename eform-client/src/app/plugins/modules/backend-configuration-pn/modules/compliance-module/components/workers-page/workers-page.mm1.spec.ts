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
import {WorkerListRow} from '../../models/compliance-workers.models';
import {CompliancePropertiesService} from '../../services/compliance-properties.service';
import {ComplianceWorkerGroupsService} from '../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {ComplianceWorkersPageComponent, WORKER_LIST_FUNCTIONS} from './workers-page.component';

const BASE: WorkerListRow = {
  siteId: 1, firstName: '3', lastName: 'Skift', initials: null, employeeNo: '', roleId: null, roleName: null,
  phone: '', email: '', timeRegistrationEnabled: false, tags: [], properties: [], functionsOn: 2, functionsTotal: 6,
  functions: ['compliance', 'adhoc'], languageCode: 'da', hireDate: null, hireDateMissing: true,
  referencePeriodMonths: null,
};
const ROWS: WorkerListRow[] = [
  BASE,
  {...BASE, siteId: 2, firstName: 'bruger', lastName: 'test', initials: 'BT', employeeNo: '1042',
    tags: [{id: 7, name: 'Team 1'}], properties: [{id: 9, name: 'TEST PERFORMANCE', city: null}],
    referencePeriodMonths: 4, followsRoleStandard: true,
    avatarUrl: 'https://www.gravatar.com/avatar/abc?s=32&d=identicon'},
  {...BASE, siteId: 3, firstName: 'fsfdaf', lastName: 'sfsfdf', functionsOn: 1, functions: ['compliance'],
    properties: [{id: 4, name: 'Hedegård', city: 'Vejen'}, {id: 5, name: 'Mosegård', city: null},
      {id: 6, name: 'Skovly', city: 'Vejen'}], referencePeriodMonths: 12},
  {...BASE, siteId: 4, firstName: 'Uden', lastName: 'By', functions: undefined,
    properties: [{id: 5, name: 'Mosegård', city: null}, {id: 7, name: 'Engly', city: null}]},
];

/** MM-1: underline tabs with counts, avatar and "INI · lønnr", the Ejendomme cell, function icons and 48 t chips. */
describe('ComplianceWorkersPageComponent (MM-1)', () => {
  let fixture: ComponentFixture<ComplianceWorkersPageComponent>;
  let list: ReturnType<typeof vi.fn>;

  beforeEach(() => {
    list = vi.fn(() => of({success: true, message: '', model: {rows: structuredClone(ROWS), activeCount: 32, resignedCount: 2}}));
    TestBed.configureTestingModule({
      imports: [ComplianceWorkersPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceWorkersService, useValue: {list, roles: vi.fn(() => of({success: true, message: '', model: []}))}},
        {provide: BackendConfigurationPnPropertiesService, useValue: {
          getAllPropertiesDictionary: vi.fn(() => of({success: true, message: '', model: []})),
        }},
        {provide: CompliancePropertiesService, useValue: {list: vi.fn(() => of({success: true, message: '', model: {items: []}}))}},
        {provide: ComplianceWorkerGroupsService, useValue: {
          ensureMiljoeteam: vi.fn(() => of({success: true, message: '', model: null})),
          list: vi.fn(() => of({success: true, message: '', model: {groups: []}})),
        }},
        {provide: AppSettingsStateService, useValue: {
          getLanguages: vi.fn(() => of({success: true, message: '', model: {languages: []}})),
        }},
        {provide: MatDialog, useValue: {open: vi.fn()}},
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
  const text = (el: Element | null) => el?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const row = (siteId: number) => q(`#complianceWorkersTable tr[data-site-id="${siteId}"]`)!;

  it('shows Aktive and Ophørte as underline tab links with their counts; a click changes the tab', async () => {
    await render();

    const active = q('#complianceWorkersTab-active')!;
    const resigned = q('#complianceWorkersTab-resigned')!;
    expect(q('#complianceWorkersTabs')!.classList).toContain('mat-mdc-tab-nav-bar');
    expect(active.classList).not.toContain('tab');
    expect(text(active)).toBe('Aktive 32');
    expect(text(resigned)).toBe('Ophørte 2');
    expect(text(active.querySelector('.complianceWorkersTabCount'))).toBe('32');
    expect(active.getAttribute('aria-selected')).toBe('true');
    expect(resigned.getAttribute('aria-selected')).toBe('false');

    resigned.click();
    await settle();
    expect(list).toHaveBeenLastCalledWith(expect.objectContaining({tab: 'resigned'}));
    expect(q('#complianceWorkersTab-resigned')!.getAttribute('aria-selected')).toBe('true');
  });

  it('gives every worker the login avatar, else the default Gravatar, and the line "INI · lønnr"', async () => {
    await render();

    // René, 30.12.2026 (MED-avatar): no initials badge; a worker without a login gets Gravatar's default.
    expect(row(1).querySelector('.complianceWorkerInitials')).toBeNull();
    expect(row(1).querySelector<HTMLImageElement>('img.complianceWorkerAvatar')!.getAttribute('src'))
      .toBe('https://www.gravatar.com/avatar/?d=retro&s=32');
    expect(row(2).querySelector<HTMLImageElement>('img.complianceWorkerAvatar')!.getAttribute('src'))
      .toBe('https://www.gravatar.com/avatar/abc?s=32&d=identicon');
    expect(text(row(1).querySelector('.complianceWorkerSub'))).toBe('3S · —');
    expect(text(row(2).querySelector('.complianceWorkerSub'))).toBe('BT · 1042');
    expect(row(2).querySelector('.complianceWorkerSub')!.classList).toContain('mono');
  });

  it('writes "· standard" after the count for a worker with the role\'s standard (Skallen)', async () => {
    await render();

    expect(text(row(1).querySelector('.complianceWorkerFunctionsText'))).toBe('2 af 6');
    expect(text(row(2).querySelector('.complianceWorkerFunctionsText'))).toBe('2 af 6 · standard');
  });

  it('shows one property by its name, several grouped by town or counted; the link opens the list', async () => {
    await render();

    const cell = (siteId: number) => row(siteId).querySelector('.complianceWorkerProperties')!;
    expect(text(cell(1))).toBe('—');
    expect(text(cell(2))).toBe('TEST PERFORMANCE');
    expect(cell(2).querySelector('a')).toBeNull();
    expect(text(cell(3))).toBe('Vejen 2 · Uden by 1');
    expect(text(cell(4))).toBe('2 ejendomme');

    (cell(3).querySelector('a') as HTMLElement).click();
    await settle();
    const items = Array.from(document.querySelectorAll('.cdk-overlay-container .complianceWorkerPropertiesItem'));
    expect(items.map(i => text(i))).toEqual(['Hedegård', 'Mosegård', 'Skovly']);
  });

  it('shows the six function icons, on in blue and off in grey, then "n af 6"', async () => {
    await render();

    expect(WORKER_LIST_FUNCTIONS.map(f => f.id))
      .toEqual(['compliance', 'adhoc', 'archive', 'halebid', 'chemical', 'timeRegistration']);
    const icons = Array.from(row(1).querySelectorAll('.complianceWorkerFunctionIcon'));
    expect(icons.map(i => i.getAttribute('data-fn'))).toEqual(WORKER_LIST_FUNCTIONS.map(f => f.id));
    expect(icons.map(i => i.classList.contains('complianceWorkerFunctionIcon--on')))
      .toEqual([true, true, false, false, false, false]);
    expect(text(row(1).querySelector('.complianceWorkerFunctionsText'))).toBe('2 af 6');
    // An older server sends no list: the count only.
    expect(row(4).querySelectorAll('.complianceWorkerFunctionIcon')).toHaveLength(0);
    expect(text(row(4).querySelector('.complianceWorkerFunctionsText'))).toBe('2 af 6');
  });

  it('shows the groups as blue chips', async () => {
    await render();

    const chips = Array.from(row(2).querySelectorAll('.complianceWorkerGroups .tag-blue'));
    expect(chips.map(c => text(c))).toEqual(['Team 1']);
  });

  it('writes 48 t on one line and shows 4 m green and 12 m amber as chips; none stays "—"', async () => {
    await render();

    const header = Array.from(fixture.nativeElement.querySelectorAll('#complianceWorkersTable thead th') as NodeListOf<HTMLElement>)
      .find(th => text(th) === '48 t')!;
    expect(header.style.whiteSpace).toBe('nowrap');
    const chip = (siteId: number) => row(siteId).querySelector('.complianceWorkerPeriod .complianceWorkerPeriodChip');
    expect(text(chip(2))).toBe('4 m');
    expect(chip(2)!.classList).toContain('tag-green');
    expect(text(chip(3))).toBe('12 m');
    expect(chip(3)!.classList).toContain('tag-amber');
    expect(chip(1)).toBeNull();
    expect(text(row(1).querySelector('.complianceWorkerPeriod'))).toBe('—');
  });
});
