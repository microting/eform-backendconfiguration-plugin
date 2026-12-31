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
import {COMPLIANCE_TEMPLATES_URL, ComplianceTemplatesPageComponent, SEARCH_DEBOUNCE_MS} from './templates-page.component';

const FOLDERS: ComplianceFolderModel[] = [
  {id: 1, name: 'Miljøtilsyn', parentId: null, sortOrder: 1, isLocked: true, templateCount: 2, children: [
    {id: 2, name: 'Kontrolplan', parentId: 1, sortOrder: 1, isLocked: true, templateCount: 2, children: []},
  ]},
  {id: 5, name: 'Egne', parentId: null, sortOrder: 2, isLocked: false, templateCount: 1, children: []},
];

const ROWS: ComplianceTemplateListItemModel[] = [
  {id: 21, type: ControlTemplateType.ScheduledControl, name: 'Ugetjek stald', firstFieldLabels: ['Foder', 'Vand'],
    folderId: 5, folderName: 'Egne', fieldCount: 5, isLocked: false},
  {id: 22, type: ControlTemplateType.ScheduledControl, name: 'Vandsystem', firstFieldLabels: ['Drikkenipler virker'],
    folderId: 2, folderName: 'Kontrolplan', fieldCount: 1, isLocked: true},
];

describe('ComplianceTemplatesPageComponent', () => {
  let fixture: ComponentFixture<ComplianceTemplatesPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let router: {navigate: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    service = {
      getTranslationStatus: vi.fn(() => of({success: true, message: '', model: {templateCount: 0, available: true}})),
      getFolders: vi.fn(() => of({success: true, message: '', model: structuredClone(FOLDERS)})),
      getTemplates: vi.fn(() => of({success: true, message: '', model: structuredClone(ROWS)})),
      createFolder: vi.fn(() => of({success: true, message: '', model: 6})),
      createTemplate: vi.fn(() => of({success: true, message: '', model: 30})),
      copyTemplate: vi.fn(() => of({success: true, message: '', model: 31})),
      deleteTemplate: vi.fn(() => of({success: true, message: ''})),
    };
    router = {navigate: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceTemplatesPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceTemplatesService, useValue: service},
        {provide: Router, useValue: router},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    // jsdom can not host the tooltip overlay.
    vi.spyOn(MatTooltip.prototype, 'show').mockImplementation(() => undefined);
  });

  afterEach(() => {
    fixture?.destroy();
    vi.useRealTimers();
    vi.restoreAllMocks();
    document.querySelector('.cdk-overlay-container')?.replaceChildren();
  });

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceTemplatesPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const overlay = (): HTMLElement => document.querySelector('.cdk-overlay-container') as HTMLElement;
  const lastRequest = () => service.getTemplates.mock.calls.at(-1)![0];

  function click(selector: string): void {
    q<HTMLButtonElement>(selector)!.click();
    detectChanges(fixture);
  }

  it('shows the folders, the total and the templates', async () => {
    await render();

    expect(q('#complianceTemplatesTitle')!.textContent!.trim()).toBe('Tjeklister');
    expect(q('#complianceNewTemplateBtn')!.textContent!.trim().replace(/\s+/g, ' ')).toBe('add Ny tjekliste');
    expect(q('#complianceFolderAll')!.textContent).toContain('Alle skabeloner');
    expect(q('#complianceFolderAll .archive-folder-row__count')!.textContent!.trim()).toBe('2');
    expect(Array.from(fixture.nativeElement.querySelectorAll('[data-folder-id] .archive-folder-row__name'))
      .map((e: any) => e.textContent.trim())).toEqual(['Miljøtilsyn', 'Kontrolplan', 'Egne']);
    expect(q('[data-folder-id="2"] .archive-lock')).not.toBeNull();
    expect(q('[data-folder-id="5"] .archive-lock')).toBeNull();
    expect(q('#complianceNewFolderBtn')!.textContent!.trim().replace(/\s+/g, ' ')).toBe('create_new_folder Ny mappe');

    const rows = Array.from(fixture.nativeElement.querySelectorAll('#complianceTemplatesTable tbody tr')) as HTMLElement[];
    // Cell 2 reads "name | first fields" (its two lines).
    const cellText = (td: Element) => td.children.length && td.querySelector('b')
      ? Array.from(td.children).map(c => c.textContent!.trim()).join(' | ')
      : td.textContent!.trim().replace(/\s+/g, ' ');
    expect(rows.map(r => Array.from(r.querySelectorAll('td')).slice(0, 4).map(cellText)))
      .toEqual([
        ['event_repeat Planlagt kontrol', 'Ugetjek stald | Foder · Vand …', 'folder Egne', '5'],
        ['event_repeat Planlagt kontrol', 'Vandsystem | Drikkenipler virker', 'folder Miljøtilsyn › Kontrolplan lock', '1'],
      ]);
    expect(Array.from(fixture.nativeElement.querySelectorAll('#complianceTypeChips .chip'))
      .map((e: any) => e.textContent.trim().replace(/\s+/g, ' ')))
      .toEqual(['Alle', 'event_repeat Planlagt kontrol', 'edit_note Logbog', 'view_kanban eBoard-opgave']);
  });

  it('sorts by the Type column: off, ascending, descending', async () => {
    service.getTemplates.mockImplementation(() => of({success: true, message: '', model: structuredClone([
      {...ROWS[0], id: 32, type: ControlTemplateType.ScheduledControl, name: 'A tjek'},
      {...ROWS[0], id: 31, type: ControlTemplateType.Logbook, name: 'B logbog'},
    ])}));
    await render();
    const names = () => Array.from(fixture.nativeElement.querySelectorAll('#complianceTemplatesTable tbody tr td:nth-child(2) b'))
      .map((e: any) => e.textContent.trim());
    expect(names()).toEqual(['A tjek', 'B logbog']);

    click('#complianceTemplatesSortType');
    expect(names()).toEqual(['B logbog', 'A tjek']); // "Logbog" before "Planlagt kontrol"
    click('#complianceTemplatesSortType');
    expect(names()).toEqual(['A tjek', 'B logbog']);
    click('#complianceTemplatesSortType');
    expect(names()).toEqual(['A tjek', 'B logbog']); // sort off: the server order again
  });

  it('filters by type chip, folder and search', async () => {
    vi.useFakeTimers();
    await render();
    expect(lastRequest()).toEqual({folderId: null, type: null, search: null});

    click('#complianceTypeChip-' + ControlTemplateType.Logbook);
    expect(lastRequest()).toEqual({folderId: null, type: ControlTemplateType.Logbook, search: null});
    expect(q('#complianceTypeChip-' + ControlTemplateType.Logbook)!.classList).toContain('chip-selected');

    click('#complianceFolder-1');
    expect(lastRequest()).toEqual({folderId: 1, type: ControlTemplateType.Logbook, search: null});
    expect(q('[data-folder-id="1"]')!.classList).toContain('archive-folder-row--selected');

    const calls = service.getTemplates.mock.calls.length;
    const search = q<HTMLInputElement>('#complianceTemplateSearch')!;
    search.value = 'vand';
    search.dispatchEvent(new Event('input'));
    expect(service.getTemplates.mock.calls.length).toBe(calls);
    vi.advanceTimersByTime(SEARCH_DEBOUNCE_MS);
    expect(lastRequest()).toEqual({folderId: 1, type: ControlTemplateType.Logbook, search: 'vand'});

    click('#complianceTypeChip-all');
    click('#complianceFolderAll button');
    expect(lastRequest()).toEqual({folderId: null, type: null, search: 'vand'});
  });

  it('row menu offers Redigér, Kopiér til egen and Slet; Slet is absent for locked rows', async () => {
    await render();

    click('#actionMenu0');
    const item = (id: string) => overlay().querySelector(`#${id}`) as HTMLElement | null;
    expect(item('complianceTemplateEdit-0')!.textContent!.trim()).toContain('Redigér');
    expect(item('complianceTemplateCopy-0')!.textContent!.trim()).toContain('Kopiér til egen');
    expect(item('complianceTemplateDelete-0')!.textContent!.trim()).toContain('Slet');
    item('complianceTemplateEdit-0')!.click();
    expect(router.navigate).toHaveBeenCalledWith([COMPLIANCE_TEMPLATES_URL, 21]);
    await fixture.whenStable();

    click('#actionMenu1');
    expect(item('complianceTemplateEdit-1')).not.toBeNull();
    expect(item('complianceTemplateCopy-1')).not.toBeNull();
    expect(item('complianceTemplateDelete-1')).toBeNull();
  });

  it('copies into the selected tenant folder, never into a locked one', async () => {
    await render();
    fixture.componentInstance.copy(ROWS[1]);
    expect(service.copyTemplate).toHaveBeenLastCalledWith(22, {folderId: null});
    expect(router.navigate).toHaveBeenLastCalledWith([COMPLIANCE_TEMPLATES_URL, 31]);

    click('#complianceFolder-5');
    fixture.componentInstance.copy(ROWS[1]);
    expect(service.copyTemplate).toHaveBeenLastCalledWith(22, {folderId: 5});

    click('#complianceFolder-2');
    fixture.componentInstance.copy(ROWS[1]);
    expect(service.copyTemplate).toHaveBeenLastCalledWith(22, {folderId: null});
  });

  it('deletes a template after confirmation and refreshes the counts', async () => {
    await render();
    fixture.componentInstance.askDelete(ROWS[0]);
    detectChanges(fixture);
    expect(q('#complianceDeleteConfirm')!.textContent).toContain('Slet skabelonen Ugetjek stald?');
    expect(service.deleteTemplate).not.toHaveBeenCalled();
    const folderLoads = service.getFolders.mock.calls.length;

    click('#complianceDeleteConfirmBtn');

    expect(service.deleteTemplate).toHaveBeenCalledWith(21);
    expect(service.getFolders.mock.calls.length).toBe(folderLoads + 1);
    expect(q('#complianceDeleteConfirm')).toBeNull();
  });

  it('creates a scheduled control in the selected tenant folder and opens it', async () => {
    await render();
    click('#complianceFolder-5');
    click('#complianceNewTemplateBtn');
    const name = q<HTMLInputElement>('#complianceNewTemplateName')!;
    name.value = 'Ugetjek kostald';
    name.dispatchEvent(new Event('input'));
    detectChanges(fixture);

    click('#complianceNewTemplateSaveBtn');

    expect(service.createTemplate).toHaveBeenCalledWith(
      {name: 'Ugetjek kostald', type: ControlTemplateType.ScheduledControl, folderId: 5});
    expect(router.navigate).toHaveBeenCalledWith([COMPLIANCE_TEMPLATES_URL, 30]);
  });

  it('creates a folder inside the selected tenant folder, at the top under a locked one', async () => {
    await render();
    click('#complianceFolder-2');
    click('#complianceNewFolderBtn');
    const input = q<HTMLInputElement>('#complianceNewFolderInput')!;
    input.value = 'Stalde';
    input.dispatchEvent(new Event('input'));
    detectChanges(fixture);

    click('#complianceNewFolderSaveBtn');

    expect(service.createFolder).toHaveBeenCalledWith({name: 'Stalde', parentId: null});
  });
});
