import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {MiljoetilsynSetupModel} from '../../models/compliance-miljoetilsyn.models';
import {ComplianceMiljoetilsynService} from '../../services/compliance-miljoetilsyn.service';
import {MILJOETILSYN_URL} from '../miljoetilsyn-page/miljoetilsyn-page.component';
import {MILJOETILSYN_SECTIONS_URL} from '../miljoetilsyn-steps/miljoetilsyn-steps.component';
import {ComplianceMiljoetilsynSetupPageComponent} from './miljoetilsyn-setup-page.component';

const SETUP: MiljoetilsynSetupModel = {
  groups: [
    {name: 'Kontrolplan', elements: [{setTemplateId: 11, name: 'Vandsystem'}, {setTemplateId: 12, name: 'Foderanlæg'}]},
    {name: 'Miljøteknologi', elements: [{setTemplateId: 21, name: 'Gyllekøling'}]},
  ],
  properties: [{
    propertyId: 5,
    name: 'Lerhøjgaard I/S',
    elementIds: [12],
    tanks: [
      {id: 70, name: 'Gyllebeholder 1', isOpen: true, hasAlarm: false, closedAt: null, closedReason: null, hasHadControl: true},
      {id: 71, name: 'Gyllebeholder 2', isOpen: false, hasAlarm: true, closedAt: '2027-01-03T10:00:00Z', closedReason: 'Revet ned', hasHadControl: false},
    ],
    oldTanks: [{name: 'Beholder A', isOpen: true, hasAlarm: true}],
  }],
};

