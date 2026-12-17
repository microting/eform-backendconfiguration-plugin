import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule} from '@ngx-translate/core';
import {detectChanges} from '../../../../testing/detect-changes';
import {ComplianceFolderModel} from '../../models/compliance-templates.models';
import {ComplianceFolderTreeComponent, flattenFolders} from './folder-tree.component';

const FOLDERS: ComplianceFolderModel[] = [
  {id: 1, name: 'Miljøtilsyn', parentId: null, sortOrder: 1, isLocked: true, templateCount: 16, children: [
    {id: 2, name: 'Kontrolplan', parentId: 1, sortOrder: 1, isLocked: true, templateCount: 8, children: []},
  ]},
  {id: 5, name: 'Egne', parentId: null, sortOrder: 2, isLocked: false, templateCount: 4, children: []},
];

describe('ComplianceFolderTreeComponent', () => {
  let fixture: ComponentFixture<ComplianceFolderTreeComponent>;
  let selected: (number | null)[];
  let created: {name: string; parentId: number | null}[];

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [ComplianceFolderTreeComponent, TranslateModule.forRoot()]});
  });

  afterEach(() => fixture?.destroy());

  function render(selectedFolderId: number | null = null): void {
    selected = [];
    created = [];
    fixture = TestBed.createComponent(ComplianceFolderTreeComponent);
    fixture.componentRef.setInput('folders', FOLDERS);
    fixture.componentRef.setInput('allCount', 28);
    fixture.componentRef.setInput('selectedFolderId', selectedFolderId);
    fixture.componentInstance.selectedFolderIdChange.subscribe(id => selected.push(id));
    fixture.componentInstance.createFolder.subscribe(e => created.push(e));
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const names = (): string[] => Array.from(fixture.nativeElement.querySelectorAll('[data-folder-id] .archive-folder-row__name'))
    .map((e: any) => e.textContent.trim());

  it('flattens the tree in order with the depth of each folder', () => {
    expect(flattenFolders(FOLDERS).map(r => [r.folder.name, r.depth]))
      .toEqual([['Miljøtilsyn', 0], ['Kontrolplan', 1], ['Egne', 0]]);
  });

  it('shows "Alle skabeloner" with the total, the folders with counts, and folds a folder', () => {
    render();

    expect(q('#complianceFolderAll .archive-folder-row__count')!.textContent!.trim()).toBe('28');
    expect(names()).toEqual(['Miljøtilsyn', 'Kontrolplan', 'Egne']);
    expect(q('[data-folder-id="1"] .archive-folder-row__count')!.textContent!.trim()).toBe('16');
    expect(q('[data-folder-id="2"]')!.getAttribute('style')).toContain('--adhoc-folder-depth: 1');

    q<HTMLButtonElement>('#complianceFolderToggle-1')!.click();
    detectChanges(fixture);
    expect(names()).toEqual(['Miljøtilsyn', 'Egne']);
  });

  it('emits the chosen folder, and null for "Alle skabeloner"', () => {
    render(2);

    q<HTMLButtonElement>('#complianceFolder-5')!.click();
    q<HTMLButtonElement>('#complianceFolderAll button')!.click();

    expect(selected).toEqual([5, null]);
    expect(q('[data-folder-id="2"]')!.classList).toContain('archive-folder-row--selected');
  });

  it('creates a folder inside a tenant folder, and at the top when a locked one is selected', () => {
    for (const [selectedId, parentId] of [[5, 5], [2, null], [null, null]] as const) {
      render(selectedId);
      q<HTMLButtonElement>('#complianceNewFolderBtn')!.click();
      detectChanges(fixture);
      fixture.componentInstance.newName = '  Stalde ';
      q<HTMLButtonElement>('#complianceNewFolderSaveBtn')!.click();
      expect(created).toEqual([{name: 'Stalde', parentId}]);
      fixture.destroy();
    }
  });
});
