import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {provideRouter} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {MiljoeteamStatusModel, WorkerGroupRow} from '../../models/compliance-worker-groups.models';
import {WorkerListRow} from '../../models/compliance-workers.models';
import {ComplianceWorkerGroupsService} from '../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {ComplianceWorkerGroupsPageComponent} from './worker-groups-page.component';
import {ComplianceStandardGroupsDialogComponent} from './standard-groups-dialog/standard-groups-dialog.component';

const METTE = {siteId: 42, name: 'Mette Lund', initials: 'MLU', roleName: 'Medarbejder'};
const MILJOETEAM: WorkerGroupRow = {
  tagId: 1, name: 'Miljøteam', description: null, kind: 'miljoeteam', locked: true, members: [METTE], openTasks: [],
};
const FODER: WorkerGroupRow = {
  tagId: 7, name: 'Foder', description: 'Fodring, silo og vand', kind: 'normal', locked: false, members: [METTE],
  openTasks: [{propertyId: 3, propertyName: 'Hedegård', count: 2, members: [METTE]}],
};
const KONTOR: WorkerGroupRow = {...FODER, tagId: 8, name: 'Kontor', description: null, members: [], openTasks: []};
const worker = (siteId: number, firstName: string, lastName: string) => ({
  siteId, firstName, lastName, initials: null, roleName: null, tags: [], properties: [],
}) as unknown as WorkerListRow;

