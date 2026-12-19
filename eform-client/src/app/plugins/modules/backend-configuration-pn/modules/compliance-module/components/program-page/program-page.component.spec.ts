import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {Router} from '@angular/router';
import {MatDialog} from '@angular/material/dialog';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  ControlAppliesTo,
  ControlRepeatType,
  ControlSetListItemModel,
  ControlSetModel,
} from '../../models/compliance-control-sets.models';
import {ControlTemplateType} from '../../models/compliance-templates.models';
import {ComplianceControlSetsService} from '../../services/compliance-control-sets.service';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';
import {ComplianceRolloutDialogComponent} from '../rollout-dialog/rollout-dialog.component';
import {ComplianceProgramPageComponent} from './program-page.component';

const SETS: ControlSetListItemModel[] = [
  {id: 1, name: 'Miljøtilsyn', isLocked: true, templateCount: 16, updatedSinceLastRun: false},
  {id: 2, name: 'Egne', isLocked: false, templateCount: 2, updatedSinceLastRun: true},
];

function setModel(id: number): ControlSetModel {
  const locked = id === 1;
  return {
    id, name: locked ? 'Miljøtilsyn' : 'Egne', description: null, isLocked: locked,
    templates: [
      {controlTemplateId: 10, templateName: 'Vandsystem', sortOrder: 0, appliesTo: ControlAppliesTo.Property,
        fallbackRepeatType: null, fallbackRepeatEvery: null, rhythmText: 'Hver måned (Vandmåler aflæst)', fieldCount: 3},
      {controlTemplateId: 11, templateName: 'Gyllebeholder', sortOrder: 1, appliesTo: ControlAppliesTo.EachOutdoor,
        fallbackRepeatType: null, fallbackRepeatEvery: null, rhythmText: 'Hver 3. måned', fieldCount: 5},
      {controlTemplateId: 12, templateName: 'Brandslukker', sortOrder: 2, appliesTo: ControlAppliesTo.EachStable,
        fallbackRepeatType: ControlRepeatType.Month, fallbackRepeatEvery: 1, rhythmText: 'Hver måned', fieldCount: 2},
    ],
  };
}

