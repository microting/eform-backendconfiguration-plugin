import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {Router} from '@angular/router';
import {MatDialog} from '@angular/material/dialog';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ControlAppliesTo, ControlSetListItemModel, ControlSetModel} from '../../models/compliance-control-sets.models';
import {ComplianceControlSetsService} from '../../services/compliance-control-sets.service';
import {CompliancePlanningService} from '../../services/compliance-planning.service';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';
import {ComplianceControlEditorDialogComponent} from '../control-editor-dialog/control-editor-dialog.component';
import {ComplianceProgramPageComponent} from './program-page.component';

const MILJOETILSYN: ControlSetListItemModel = {
  id: 1, name: 'Miljøtilsyn', isLocked: true, templateCount: 1, updatedSinceLastRun: false, kind: 'miljoetilsyn',
  rolloutId: null, runCount: 0, lastRunAt: null, propertyCount: 0, taskNames: ['Vandsystem'],
};
const OWN: ControlSetListItemModel = {
  id: 2, name: 'Vandrunde', isLocked: false, templateCount: 6, updatedSinceLastRun: true, kind: 'own',
  rolloutId: 9, runCount: 2, lastRunAt: '2027-01-03T08:00:00Z', propertyCount: 4,
  taskNames: ['Vandsystem', 'Ventilation', 'Siloer', 'Fodersystem'],
};
const NEW_OWN: ControlSetListItemModel = {
  id: 3, name: 'Foderrunde', isLocked: false, templateCount: 1, updatedSinceLastRun: false, kind: 'own',
  rolloutId: null, runCount: 0, lastRunAt: null, propertyCount: 0, taskNames: ['Fodersystem'],
};

const OWN_MODEL: ControlSetModel = {
  id: 2, name: 'Vandrunde', description: null, isLocked: false,
  templates: [{controlTemplateId: 10, templateName: 'Vandsystem', sortOrder: 0, appliesTo: ControlAppliesTo.Property,
    fallbackRepeatType: null, fallbackRepeatEvery: null, rhythmText: '', fieldCount: 3}],
};

