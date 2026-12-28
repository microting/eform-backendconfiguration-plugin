import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {Router} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {AppSettingsStateService} from 'src/app/modules/application-settings/components/store';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {BackendConfigurationPnPropertiesService} from '../../../../services/backend-configuration-pn-properties.service';
import {MiljoeteamStatusModel} from '../../models/compliance-worker-groups.models';
import {CompliancePropertiesService} from '../../services/compliance-properties.service';
import {ComplianceWorkerGroupsService} from '../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {ComplianceMiljoeteamAssignDialogComponent} from '../miljoeteam-banner/assign-dialog/assign-dialog.component';
import {ComplianceWorkersPageComponent} from './workers-page.component';

/** R11 on Medarbejdere: Miljøteam ensured on open, the banner and Tildel, and the Gruppe picker from Grupper. */
describe('ComplianceWorkersPageComponent and Miljøteam', () => {
  let fixture: ComponentFixture<ComplianceWorkersPageComponent>;
  let workers: Record<string, ReturnType<typeof vi.fn>>;
  let groups: Record<string, ReturnType<typeof vi.fn>>;
  let dialog: {open: ReturnType<typeof vi.fn>};
  let status: MiljoeteamStatusModel;

  beforeEach(() => {
    status = {state: 'ok', tagId: 1, name: 'Miljøteam', propertyCount: 2, without: [{id: 3, name: 'Hedegård', city: null}]};
    workers = {
      list: vi.fn(() => of({success: true, message: '', model: {rows: [], activeCount: 0, resignedCount: 0}})),
      roles: vi.fn(() => of({success: true, message: '', model: []})),
    };
    groups = {
      ensureMiljoeteam: vi.fn(() => of({success: true, message: '', model: status})),
      list: vi.fn(() => of({success: true, message: '', model: {groups: [
        {tagId: 1, name: 'Miljøteam', description: null, kind: 'miljoeteam', locked: true, members: [], openTasks: []},
        {tagId: 7, name: 'Foder', description: null, kind: 'normal', locked: false, members: [], openTasks: []},
      ]}})),
    };
    dialog = {open: vi.fn(() => ({afterClosed: () => of('Mette Lund er nu i Miljøteam på Hedegård.')}))};
    TestBed.configureTestingModule({
      imports: [ComplianceWorkersPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceWorkersService, useValue: workers},
        {provide: ComplianceWorkerGroupsService, useValue: groups},
        {provide: BackendConfigurationPnPropertiesService, useValue: {
          getAllPropertiesDictionary: vi.fn(() => of({success: true, message: '', model: []})),
        }},
        // P2: the towns of the property picker.
        {provide: CompliancePropertiesService, useValue: {list: vi.fn(() => of({success: false, message: ''}))}},
        {provide: AppSettingsStateService, useValue: {
          getLanguages: vi.fn(() => of({success: true, message: '', model: {languages: []}})),
        }},
        {provide: MatDialog, useValue: dialog},
        {provide: Router, useValue: {navigate: vi.fn()}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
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

  const q = (selector: string): HTMLElement | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  it('ensures Miljøteam before reading the groups, and the Gruppe picker lists them', async () => {
    await render();

    expect(groups.ensureMiljoeteam).toHaveBeenCalledTimes(1);
    expect(groups.ensureMiljoeteam.mock.invocationCallOrder[0]).toBeLessThan(groups.list.mock.invocationCallOrder[0]);
    expect(fixture.componentInstance.tags).toEqual([{id: 1, name: 'Miljøteam'}, {id: 7, name: 'Foder'}]);
  });

  it('shows the banner on Aktive with Tildel; after Tildel the text shows and list and rule are read again', async () => {
    await render();
    expect(text('#complianceMiljoeteamBanner b')).toBe('1 ejendom mangler en medarbejder fra Miljøteam');
    const lists = workers.list.mock.calls.length;

    status = {...status, without: []};
    (q('#complianceMiljoeteamAssign-3') as HTMLButtonElement).click();
    await settle();

    expect(dialog.open).toHaveBeenCalledWith(ComplianceMiljoeteamAssignDialogComponent,
      expect.objectContaining({data: {property: {id: 3, name: 'Hedegård', city: null}, tagId: 1}}));
    expect(text('#complianceWorkersMessage')).toBe('Mette Lund er nu i Miljøteam på Hedegård.');
    expect(workers.list.mock.calls.length).toBe(lists + 1);
    expect(groups.ensureMiljoeteam).toHaveBeenCalledTimes(2);
    expect(text('#complianceMiljoeteamCovered')).toContain('Miljøteam er på alle 2 ejendomme');
  });

  it('no banner on Ophørte', async () => {
    await render();
    (q('#complianceWorkersTab-resigned') as HTMLButtonElement).click();
    await settle();

    expect(q('#complianceMiljoeteamBanner')).toBeNull();
  });

  it('a failed ensure hides the banner and still lists the groups', async () => {
    groups.ensureMiljoeteam.mockReturnValue(of({success: false, message: 'Nej'}));
    await render();

    expect(q('#complianceMiljoeteamBanner')).toBeNull();
    expect(q('#complianceMiljoeteamCovered')).toBeNull();
    expect(fixture.componentInstance.tags.map(t => t.id)).toEqual([1, 7]);
  });
});
