import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ComplianceFolderModel} from '../../models/compliance-templates.models';
import {ComplianceFolderTreeComponent, WITHOUT_FOLDER} from './folder-tree.component';

// Egne › Stalde › Stald 1 (three levels), Tom (empty), and Microting's locked Miljøtilsyn.
const FOLDERS: ComplianceFolderModel[] = [
  {id: 5, name: 'Egne', parentId: null, sortOrder: 1, isLocked: false, templateCount: 0, children: [
    {id: 6, name: 'Stalde', parentId: 5, sortOrder: 1, isLocked: false, templateCount: 0, children: [
      {id: 7, name: 'Stald 1', parentId: 6, sortOrder: 1, isLocked: false, templateCount: 0, children: []},
    ]},
  ]},
  {id: 8, name: 'Med skabelon', parentId: null, sortOrder: 2, isLocked: false, templateCount: 1, children: []},
  {id: 1, name: 'Miljøtilsyn', parentId: null, sortOrder: 3, isLocked: true, templateCount: 0, children: []},
  {id: 9, name: 'Over låst', parentId: null, sortOrder: 4, isLocked: false, templateCount: 0, children: [
    {id: 10, name: 'Låst', parentId: 9, sortOrder: 1, isLocked: true, templateCount: 0, children: []},
  ]},
];

/** Roadmap S2 in the tree: "Uden mappe", three levels, and "Slet" on an empty folder tree. */
describe('ComplianceFolderTreeComponent, S2', () => {
  let fixture: ComponentFixture<ComplianceFolderTreeComponent>;
  let selected: (number | null)[];
  let created: {name: string; parentId: number | null}[];
  let deleted: number[];

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [ComplianceFolderTreeComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  function render(selectedFolderId: number | null = null): void {
    selected = [];
    created = [];
    deleted = [];
    fixture = TestBed.createComponent(ComplianceFolderTreeComponent);
    fixture.componentRef.setInput('folders', FOLDERS);
    fixture.componentRef.setInput('allCount', 3);
    fixture.componentRef.setInput('withoutFolderCount', 2);
    fixture.componentRef.setInput('selectedFolderId', selectedFolderId);
    fixture.componentInstance.selectedFolderIdChange.subscribe(id => selected.push(id));
    fixture.componentInstance.createFolder.subscribe(e => created.push(e));
    fixture.componentInstance.deleteFolder.subscribe(id => deleted.push(id));
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);

  function click(selector: string): void {
    q<HTMLButtonElement>(selector)!.click();
    detectChanges(fixture);
  }

  it('shows "Uden mappe" with its count and emits it as a selection', () => {
    render(WITHOUT_FOLDER);

    expect(q('#complianceFolderNone .archive-folder-row__name')!.textContent!.trim()).toBe('Uden mappe');
    expect(q('#complianceFolderNone .archive-folder-row__count')!.textContent!.trim()).toBe('2');
    expect(q('#complianceFolderNone')!.classList).toContain('archive-folder-row--selected');

    click('#complianceFolderNone button');
    expect(selected).toEqual([WITHOUT_FOLDER]);
  });

  it('puts a new folder beside a third-level folder, and inside a first- or second-level one', () => {
    for (const [selectedId, parentId] of [[5, 5], [6, 6], [7, 6], [WITHOUT_FOLDER, null]] as const) {
      render(selectedId);
      click('#complianceNewFolderBtn');
      fixture.componentInstance.newName = 'Ny';
      click('#complianceNewFolderSaveBtn');
      expect(created, `selected ${selectedId}`).toEqual([{name: 'Ny', parentId}]);
      fixture.destroy();
    }
  });

  it('offers "Slet" only on an empty tenant folder with nothing locked below it', () => {
    render();

    const deletable = Array.from(fixture.nativeElement.querySelectorAll('[id^="complianceFolderDelete-"]'))
      .map((e: any) => e.id);
    expect(deletable).toEqual(['complianceFolderDelete-5', 'complianceFolderDelete-6', 'complianceFolderDelete-7']);
  });

  it('asks before deleting, names the empty subfolders, and emits only on confirmation', () => {
    render();

    click('#complianceFolderDelete-5');
    expect(q('#complianceFolderDeleteConfirm')!.textContent)
      .toContain('Slet mappen Egne og dens tomme undermapper? Den er tom.');
    click('#complianceFolderDeleteCancelBtn');
    expect(q('#complianceFolderDeleteConfirm')).toBeNull();
    expect(deleted).toEqual([]);

    click('#complianceFolderDelete-7');
    expect(q('#complianceFolderDeleteConfirm')!.textContent).toContain('Slet mappen Stald 1? Den er tom.');
    click('#complianceFolderDeleteConfirmBtn');
    expect(deleted).toEqual([7]);
    expect(q('#complianceFolderDeleteConfirm')).toBeNull();
  });
});
