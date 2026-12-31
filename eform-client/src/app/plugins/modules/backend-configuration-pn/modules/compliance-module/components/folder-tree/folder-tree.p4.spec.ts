import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ComplianceFolderModel} from '../../models/compliance-templates.models';
import {
  COMPLIANCE_TEMPLATES_DRAG_TYPE,
  ComplianceFolderTreeComponent,
  canDropTemplates,
  canMoveFolder,
  parseTemplateIds,
} from './folder-tree.component';

const FOLDERS: ComplianceFolderModel[] = [
  {id: 1, name: 'Miljøtilsyn', parentId: null, sortOrder: 1, isLocked: true, templateCount: 1, children: [
    {id: 2, name: 'Kontrolplan', parentId: 1, sortOrder: 1, isLocked: true, templateCount: 1, children: []},
  ]},
  {id: 5, name: 'Egne', parentId: null, sortOrder: 2, isLocked: false, templateCount: 0, children: [
    {id: 6, name: 'Stalde', parentId: 5, sortOrder: 1, isLocked: false, templateCount: 0, children: [
      {id: 7, name: 'Afsnit', parentId: 6, sortOrder: 1, isLocked: false, templateCount: 0, children: []},
    ]},
  ]},
  {id: 8, name: 'Andre', parentId: null, sortOrder: 3, isLocked: false, templateCount: 0, children: []},
];

/** A drag event as jsdom can not make one: the payload types and data, and whether the drop was allowed. */
function dragEvent(data: Record<string, string> = {}): DragEvent & {prevented: boolean} {
  const event = {
    prevented: false,
    preventDefault() { event.prevented = true; },
    dataTransfer: {
      types: Object.keys(data),
      getData: (type: string) => data[type] ?? '',
      setData: (type: string, value: string) => { data[type] = value; },
      dropEffect: 'none',
      effectAllowed: 'all',
    },
  };
  return event as unknown as DragEvent & {prevented: boolean};
}

