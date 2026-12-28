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
  ComplianceFolderModel,
  ComplianceTemplateListItemModel,
  ControlTemplateType,
} from '../../models/compliance-templates.models';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';
import {ComplianceTemplateUsageDialogComponent} from '../template-usage-dialog/template-usage-dialog.component';
import {ComplianceTemplatesPageComponent, usageChip} from './templates-page.component';

const FOLDERS: ComplianceFolderModel[] = [
  {id: 1, name: 'Miljøtilsyn', parentId: null, sortOrder: 1, isLocked: true, templateCount: 1, children: []},
  {id: 5, name: 'Egne', parentId: null, sortOrder: 2, isLocked: false, templateCount: 1, children: [
    {id: 6, name: 'Stalde', parentId: 5, sortOrder: 1, isLocked: false, templateCount: 0, children: []},
  ]},
];

const row = (id: number, name: string, extra: Partial<ComplianceTemplateListItemModel> = {}): ComplianceTemplateListItemModel => ({
  id, type: ControlTemplateType.ScheduledControl, name, firstFieldLabels: [], folderId: null, folderName: null,
  fieldCount: 1, isLocked: false, propertyCount: 0, ownPointsPropertyCount: 0, ...extra,
});

const ROWS: ComplianceTemplateListItemModel[] = [
  row(21, 'Ugetjek stald', {folderId: 5, folderName: 'Egne', propertyCount: 3, ownPointsPropertyCount: 1}),
  row(22, 'Vandsystem', {folderId: 1, folderName: 'Miljøtilsyn', isLocked: true, propertyCount: 1}),
  row(23, 'Løs tjekliste'),
  row(24, 'Forældreløs', {folderId: 99, folderName: null}),
];

/** Roadmap S2 on "Skabeloner": "Uden mappe", move many, "Bruges på N ejendomme", delete an empty folder tree. */
describe('ComplianceTemplatesPageComponent, S2', () => {
  let fixture: ComponentFixture<ComplianceTemplatesPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let dialog: {open: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    service = {
      getTranslationStatus: vi.fn(() => of({success: true, message: '', model: {templateCount: 0, available: true}})),
      getFolders: vi.fn(() => of({success: true, message: '', model: structuredClone(FOLDERS)})),
      getTemplates: vi.fn(() => of({success: true, message: '', model: structuredClone(ROWS)})),
      moveTemplates: vi.fn(() => of({success: true, message: ''})),
      deleteFolderTree: vi.fn(() => of({success: true, message: ''})),
    };
    dialog = {open: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceTemplatesPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceTemplatesService, useValue: service},
        {provide: Router, useValue: {navigate: vi.fn()}},
      ],
    });
    TestBed.overrideProvider(MatDialog, {useValue: dialog});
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
    fixture = TestBed.createComponent(ComplianceTemplatesPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const lastRequest = () => service.getTemplates.mock.calls.at(-1)![0];

  function click(selector: string): void {
    q<HTMLElement>(selector)!.click();
    detectChanges(fixture);
  }

  function tick(index: number): void {
    click(`#complianceTemplateSelect-${index} input`);
  }

  it('"Uden mappe" counts the templates without a live folder and asks the server for them', async () => {
    await render();

    expect(q('#complianceFolderNone .archive-folder-row__count')!.textContent!.trim()).toBe('2');
    click('#complianceFolderNone button');
    expect(lastRequest()).toEqual({folderId: null, withoutFolder: true, type: null, search: null});
    expect(q('[data-template-id="23"]')!.textContent).toContain('Uden mappe');
  });

  it('shows "Bruges på N ejendomme · M med egne punkter" and opens the properties behind it', async () => {
    await render();

    expect(q('#complianceTemplateUsage-0')!.textContent!.replace(/\s+/g, ' ').trim())
      .toBe('Bruges på 3 ejendomme · 1 med egne punkter');
    expect(q('#complianceTemplateUsage-1')!.textContent!.trim()).toBe('Bruges på 1 ejendom');
    expect(q('#complianceTemplateUsage-2')).toBeNull();

    click('#complianceTemplateUsage-0');
    expect(dialog.open).toHaveBeenCalledWith(ComplianceTemplateUsageDialogComponent,
      {data: {templateId: 21, name: 'Ugetjek stald'}, minWidth: 420});
  });

  it('usageChip is null on no property and leaves out a zero own-points count', () => {
    expect(usageChip(row(1, 'A'))).toBeNull();
    expect(usageChip(row(1, 'A', {propertyCount: 2}))!.map(p => p.key))
      .toEqual(['Compliance module: Used on {{count}} properties']);
  });

  it('moves the ticked templates into a tenant folder; a locked template cannot be ticked', async () => {
    await render();
    expect(q('#complianceMoveBar')).toBeNull();
    expect(q<HTMLInputElement>('#complianceTemplateSelect-1 input')!.disabled).toBe(true);

    tick(0);
    tick(2);
    expect(q('#complianceSelectedCount')!.textContent!.trim()).toBe('2 valgt');
    const target = q<HTMLSelectElement>('#complianceMoveTarget')!;
    expect(Array.from(target.options).map(o => o.textContent!.trim()))
      .toEqual(['Flyt til mappe …', 'Uden mappe', 'Egne', 'Stalde']);

    const folderLoads = service.getFolders.mock.calls.length;
    target.value = target.options[3].value;
    target.dispatchEvent(new Event('change'));
    detectChanges(fixture);

    expect(service.moveTemplates).toHaveBeenCalledWith({templateIds: [21, 23], folderId: 6});
    expect(service.getFolders.mock.calls.length).toBe(folderLoads + 1);
    expect(q('#complianceMoveBar')).toBeNull();
  });

  it('"Vælg alle" ticks every template that can move, and moves them out of every folder', async () => {
    await render();
    click('#complianceSelectAll input');
    expect(fixture.componentInstance.selected).toEqual(new Set([21, 23, 24]));

    const target = q<HTMLSelectElement>('#complianceMoveTarget')!;
    target.value = target.options[1].value;
    target.dispatchEvent(new Event('change'));
    detectChanges(fixture);
    expect(service.moveTemplates).toHaveBeenCalledWith({templateIds: [21, 23, 24], folderId: null});
  });

  it('deletes a folder tree; when the selected folder was in it, the list goes back to "Alle skabeloner"', async () => {
    await render();
    click('#complianceFolder-6');
    expect(lastRequest()).toMatchObject({folderId: 6});

    fixture.componentInstance.onDeleteFolder(5);
    detectChanges(fixture);

    expect(service.deleteFolderTree).toHaveBeenCalledWith(5);
    expect(fixture.componentInstance.selectedFolderId).toBeNull();
    expect(lastRequest()).toEqual({folderId: null, type: null, search: null});
  });
});
