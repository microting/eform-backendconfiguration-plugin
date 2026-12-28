import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {Router} from '@angular/router';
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
import {COMPLIANCE_TEMPLATES_DRAG_TYPE} from '../folder-tree/folder-tree.component';
import {ComplianceTemplatesPageComponent} from './templates-page.component';

const FOLDERS: ComplianceFolderModel[] = [
  {id: 1, name: 'Miljøtilsyn', parentId: null, sortOrder: 1, isLocked: true, templateCount: 1, children: [
    {id: 2, name: 'Kontrolplan', parentId: 1, sortOrder: 1, isLocked: true, templateCount: 1, children: []},
  ]},
  {id: 5, name: 'Egne', parentId: null, sortOrder: 2, isLocked: false, templateCount: 1, children: [
    {id: 6, name: 'Stalde', parentId: 5, sortOrder: 4, isLocked: false, templateCount: 0, children: []},
  ]},
  {id: 8, name: 'Andre', parentId: null, sortOrder: 7, isLocked: false, templateCount: 0, children: []},
];

const row = (id: number, name: string, extra: Partial<ComplianceTemplateListItemModel> = {}): ComplianceTemplateListItemModel => ({
  id, type: ControlTemplateType.ScheduledControl, name, firstFieldLabels: [], folderId: null, folderName: null,
  fieldCount: 1, isLocked: false, propertyCount: 0, ownPointsPropertyCount: 0, ...extra,
});

const ROWS: ComplianceTemplateListItemModel[] = [
  row(21, 'Ugetjek stald', {folderId: 5, folderName: 'Egne'}),
  row(22, 'Vandsystem', {folderId: 2, folderName: 'Kontrolplan', isLocked: true}),
  row(23, 'Dagbog', {type: ControlTemplateType.Logbook}),
];