/** P4 on Tjeklister: "Fold alle ud" / "Fold alle sammen", the drag hint, the lock icon, and drag-and-drop. */
describe('ComplianceFolderTreeComponent, P4', () => {
  let fixture: ComponentFixture<ComplianceFolderTreeComponent>;
  let moved: {id: number; parentId: number | null}[];
  let dropped: {templateIds: number[]; folderId: number | null}[];

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [ComplianceFolderTreeComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    moved = [];
    dropped = [];
    fixture = TestBed.createComponent(ComplianceFolderTreeComponent);
    fixture.componentRef.setInput('folders', FOLDERS);
    fixture.componentInstance.moveFolder.subscribe(e => moved.push(e));
    fixture.componentInstance.dropTemplates.subscribe(e => dropped.push(e));
    detectChanges(fixture);
  });

  afterEach(() => fixture?.destroy());

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const names = (): string[] => Array.from(fixture.nativeElement.querySelectorAll('[data-folder-id] .archive-folder-row__name'))
    .map((e: any) => e.textContent.trim());

  it('shows Fold alle ud, Fold alle sammen and the drag hint under the tree', () => {
    expect(q('#complianceFolderExpandAll')!.textContent).toContain('Fold alle ud');
    expect(q('#complianceFolderCollapseAll')!.textContent).toContain('Fold alle sammen');
    expect(q('#complianceFolderDragHint')!.textContent!.trim()).toBe('Træk en mappe eller tjekliste for at flytte den.');
    // The tools come after the tree, and "Uden mappe" is its last row, as in Skallen.
    const tools = q('#complianceFolderTreeTools')!;
    expect(tools.compareDocumentPosition(q('#complianceFolderTree')!) & Node.DOCUMENT_POSITION_PRECEDING).toBeTruthy();
    const rows = Array.from(fixture.nativeElement.querySelectorAll('#complianceFolderTree .archive-folder-row')) as HTMLElement[];
    expect(rows[rows.length - 1].id).toBe('complianceFolderNone');
  });

  it('folds every folder with subfolders, and opens them all again', () => {
    q<HTMLButtonElement>('#complianceFolderCollapseAll')!.click();
    detectChanges(fixture);
    expect(names()).toEqual(['Miljøtilsyn', 'Egne', 'Andre']);

    q<HTMLButtonElement>('#complianceFolderExpandAll')!.click();
    detectChanges(fixture);
    expect(names()).toEqual(['Miljøtilsyn', 'Kontrolplan', 'Egne', 'Stalde', 'Afsnit', 'Andre']);
  });

  it('shows the lock in place of the folder icon on a locked folder', () => {
    expect(q('[data-folder-id="1"] .archive-folder-row__icon')!.textContent!.trim()).toBe('lock');
    expect(q('[data-folder-id="1"] .archive-folder-row__icon')!.classList).toContain('archive-lock');
    expect(q('[data-folder-id="8"] .archive-folder-row__icon')!.textContent!.trim()).toBe('folder');
    // Only tenant folders can be dragged.
    expect(q('[data-folder-id="1"]')!.getAttribute('draggable')).toBeNull();
    expect(q('[data-folder-id="8"]')!.getAttribute('draggable')).toBe('true');
  });

  it('allows a folder move as the server does', () => {
    expect(canMoveFolder(FOLDERS, 8, 5)).toBe(true);
    expect(canMoveFolder(FOLDERS, 8, 6)).toBe(true);
    expect(canMoveFolder(FOLDERS, 8, 7)).toBe(false); // a fourth level
    expect(canMoveFolder(FOLDERS, 6, 8)).toBe(true); // Stalde with Afsnit below fits under a top folder
    expect(canMoveFolder(FOLDERS, 5, 8)).toBe(false); // Egne with two levels below would reach a fourth level
    expect(canMoveFolder(FOLDERS, 5, 7)).toBe(false); // into itself
    expect(canMoveFolder(FOLDERS, 8, 1)).toBe(false); // into a locked folder
    expect(canMoveFolder(FOLDERS, 2, 'all')).toBe(false); // a locked folder never moves
    expect(canMoveFolder(FOLDERS, 6, 'all')).toBe(true);
    expect(canMoveFolder(FOLDERS, 8, 'all')).toBe(false); // already at the top
    expect(canMoveFolder(FOLDERS, 6, 5)).toBe(false); // already there
    expect(canMoveFolder(FOLDERS, 8, 'none')).toBe(false);
  });

  it('drops checklists on a tenant folder or "Uden mappe", never on a locked folder or "Alle skabeloner"', () => {
    expect(canDropTemplates(FOLDERS, 5)).toBe(true);
    expect(canDropTemplates(FOLDERS, 'none')).toBe(true);
    expect(canDropTemplates(FOLDERS, 2)).toBe(false);
    expect(canDropTemplates(FOLDERS, 'all')).toBe(false);
    expect(parseTemplateIds('21,22')).toEqual([21, 22]);
    expect(parseTemplateIds('')).toEqual([]);
  });

  it('emits a dropped folder with its new parent, and outlines the target while dragging', () => {
    const tree = fixture.componentInstance;
    tree.onFolderDragStart(dragEvent(), FOLDERS[2]);

    const over = dragEvent();
    tree.onDragOver(over, 5);
    detectChanges(fixture);
    expect(over.prevented).toBe(true);
    expect(q('[data-folder-id="5"]')!.classList).toContain('archive-folder-row--drop');

    const refused = dragEvent();
    tree.onDragOver(refused, 1);
    expect(refused.prevented).toBe(false);

    tree.onDrop(dragEvent(), 5);
    detectChanges(fixture);
    expect(moved).toEqual([{id: 8, parentId: 5}]);
    expect(q('[data-folder-id="5"]')!.classList).not.toContain('archive-folder-row--drop');

    tree.onFolderDragStart(dragEvent(), FOLDERS[1].children[0]);
    tree.onDrop(dragEvent(), 'all');
    expect(moved).toEqual([{id: 8, parentId: 5}, {id: 6, parentId: null}]);
  });

  it('emits dropped checklists with the folder, or null for "Uden mappe"', () => {
    const tree = fixture.componentInstance;
    tree.onDrop(dragEvent({[COMPLIANCE_TEMPLATES_DRAG_TYPE]: '21,22'}), 8);
    tree.onDrop(dragEvent({[COMPLIANCE_TEMPLATES_DRAG_TYPE]: '23'}), 'none');
    tree.onDrop(dragEvent({[COMPLIANCE_TEMPLATES_DRAG_TYPE]: '24'}), 1);
    tree.onDrop(dragEvent({'text/plain': 'x'}), 8);

    expect(dropped).toEqual([{templateIds: [21, 22], folderId: 8}, {templateIds: [23], folderId: null}]);
  });
});