describe('ComplianceProgramPageComponent (Kontroller)', () => {
  let fixture: ComponentFixture<ComplianceProgramPageComponent>;
  let sets: Record<string, ReturnType<typeof vi.fn>>;
  let dialog: {open: ReturnType<typeof vi.fn>};
  let closeWith: number | undefined;
  let router: {navigate: ReturnType<typeof vi.fn>};
  let planning: {resetSetup: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    closeWith = undefined;
    sets = {
      getSets: vi.fn(() => of({success: true, message: '', model: structuredClone([MILJOETILSYN, NEW_OWN, OWN])})),
      getSet: vi.fn(() => of({success: true, message: '', model: structuredClone(OWN_MODEL)})),
      copySet: vi.fn(() => of({success: true, message: '', model: 4})),
      deleteSet: vi.fn(() => of({success: true, message: ''})),
    };
    dialog = {open: vi.fn(() => ({afterClosed: () => of(closeWith)}))};
    router = {navigate: vi.fn()};
    planning = {resetSetup: vi.fn(() => of({success: true, message: ''}))};
    TestBed.configureTestingModule({
      imports: [ComplianceProgramPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceControlSetsService, useValue: sets},
        {provide: ComplianceTemplatesService, useValue: {}},
        {provide: MatDialog, useValue: dialog},
        {provide: Router, useValue: router},
        // E5: the Miljøtilsyn version banner reads its own route; hidden here.
        {provide: ApiBaseService, useValue: {get: vi.fn(() => of({success: true, model: {show: false, version: 1, newTemplateNames: []}}))}},
        {provide: CompliancePlanningService, useValue: planning},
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

  it('lists Kontroller, Opretter and Senest gemt with Miljøtilsyn first', async () => {
    await render();

    expect(text('#complianceProgramTitle')).toBe('Egenkontrol');
    expect(text('#complianceModuleTab-program .compliance-module-tab__label')).toBe('Program');
    const heads = Array.from(fixture.nativeElement.querySelectorAll('#complianceControlList thead th'))
      .map(th => (th as HTMLElement).textContent!.trim()).slice(0, 3);
    expect(heads).toEqual(['Kontroller', 'Opretter', 'Senest gemt']);
    const rows = Array.from(fixture.nativeElement.querySelectorAll('#complianceControlList tbody tr[data-set-id]'))
      .map(r => (r as HTMLElement).dataset['setId']);
    expect(rows).toEqual(['1', '3', '2']);
    expect(text('#complianceNewControlBtn')).toContain('Ny kontrol');

    expect(text('#complianceControlRow-1')).toContain('Gemmes i Planlægning som Miljøtilsyn');
    expect(q('#complianceControlName-1 .archive-lock')).not.toBeNull();
    expect(text('#complianceControlCreates-1'))
      .toBe('Kontrolplan, miljøteknologi, gyllebeholdere og staldafsnit med gylleudslusning');
    expect(text('#complianceControlLastSaved-1')).toBe('Ikke kørt endnu');

    expect(text('#complianceControlCreates-2'))
      .toBe('Egen kontrol · 6 opgaver Vandsystem, Ventilation, Siloer, Fodersystem og 2 mere');
    expect(text('#complianceControlLastSaved-2')).toBe('03.01.2027 Kørt 2 gange · 4 ejendomme Ændret siden sidste kørsel');
    expect(text('#complianceControlCreates-3')).toBe('Egen kontrol · 1 opgave Fodersystem');
  });

  it('Miljøtilsyn has Start, a disabled Nulstil kørsel and Kopiér til egen; no Redigér or Slet', async () => {
    await render();

    expect(q('#complianceControlStart-1')).not.toBeNull();
    expect(q<HTMLButtonElement>('#complianceControlReset-1')!.disabled).toBe(true);
    expect(text('#complianceControlCopy-1')).toBe('Kopiér til egen');
    expect(q('#complianceControlEdit-1')).toBeNull();
    expect(q('#complianceControlDelete-1')).toBeNull();
    // Own controls: no copy, but Redigér and Slet.
    expect(q('#complianceControlCopy-2')).toBeNull();
    expect(text('#complianceControlEdit-2')).toContain('Redigér');
    expect(q('#complianceControlDelete-2')).not.toBeNull();

    await click('#complianceControlCopy-1');
    expect(sets.copySet).toHaveBeenCalledWith(1);
    expect(sets.getSets).toHaveBeenCalledTimes(2);
  });

  it('Start opens the run page of the control', async () => {
    await render();

    await click('#complianceControlStart-2');
    expect(router.navigate).toHaveBeenCalledWith(['/plugins/backend-configuration-pn/compliance-module', 'program', 'run', 2]);
  });

  it('Start of Miljøtilsyn opens its property list, not the run page (E3)', async () => {
    await render();

    await click('#complianceControlStart-1');
    expect(router.navigate).toHaveBeenCalledWith(['/plugins/backend-configuration-pn/compliance-module/program/miljoetilsyn']);
    expect(router.navigate).toHaveBeenCalledTimes(1);
  });

  it('Ny kontrol opens the editor empty; Redigér reads the set and opens it; a save reads the list again', async () => {
    await render();

    closeWith = 5;
    await click('#complianceNewControlBtn');
    expect(dialog.open).toHaveBeenCalledWith(ComplianceControlEditorDialogComponent,
      expect.objectContaining({data: {set: null}}));
    expect(sets.getSets).toHaveBeenCalledTimes(2);

    closeWith = undefined;
    await click('#complianceControlEdit-2');
    expect(sets.getSet).toHaveBeenCalledWith(2);
    expect(dialog.open).toHaveBeenLastCalledWith(ComplianceControlEditorDialogComponent,
      expect.objectContaining({data: {set: OWN_MODEL}}));
    expect(sets.getSets).toHaveBeenCalledTimes(2);
  });

  it('Slet asks first and says the setup stays when the control has run', async () => {
    await render();

    await click('#complianceControlDelete-3');
    expect(text('#complianceControlDeleteConfirm')).not.toContain('Planlægning');
    await click('#complianceControlDeleteCancelBtn');
    expect(q('#complianceControlDeleteConfirm')).toBeNull();
    expect(sets.deleteSet).not.toHaveBeenCalled();

    await click('#complianceControlDelete-2');
    expect(text('#complianceControlDeleteConfirm')).toContain('Slet "Vandrunde"?');
    expect(text('#complianceControlDeleteConfirm')).toContain('Dens opsætning i Planlægning bliver stående');
    await click('#complianceControlDeleteConfirmBtn');
    expect(sets.deleteSet).toHaveBeenCalledWith(2);
    expect(sets.getSets).toHaveBeenCalledTimes(2);
  });

  it('Nulstil kørsel asks with Skallen\'s text, Annuller sends nothing, Nulstil resets the setup and reads the list again',
    async () => {
      await render();
      expect(q<HTMLButtonElement>('#complianceControlReset-3')!.disabled, 'not run: nothing to reset').toBe(true);
      expect(q<HTMLButtonElement>('#complianceControlReset-2')!.disabled).toBe(false);

      await click('#complianceControlReset-2');
      expect(text('#complianceControlResetConfirm .confirm-title')).toBe('Nulstil kørsel af "Vandrunde"?');
      expect(text('#complianceControlResetConfirm .confirm-text')).toBe('Opsætningen Vandrunde slettes i Planlægning med '
        + '4 ejendomme, opgaver, startdatoer, tildelinger og driftslederens tilpasninger af tjeklisterne. Opgaver, der '
        + 'ikke er startet, slettes; opgaver, der kører eller er sat på pause, lukkes, og deres udførte runder og '
        + 'rapporter bevares.');
      expect(text('#complianceControlResetConfirm .helper-text')).toBe('Kontrollen og dens valg af opgaver bliver '
        + 'stående. Skabelonerne i Compliance › Skabeloner ændres ikke. Næste kørsel starter forfra som kørsel 1.');
      await click('#complianceControlResetCancelBtn');
      expect(q('#complianceControlResetConfirm')).toBeNull();
      expect(planning.resetSetup).not.toHaveBeenCalled();

      await click('#complianceControlReset-2');
      await click('#complianceControlResetConfirmBtn');
      expect(planning.resetSetup).toHaveBeenCalledWith(9);
      expect(q('#complianceControlResetConfirm')).toBeNull();
      expect(text('#complianceProgramNotice')).toBe('Kørslen af "Vandrunde" er nulstillet.');
      expect(sets.getSets).toHaveBeenCalledTimes(2);
    });

  it('Slet and Nulstil kørsel never ask at the same time', async () => {
    await render();

    await click('#complianceControlReset-2');
    await click('#complianceControlDelete-2');
    expect(q('#complianceControlResetConfirm')).toBeNull();
    expect(q('#complianceControlDeleteConfirm')).not.toBeNull();
    await click('#complianceControlReset-2');
    expect(q('#complianceControlDeleteConfirm')).toBeNull();
    expect(q('#complianceControlResetConfirm')).not.toBeNull();
  });

  it('shows the server\'s reason when Nulstil kørsel is refused', async () => {
    planning.resetSetup.mockReturnValue(of({success: false, message: 'Opsætningen er ikke slettet'}));
    await render();

    await click('#complianceControlReset-2');
    await click('#complianceControlResetConfirmBtn');
    expect(text('#complianceProgramError')).toContain('Opsætningen er ikke slettet');
    expect(q('#complianceProgramNotice')).toBeNull();
  });
});