describe('ComplianceProgramPageComponent', () => {
  let fixture: ComponentFixture<ComplianceProgramPageComponent>;
  let sets: Record<string, ReturnType<typeof vi.fn>>;
  let templates: Record<string, ReturnType<typeof vi.fn>>;
  let dialog: {open: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    sets = {
      getSets: vi.fn(() => of({success: true, message: '', model: structuredClone(SETS)})),
      getSet: vi.fn((id: number) => of({success: true, message: '', model: setModel(id)})),
      createSet: vi.fn(() => of({success: true, message: '', model: 3})),
      copySet: vi.fn(() => of({success: true, message: '', model: 4})),
      deleteSet: vi.fn(() => of({success: true, message: ''})),
      replaceTemplates: vi.fn(() => of({success: true, message: ''})),
    };
    templates = {
      getTemplates: vi.fn(() => of({success: true, message: '', model: [
        {id: 20, type: ControlTemplateType.ScheduledControl, name: 'Fodersystem', firstFieldLabels: [], folderId: null,
          folderName: null, fieldCount: 6, isLocked: false},
      ]})),
    };
    dialog = {open: vi.fn(() => ({afterClosed: () => of(null)}))};
    TestBed.configureTestingModule({
      imports: [ComplianceProgramPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceControlSetsService, useValue: sets},
        {provide: ComplianceTemplatesService, useValue: templates},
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
    vi.restoreAllMocks();
  });

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceProgramPageComponent);
    await refresh();
  }

  async function refresh(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string): string => q(selector)!.textContent!.trim().replace(/\s+/g, ' ');

  async function click(selector: string): Promise<void> {
    q<HTMLButtonElement>(selector)!.click();
    await refresh();
  }

  it('lists sets with a lock on locked ones and hides edit actions for them, offering "Kopiér til egen"', async () => {
    await render();

    expect(text('#complianceProgramTitle')).toBe('Program');
    expect(text('#complianceNewSetBtn')).toBe('+ Nyt sæt');
    expect(text('#complianceModuleTab-program')).toBe('Program');
    const rows = Array.from(fixture.nativeElement.querySelectorAll('[data-set-id]')) as HTMLElement[];
    expect(rows.map(r => r.querySelector('.archive-folder-row__name')!.textContent!.trim()))
      .toEqual(['Miljøtilsyn', 'Egne']);
    expect(rows[0].querySelector('.archive-lock')).not.toBeNull();
    expect(rows.map(r => r.querySelector('.archive-folder-row__count')!.textContent!.trim())).toEqual(['16', '2']);

    // The locked set is selected first: read-only, with "Kopiér til egen".
    expect(sets.getSet).toHaveBeenCalledWith(1);
    expect(q('#complianceSetLocked')).not.toBeNull();
    expect(q('#complianceSetAppliesTo-0')).toBeNull();
    expect(q('#complianceSetRemove-0')).toBeNull();
    expect(q('#complianceSetAddBar')).toBeNull();
    expect(q('#complianceSetDeleteBtn')).toBeNull();
    expect(text('#complianceSetRow-1')).toContain('Hver udendørs');
    expect(text('#complianceSetCopyBtn')).toBe('Kopiér til egen');
    await click('#complianceSetCopyBtn');
    expect(sets.copySet).toHaveBeenCalledWith(1);
    expect(sets.replaceTemplates).not.toHaveBeenCalled();

    // An own set has the edit actions.
    await click('#complianceSet-2');
    expect(q('#complianceSetLocked')).toBeNull();
    expect(q('#complianceSetAppliesTo-0')).not.toBeNull();
    expect(q('#complianceSetRemove-0')).not.toBeNull();
    expect(q('#complianceSetAddBar')).not.toBeNull();
  });

  it('shows rhythm text with the driving field, e.g. "Hver måned (Vandmåler aflæst)"', async () => {
    await render();

    expect(text('#complianceSetRhythm-0')).toBe('Hver måned (Vandmåler aflæst)');
    expect(text('#complianceSetRow-0')).toContain('Vandsystem');
    expect(text('#complianceSetRow-0')).toContain('Ejendommen');
    expect(text('#complianceSetRow-0')).toContain('3');
  });

  it('asks for a fallback rhythm, default "Hver måned", when every field is "Altid"', async () => {
    await render();
    await click('#complianceSet-2');

    expect(q('#complianceSetFallback-0')).toBeNull();
    const fallback = q<HTMLSelectElement>('#complianceSetFallback-2')!;
    expect(text('label[for="complianceSetFallback-2"]')).toBe('Reserverytme');
    expect(fallback.options[fallback.selectedIndex].textContent!.trim()).toBe('Hver måned');

    fallback.value = fallback.options[0].value;
    fallback.dispatchEvent(new Event('change'));
    await refresh();
    const sent = sets.replaceTemplates.mock.calls[0];
    expect(sent[0]).toBe(2);
    expect(sent[1].map((r: any) => [r.controlTemplateId, r.appliesTo, r.fallbackRepeatType, r.fallbackRepeatEvery]))
      .toEqual([[10, 0, null, null], [11, 3, null, null], [12, 1, ControlRepeatType.Week, 1]]);
  });

  it('shows "Sættet er opdateret, kør udrulningen igen" when updatedSinceLastRun', async () => {
    await render();
    expect(q('#complianceSetUpdated')).toBeNull();

    await click('#complianceSet-2');
    expect(text('#complianceSetUpdated')).toBe('Sættet er opdateret, kør udrulningen igen');
  });

  it('adds, moves and removes templates by sending the whole list in order', async () => {
    await render();
    await click('#complianceSet-2');

    await click('#complianceSetDown-0');
    expect(sets.replaceTemplates.mock.calls[0][1].map((r: any) => [r.controlTemplateId, r.sortOrder]))
      .toEqual([[11, 0], [10, 1], [12, 2]]);

    await click('#complianceSetRemove-1');
    expect(sets.replaceTemplates.mock.calls[1][1].map((r: any) => r.controlTemplateId)).toEqual([10, 12]);

    const add = q<HTMLSelectElement>('#complianceSetAddTemplate')!;
    add.value = add.options[1].value;
    add.dispatchEvent(new Event('change'));
    await refresh();
    await click('#complianceSetAddBtn');
    expect(sets.replaceTemplates.mock.calls[2][1].map((r: any) => [r.controlTemplateId, r.appliesTo]))
      .toEqual([[10, 0], [11, 3], [12, 1], [20, 0]]);
  });

  it('creates a set and opens the rollout dialog for the selected set', async () => {
    await render();

    await click('#complianceNewSetBtn');
    const name = q<HTMLInputElement>('#complianceNewSetName')!;
    name.value = 'Stald 2';
    name.dispatchEvent(new Event('input'));
    await refresh();
    await click('#complianceNewSetSaveBtn');
    expect(sets.createSet).toHaveBeenCalledWith({name: 'Stald 2', description: null});

    await click('#complianceSet-1');
    expect(text('#complianceSetRolloutBtn')).toBe('Udrul til ejendomme ▸');
    await click('#complianceSetRolloutBtn');
    expect(dialog.open).toHaveBeenCalledWith(ComplianceRolloutDialogComponent,
      expect.objectContaining({data: {setId: 1, setName: 'Miljøtilsyn'}, injector: expect.anything()}));
  });
});