describe('ComplianceMiljoetilsynSetupPageComponent', () => {
  let fixture: ComponentFixture<ComplianceMiljoetilsynSetupPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let router: {navigate: ReturnType<typeof vi.fn>};
  let dialog: {open: ReturnType<typeof vi.fn>};
  let propertyIds: string | null;

  const ok = (model?: unknown) => of({success: true, message: '', model});

  beforeEach(() => {
    propertyIds = '5';
    service = {
      setup: vi.fn(() => ok(structuredClone(SETUP))),
      save: vi.fn(() => ok()),
      createTank: vi.fn(() => ok(72)),
      closeTank: vi.fn(() => ok()),
      reopenTank: vi.fn(() => ok()),
    };
    router = {navigate: vi.fn()};
    dialog = {open: vi.fn(() => ({afterClosed: () => of({reason: 'Revet ned'})}))};
    TestBed.configureTestingModule({
      imports: [ComplianceMiljoetilsynSetupPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceMiljoetilsynService, useValue: service},
        {provide: Router, useValue: router},
        {provide: MatDialog, useValue: dialog},
        {provide: ActivatedRoute, useValue: {snapshot: {get queryParamMap() { return convertToParamMap(propertyIds ? {propertyIds} : {}); }}}},
      ],
    });
    TestBed.overrideProvider(MatDialog, {useValue: dialog});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceMiljoetilsynSetupPageComponent);
    await settle();
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const all = (selector: string): HTMLElement[] => Array.from(fixture.nativeElement.querySelectorAll(selector));
  const text = (el: Element | null) => el?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  it('shows the steps, the groups with the ticks, the open, closed and old tanks', async () => {
    await render();

    expect(service.setup).toHaveBeenCalledWith([5]);
    expect(text(q('#complianceMiljoetilsynSetupTitle'))).toBe('Miljøtilsyn · Lerhøjgaard I/S');
    expect(q<HTMLButtonElement>('#complianceMiljoetilsynStep2')!.disabled).toBe(true);
    // One matrix: the group headers span their elements, the elements are the columns of one row per property.
    expect(all('#complianceMiljoetilsynSetupMatrix th.complianceMiljoetilsynGroup').map(text)).toEqual(['Kontrolplan', 'Miljøteknologi']);
    expect(all('#complianceMiljoetilsynSetupMatrix th.complianceMiljoetilsynGroup').map(x => x.getAttribute('colspan'))).toEqual(['2', '1']);
    expect(all('#complianceMiljoetilsynSetupMatrix th.compliance-mt-vert').map(text)).toEqual(['Vandsystem', 'Foderanlæg', 'Gyllekøling']);
    expect(all('.complianceMiljoetilsynProperty')).toHaveLength(1);
    expect(all('.complianceMiljoetilsynElement').map(x => (x as HTMLInputElement).checked)).toEqual([false, true, false]);
    expect(all('.complianceMiljoetilsynElement').map(x => x.getAttribute('aria-label'))).toEqual(['Vandsystem', 'Foderanlæg', 'Gyllekøling']);
    const rowBox = q<HTMLInputElement>('#complianceMiljoetilsynRowAll-5')!;
    expect(rowBox.checked).toBe(false);
    expect(rowBox.indeterminate).toBe(true);

    const open = q('.complianceMiljoetilsynTank[data-tank-id="70"]')!;
    expect((open.querySelector('.complianceMiljoetilsynTankType') as HTMLSelectElement).disabled).toBe(true);
    expect((open.querySelector('.complianceMiljoetilsynTankType') as HTMLSelectElement).selectedOptions[0].textContent!.trim()).toBe('Åben');
    expect(text(q('.complianceMiljoetilsynClosedTank'))).toContain('Nedlagt 3.1.2027 · Revet ned');
    expect(all('.complianceMiljoetilsynOldTank > *').map(text)).toEqual(['Beholder A', 'Åben', 'notifications_active', 'Kører i den gamle opsætning']);
    expect(q('.complianceMiljoetilsynOldTank input')).toBeNull();
    expect(text(q('#complianceMiljoetilsynSetupNextLabel'))).toBe('Næste');
    expect(q('#complianceMiljoetilsynTopBar #complianceMiljoetilsynSetupSave')).not.toBeNull();
    expect(text(q('#complianceMiljoetilsynStep1'))).toBe('1 Kontrolplan, miljøteknologi og beholdere');
  });

  it('the row box ticks every element of the row, or clears them', async () => {
    await render();
    q<HTMLInputElement>('#complianceMiljoetilsynRowAll-5')!.click();
    await settle();
    expect(all('.complianceMiljoetilsynElement').map(x => (x as HTMLInputElement).checked)).toEqual([true, true, true]);
    expect(q<HTMLInputElement>('#complianceMiljoetilsynRowAll-5')!.checked).toBe(true);
    expect(q<HTMLInputElement>('#complianceMiljoetilsynRowAll-5')!.indeterminate).toBe(false);

    q<HTMLInputElement>('#complianceMiljoetilsynRowAll-5')!.click();
    await settle();
    expect(all('.complianceMiljoetilsynElement').map(x => (x as HTMLInputElement).checked)).toEqual([false, false, false]);
  });

  it('the row box never newly ticks the retired Fodersystem, but clears it where it is ticked', async () => {
    const model = structuredClone(SETUP);
    model.groups[0].elements.push({setTemplateId: 13, name: 'Fodersystem', retired: true});
    const second = {...structuredClone(SETUP.properties[0]), propertyId: 6, name: 'Bedriften I/S', elementIds: [13], tanks: [], oldTanks: []};
    model.properties.push(second);
    service.setup.mockReturnValue(ok(model));
    propertyIds = '5,6';
    await render();

    all('.complianceMiljoetilsynProperty').forEach(row => (row.querySelector('.complianceMiljoetilsynRowAll') as HTMLInputElement).click());
    await settle();
    const ticks = (id: number) => all(`.complianceMiljoetilsynProperty[data-property-id="${id}"] .complianceMiljoetilsynElement`)
      .map(x => (x as HTMLInputElement).checked);
    // Columns: Vandsystem, Foderanlæg, Fodersystem (retired), Gyllekøling.
    expect(ticks(5)).toEqual([true, true, false, true]);
    expect(ticks(6)).toEqual([true, true, true, true]);

    all('.complianceMiljoetilsynProperty').forEach(row => (row.querySelector('.complianceMiljoetilsynRowAll') as HTMLInputElement).click());
    await settle();
    expect(ticks(6)).toEqual([false, false, false, false]);
  });

  it('"Næste: Staldafsnit" sends the ticks in set order and the open tanks, then opens step 2', async () => {
    await render();
    (all('.complianceMiljoetilsynElement')[0] as HTMLInputElement).click();
    const name = q<HTMLInputElement>('.complianceMiljoetilsynTankName')!;
    name.value = ' Beholder Nord ';
    name.dispatchEvent(new Event('input'));
    await settle();
    q<HTMLButtonElement>('#complianceMiljoetilsynSetupSave')!.click();

    expect(service.save).toHaveBeenCalledWith({properties: [{
      propertyId: 5, elementIds: [11, 12], tanks: [{id: 70, name: 'Beholder Nord', isOpen: true, hasAlarm: false}],
    }]});
    expect(router.navigate).toHaveBeenCalledWith([MILJOETILSYN_SECTIONS_URL], {queryParams: {propertyIds: '5'}});
  });

  it('adds a tank with the next free name at once', async () => {
    await render();
    q<HTMLAnchorElement>('#complianceMiljoetilsynAddTank-5')!.click();
    await settle();

    expect(service.createTank).toHaveBeenCalledWith(5, {name: 'Gyllebeholder 3', isOpen: true, hasAlarm: false});
    expect(all('.complianceMiljoetilsynTankName').map(x => (x as HTMLInputElement).value))
      .toEqual(['Gyllebeholder 1', 'Gyllebeholder 3']);
  });

  it('"Nedlæg" closes with the reason from the dialog; "Genopret" reopens', async () => {
    await render();
    q<HTMLButtonElement>('.complianceMiljoetilsynTankCloseBtn')!.click();
    await settle();

    expect(dialog.open).toHaveBeenCalledWith(expect.anything(), expect.objectContaining({data: {name: 'Gyllebeholder 1'}}));
    expect(service.closeTank).toHaveBeenCalledWith(70, 'Revet ned');
    expect(all('.complianceMiljoetilsynTank')).toHaveLength(0);
    expect(all('.complianceMiljoetilsynClosedTank')).toHaveLength(2);

    q<HTMLButtonElement>('.complianceMiljoetilsynClosedTank[data-tank-id="71"] .complianceMiljoetilsynTankReopenBtn')!.click();
    await settle();
    expect(service.reopenTank).toHaveBeenCalledWith(71);
    expect(all('.complianceMiljoetilsynTank').map(x => x.getAttribute('data-tank-id'))).toEqual(['71']);
  });

  it('does nothing when the dialog is cancelled', async () => {
    dialog.open.mockReturnValue({afterClosed: () => of(undefined)});
    await render();
    q<HTMLButtonElement>('.complianceMiljoetilsynTankCloseBtn')!.click();
    await settle();

    expect(service.closeTank).not.toHaveBeenCalled();
  });

  it('names the number of properties and keeps the page on a refused save', async () => {
    const two = structuredClone(SETUP);
    two.properties.push({...structuredClone(SETUP.properties[0]), propertyId: 6, name: 'Bedriften I/S', tanks: [], oldTanks: []});
    service.setup.mockReturnValue(ok(two));
    service.save.mockReturnValue(of({success: false, message: 'Elementet hører ikke til Miljøtilsyn.'}));
    propertyIds = '5,6';
    await render();

    expect(text(q('#complianceMiljoetilsynSetupTitle'))).toBe('Miljøtilsyn · 2 ejendomme');
    expect(all('.complianceMiljoetilsynPropertyName').map(text)).toEqual(['Lerhøjgaard I/S', 'Bedriften I/S']);
    q<HTMLButtonElement>('#complianceMiljoetilsynSetupSave')!.click();
    await settle();
    expect(text(q('#complianceMiljoetilsynSetupError'))).toBe('Elementet hører ikke til Miljøtilsyn.');
    expect(router.navigate).not.toHaveBeenCalled();
  });

  it('goes back to the list without properties', async () => {
    propertyIds = null;
    await render();

    expect(service.setup).not.toHaveBeenCalled();
    expect(router.navigate).toHaveBeenCalledWith([MILJOETILSYN_URL]);
  });
});