/** P4 on Tjeklister: type icons, the count, "Oversæt N skabeloner", and dragging rows and folders. */
describe('ComplianceTemplatesPageComponent, P4', () => {
  let fixture: ComponentFixture<ComplianceTemplatesPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let status: {templateCount: number; available: boolean};

  beforeEach(() => {
    status = {templateCount: 3, available: true};
    service = {
      getTranslationStatus: vi.fn(() => of({success: true, message: '', model: {...status}})),
      translateAll: vi.fn(() => of({success: true, message: '',
        model: {templates: 3, translated: 12, untranslated: 0, stopped: false, remaining: 0}})),
      getFolders: vi.fn(() => of({success: true, message: '', model: structuredClone(FOLDERS)})),
      getTemplates: vi.fn(() => of({success: true, message: '', model: structuredClone(ROWS)})),
      moveTemplates: vi.fn(() => of({success: true, message: ''})),
      updateFolder: vi.fn(() => of({success: true, message: ''})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceTemplatesPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceTemplatesService, useValue: service},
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
    fixture = TestBed.createComponent(ComplianceTemplatesPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string): string => q(selector)!.textContent!.trim().replace(/\s+/g, ' ');

  it('gives every type chip and every row its icon, and counts the shown checklists', async () => {
    await render();

    const chips = Array.from(fixture.nativeElement.querySelectorAll('#complianceTypeChips .chip')) as HTMLElement[];
    expect(chips.map(c => c.querySelector('mat-icon')?.textContent!.trim() ?? null))
      .toEqual([null, 'event_repeat', 'edit_note', 'view_kanban']);
    expect(text('#complianceTemplateType-0')).toBe('event_repeat Planlagt kontrol');
    expect(text('#complianceTemplateType-2')).toBe('edit_note Logbog');
    expect(text('#complianceTemplateCount')).toBe('3 tjeklister');
    expect(q<HTMLInputElement>('#complianceTemplateSearch')!.placeholder).toBe('Søg tjekliste eller punkt');
  });

  it('offers "Oversæt N skabeloner" and translates them all', async () => {
    await render();
    expect(text('#complianceTranslateAllBtn')).toBe('translate Oversæt 3 skabeloner');

    q<HTMLButtonElement>('#complianceTranslateAllBtn')!.click();
    detectChanges(fixture);

    expect(service.translateAll).toHaveBeenCalledTimes(1);
    expect(q('#complianceTranslateAllBtn')).toBeNull();
    expect(text('#complianceTranslateResult')).toBe('3 skabeloner oversat.');
    expect(q('#complianceTranslateResult')!.classList).toContain('alert--success');
  });

  it('says one template in the singular, and reports texts left untranslated', async () => {
    status = {templateCount: 1, available: true};
    service.translateAll.mockReturnValue(of({success: true, message: '',
      model: {templates: 1, translated: 2, untranslated: 3, stopped: false, remaining: 1}}));
    await render();
    expect(text('#complianceTranslateAllBtn')).toBe('translate Oversæt 1 skabelon');

    q<HTMLButtonElement>('#complianceTranslateAllBtn')!.click();
    detectChanges(fixture);

    expect(text('#complianceTranslateAllBtn')).toBe('translate Oversæt 1 skabelon');
    expect(service.translateAll, 'the count did not drop: no second call').toHaveBeenCalledTimes(1);
    expect(text('#complianceTranslateResult'))
      .toBe('1 skabelon oversat. 3 tekster kunne ikke oversættes og beholder den danske tekst; ret dem i skabelonen.');
    expect(q('#complianceTranslateResult')!.classList).toContain('alert--warning');
  });

  it('calls again while the count drops, and stops when the translator stops', async () => {
    status = {templateCount: 25, available: true};
    service.translateAll
      .mockReturnValueOnce(of({success: true, message: '',
        model: {templates: 10, translated: 40, untranslated: 0, stopped: false, remaining: 15}}))
      .mockReturnValueOnce(of({success: true, message: '',
        model: {templates: 4, translated: 9, untranslated: 2, stopped: true, remaining: 11}}));
    await render();

    q<HTMLButtonElement>('#complianceTranslateAllBtn')!.click();
    detectChanges(fixture);

    expect(service.translateAll).toHaveBeenCalledTimes(2);
    expect(text('#complianceTranslateAllBtn')).toBe('translate Oversæt 11 skabeloner');
    expect(text('#complianceTranslateResult'))
      .toBe('14 skabeloner oversat. Oversætteren holdt op med at svare; tekster uden oversættelse beholder den danske tekst.');
    expect(q('#complianceTranslateResult')!.classList).toContain('alert--warning');
  });

  it('offers no button when nothing misses a translation or the host can not translate', async () => {
    for (const s of [{templateCount: 0, available: true}, {templateCount: 4, available: false}]) {
      status = s;
      await render();
      expect(q('#complianceTranslateAllBtn')).toBeNull();
      fixture.destroy();
    }
  });

  it('drags a tenant row with the other ticked rows, and moves what the tree drops', async () => {
    await render();
    const rows = Array.from(fixture.nativeElement.querySelectorAll('#complianceTemplatesTable tbody tr')) as HTMLElement[];
    expect(rows.map(r => r.getAttribute('draggable'))).toEqual(['true', null, 'true']);

    const data: Record<string, string> = {};
    const drag = {dataTransfer: {setData: (t: string, v: string) => data[t] = v, effectAllowed: 'all'}} as unknown as DragEvent;
    const page = fixture.componentInstance;
    page.onTemplateDragStart(drag, ROWS[0]);
    expect(data[COMPLIANCE_TEMPLATES_DRAG_TYPE]).toBe('21');

    page.toggleRow(ROWS[0], true);
    page.toggleRow(ROWS[2], true);
    page.onTemplateDragStart(drag, ROWS[2]);
    expect(data[COMPLIANCE_TEMPLATES_DRAG_TYPE]).toBe('21,23');

    page.moveTemplates([21, 23], 8);
    expect(service.moveTemplates).toHaveBeenCalledWith({templateIds: [21, 23], folderId: 8});
  });

  it('moves a dropped folder last among its new siblings', async () => {
    await render();
    const page = fixture.componentInstance;

    page.onMoveFolder({id: 8, parentId: 5});
    page.onMoveFolder({id: 6, parentId: null});

    expect(service.updateFolder.mock.calls).toEqual([
      [8, {name: 'Andre', parentId: 5, sortOrder: 5}],
      [6, {name: 'Stalde', parentId: null, sortOrder: 8}],
    ]);
  });
});