describe('ComplianceWorkerGroupsPageComponent', () => {
  let fixture: ComponentFixture<ComplianceWorkerGroupsPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let dialog: {open: ReturnType<typeof vi.fn>};
  let ensured: MiljoeteamStatusModel;

  beforeEach(() => {
    ensured = {state: 'ok', tagId: 1, name: 'Miljøteam', propertyCount: 2, without: []};
    service = {
      ensureMiljoeteam: vi.fn(() => of({success: true, message: '', model: ensured})),
      list: vi.fn(() => of({success: true, message: '', model: {groups: structuredClone([MILJOETEAM, FODER, KONTOR])}})),
      create: vi.fn(() => of({success: true, message: '', model: {tagId: 8}})),
      update: vi.fn(() => of({success: true, message: ''})),
      delete: vi.fn(() => of({success: true, message: ''})),
      addMember: vi.fn(() => of({success: true, message: ''})),
      removeMember: vi.fn(() => of({success: true, message: ''})),
    };
    dialog = {open: vi.fn(() => ({afterClosed: () => of(true)}))};
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerGroupsPageComponent, TranslateModule.forRoot()],
      providers: [
        provideRouter([]),
        {provide: ComplianceWorkerGroupsService, useValue: service},
        {provide: ComplianceWorkersService, useValue: {
          list: vi.fn(() => of({success: true, message: '', model: {
            rows: [worker(42, 'Mette', 'Lund'), worker(43, 'Ivan', 'Petrenko')], activeCount: 2, resignedCount: 0,
          }})),
        }},
        {provide: MatDialog, useValue: dialog},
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
    fixture = TestBed.createComponent(ComplianceWorkerGroupsPageComponent);
    await settle();
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  async function click(selector: string): Promise<void> {
    q<HTMLButtonElement>(selector)!.click();
    await settle();
  }

  async function type(selector: string, value: string): Promise<void> {
    const input = q<HTMLInputElement>(selector)!;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await settle();
  }

  it('ensures Miljøteam before listing, shows it first and locked, and selects it', async () => {
    await render();

    expect(service.ensureMiljoeteam).toHaveBeenCalledWith();
    expect(service.ensureMiljoeteam.mock.invocationCallOrder[0]).toBeLessThan(service.list.mock.invocationCallOrder[0]);
    expect(text('#complianceWorkerGroupsTitle')).toBe('Grupper');
    expect(text('#complianceWorkerGroup-1')).toContain('Miljøteam');
    expect(text('#complianceWorkerGroup-1')).toContain('Låst');
    expect(text('#complianceWorkerGroupLockedText')).toContain('Gruppen er låst');
    expect(q('#complianceWorkerGroupName')).toBeNull();
    expect(q('#complianceWorkerGroupDelete')).toBeNull();
    expect(q('#complianceWorkerGroupRemove-42')).toBeNull();
    expect(q('#complianceWorkerGroupCandidates')).toBeNull();
  });

  it('the list subtitle: the single-cover warning, or the Ansvarsområde up to the first comma', async () => {
    await render();

    expect(text('#complianceWorkerGroupWarn-7')).toBe('Kun én kan løse opgaverne på en ejendom');
    expect(text('#complianceWorkerGroupCount-7')).toBe('1');
  });

  it('a normal group: members with Fjern, the others with Tilføj, open tasks with who can solve them', async () => {
    await render();
    await click('#complianceWorkerGroup-7');

    expect(q<HTMLInputElement>('#complianceWorkerGroupName')!.value).toBe('Foder');
    expect(q<HTMLTextAreaElement>('#complianceWorkerGroupDescription')!.value).toBe('Fodring, silo og vand');
    expect(text('#complianceWorkerGroupMembersTitle')).toBe('I Foder 1');
    expect(q('#complianceWorkerGroupRemove-42')).not.toBeNull();
    expect(q('#complianceWorkerGroupCandidate-42')).toBeNull();
    expect(q('#complianceWorkerGroupAdd-43')).not.toBeNull();
    expect(text('#complianceWorkerGroupOpenTasks-3')).toBe('Hedegård · 2 åbne · Kun Mette Lund – overvej én mere');
    const remove = q<HTMLButtonElement>('#complianceWorkerGroupDelete')!;
    expect(remove.disabled).toBe(true);
    expect(remove.title).toBe('Tag medarbejderne ud af gruppen først');

    await click('#complianceWorkerGroupAdd-43');
    expect(service.addMember).toHaveBeenCalledWith(7, 43);
    expect(text('#complianceWorkerGroupsMessage')).toBe('Ivan Petrenko er tilføjet – nu i Foder.');

    await click('#complianceWorkerGroupRemove-42');
    expect(service.removeMember).toHaveBeenCalledWith(7, 42);
    expect(text('#complianceWorkerGroupsMessage')).toBe('Mette Lund er taget ud af Foder.');
  });

  it('search filters "Alle medarbejdere" by name', async () => {
    await render();
    await click('#complianceWorkerGroup-8');
    await type('#complianceWorkerGroupSearch', 'iva');

    expect(q('#complianceWorkerGroupAdd-43')).not.toBeNull();
    expect(q('#complianceWorkerGroupAdd-42')).toBeNull();
    expect(text('#complianceWorkerGroupNoMembers')).toBe('Ingen medarbejdere endnu. Tryk Tilføj i listen herunder.');
  });

  it('Ny gruppe: needs a name, sends it trimmed with the Ansvarsområde, and selects the new group', async () => {
    await render();
    await click('#complianceWorkerGroupsCreate');

    expect(text('#complianceWorkerGroupNewTitle')).toBe('Ny gruppe');
    expect(q<HTMLButtonElement>('#complianceWorkerGroupSave')!.disabled).toBe(true);
    await type('#complianceWorkerGroupName', '  Kontor ');
    await type('#complianceWorkerGroupDescription', '');
    await click('#complianceWorkerGroupSave');

    expect(service.create).toHaveBeenCalledWith({name: 'Kontor', description: null});
    expect(text('#complianceWorkerGroupsMessage'))
      .toBe('Kontor er oprettet. Tryk Tilføj ud for de medarbejdere, der skal være med.');
    expect(q<HTMLInputElement>('#complianceWorkerGroupName')!.value).toBe('Kontor');
    expect(q('#complianceWorkerGroup-8')!.getAttribute('aria-pressed')).toBe('true');
  });

  it('a refused save shows the server reason and keeps the edit', async () => {
    service.update.mockReturnValue(of({success: false, message: 'Der findes allerede en gruppe med det navn.'}));
    await render();
    await click('#complianceWorkerGroup-7');
    await type('#complianceWorkerGroupName', 'Kontor');
    await click('#complianceWorkerGroupSave');

    expect(service.update).toHaveBeenCalledWith(7, {name: 'Kontor', description: 'Fodring, silo og vand'});
    expect(text('#complianceWorkerGroupsError')).toBe('Der findes allerede en gruppe med det navn.');
    expect(q<HTMLInputElement>('#complianceWorkerGroupName')!.value).toBe('Kontor');
  });

  it('Slet on an empty group asks first, then deletes', async () => {
    await render();
    await click('#complianceWorkerGroup-8');
    await click('#complianceWorkerGroupDelete');
    expect(service.delete).not.toHaveBeenCalled();
    await click('#complianceWorkerGroupDeleteConfirm');

    expect(service.delete).toHaveBeenCalledWith(8);
    expect(text('#complianceWorkerGroupsMessage')).toBe('Kontor er slettet.');
  });

  it('Miljøteam deleted outside: offers "Opret Miljøteam igen", which repairs', async () => {
    ensured = {state: 'deletedOutside', tagId: 1, name: null, propertyCount: 2, without: []};
    await render();
    expect(text('#complianceMiljoeteamDeletedOutside')).toContain('Miljøteam er slettet uden for denne side');

    service.ensureMiljoeteam.mockReturnValue(of({success: true, message: '', model: {...ensured, state: 'ok', tagId: 5}}));
    await click('#complianceMiljoeteamRepair');

    expect(service.ensureMiljoeteam).toHaveBeenLastCalledWith(true);
    expect(q('#complianceMiljoeteamDeletedOutside')).toBeNull();
    expect(text('#complianceWorkerGroupsMessage')).toBe('Miljøteam er oprettet igen.');
  });

  it('Opret standardgrupper opens the preview dialog and reloads after it', async () => {
    await render();
    const lists = service.list.mock.calls.length;
    await click('#complianceWorkerGroupsStandard');

    expect(dialog.open).toHaveBeenCalledWith(ComplianceStandardGroupsDialogComponent, expect.anything());
    expect(service.list.mock.calls.length).toBe(lists + 1);
    expect(text('#complianceWorkerGroupsMessage')).toBe('Standardgrupperne er oprettet.');
  });

  describe('MM-6: laid out as Skallen', () => {
    const staff = (siteId: number, firstName: string, initials: string, roleId: number, roleName: string,
      tags: {id: number; name: string}[]) =>
      ({...worker(siteId, firstName, 'Test'), initials, roleId, roleName, tags}) as WorkerListRow;

    beforeEach(() => {
      const workers = TestBed.inject(ComplianceWorkersService) as unknown as {list: ReturnType<typeof vi.fn>};
      workers.list.mockReturnValue(of({success: true, message: '', model: {
        rows: [
          staff(51, 'Anna', 'AT', 2, 'Medarbejder', [{id: 7, name: 'Foder'}, {id: 9, name: 'Verify Team'}]),
          staff(52, 'Bo', 'BT', 3, 'Leder', []),
          staff(53, 'Carl', 'CT', 2, 'Medarbejder', []),
        ], activeCount: 3, resignedCount: 0,
      }}));
    });

    it('title "Grupper" under the breadcrumb, the Skallen lead, and the list card highlights the chosen group', async () => {
      await render();

      expect(text('#complianceWorkerGroupsTitle')).toBe('Grupper');
      expect(text('#complianceWorkerGroupsBreadcrumb')).toMatch(/^Medarbejdere ?› ?Grupper$/);
      expect(text('#complianceWorkerGroupsLead'))
        .toBe('En gruppe modtager opgaver i Adhoc og Kontroller. Grupper giver ikke rettigheder – det gør rollen.');
      expect(q('#complianceWorkerGroup-1')!.parentElement!.classList).toContain('archive-folder-row--selected');
      expect(q('#complianceWorkerGroup-8')!.parentElement!.classList).not.toContain('archive-folder-row--selected');
      expect(text('#complianceWorkerGroup-8')).toContain('—');
    });

    it('members show initials, name, role and a × button; candidates show role and their other groups', async () => {
      await render();
      await click('#complianceWorkerGroup-8');

      expect(text('#complianceWorkerGroupTitle')).toContain('Kontor');
      expect(q('#complianceWorkerGroupDelete')).not.toBeNull();
      expect(text('#complianceWorkerGroupCandidate-51 .badge')).toBe('AT');
      expect(text('#complianceWorkerGroupCandidateDetail-51')).toBe('Medarbejder · Foder · Verify Team');
      expect(text('#complianceWorkerGroupAdd-51')).toBe('Tilføj');
      expect(q('#complianceWorkerGroupAdd-51')!.hasAttribute('mat-stroked-button')).toBe(true);
      expect(q('#complianceWorkerGroupCandidateDetail-52')!.textContent!.trim()).toBe('Leder');

      await click('#complianceWorkerGroup-7');
      const member = Array.from(q('#complianceWorkerGroupMember-42')!.children, c => c.textContent!.trim());
      expect(member).toEqual(['MLU', 'Mette Lund', 'Medarbejder', 'close']);
      expect(q('#complianceWorkerGroupRemove-42')!.getAttribute('aria-label')).toBe('Tag Mette Lund ud af Foder');
      // Anna is in Foder already: her other group is only Verify Team.
      expect(text('#complianceWorkerGroupCandidateDetail-51')).toBe('Medarbejder · Verify Team');
    });

    it('the Rolle filter lists the workers\' roles by name and narrows "Alle medarbejdere"', async () => {
      await render();
      await click('#complianceWorkerGroup-8');
      const role = q<HTMLSelectElement>('#complianceWorkerGroupRole')!;
      expect(Array.from(role.options, o => o.textContent!.trim())).toEqual(['Rolle: alle', 'Leder', 'Medarbejder']);

      role.value = role.options[2].value;
      role.dispatchEvent(new Event('change'));
      await settle();
      expect(q('#complianceWorkerGroupAdd-51')).not.toBeNull();
      expect(q('#complianceWorkerGroupAdd-52')).toBeNull();
      expect(q('#complianceWorkerGroupAdd-53')).not.toBeNull();

      await click('#complianceWorkerGroup-7');
      expect(q<HTMLSelectElement>('#complianceWorkerGroupRole')!.selectedIndex).toBe(0);
      expect(q('#complianceWorkerGroupAdd-52')).not.toBeNull();
    });

    it('the locked Miljøteam shows its Ansvarsområde as text, without a field or Gem', async () => {
      service.list.mockReturnValue(of({success: true, message: '', model: {groups: structuredClone([
        {...MILJOETEAM, description: 'Lovpligtige opgaver'}, FODER, KONTOR])}}));
      await render();

      expect(text('#complianceWorkerGroupDescriptionText')).toBe('Lovpligtige opgaver');
      expect(q('#complianceWorkerGroupDescription')).toBeNull();
      expect(q('#complianceWorkerGroupSave')).toBeNull();
      expect(text('#complianceWorkerGroup-1')).toContain('Lovpligtige opgaver');
    });
  });
});
