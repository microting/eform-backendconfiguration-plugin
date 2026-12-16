import {describe, it, expect, vi} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {detectChanges} from '../../../../testing/detect-changes';
import {AdhocFolderDeleteModalComponent} from './adhoc-folder-delete-modal.component';

describe('AdhocFolderDeleteModalComponent', () => {
  function render() {
    const dialogRef = {close: vi.fn()};
    TestBed.configureTestingModule({
      imports: [AdhocFolderDeleteModalComponent, TranslateModule.forRoot()],
      providers: [
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: MAT_DIALOG_DATA, useValue: {name: 'Drift', folderCount: 2, movedTaskCount: 3}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', {
      'Delete the folder "{{name}}"?': 'Slet mappen "{{name}}"?',
      '{{folders}} folders and {{tasks}} tasks are affected. The tasks are moved to "No folder".':
        '{{folders}} mapper og {{tasks}} opgaver berøres. Opgaverne flyttes til "Uden mappe".',
    });
    translate.use('da');
    const fixture = TestBed.createComponent(AdhocFolderDeleteModalComponent);
    detectChanges(fixture);
    return {fixture, dialogRef};
  }

  it('showsNameAndCounts', () => {
    const {fixture} = render();
    const el: HTMLElement = fixture.nativeElement;

    expect(el.querySelector('#adhocFolderDeleteTitle').textContent).toContain('Slet mappen "Drift"?');
    expect(el.querySelector('#adhocFolderDeleteText').textContent)
      .toContain('2 mapper og 3 opgaver berøres. Opgaverne flyttes til "Uden mappe".');
    fixture.destroy();
  });

  it('confirm_closesTrue, cancel closes false', () => {
    const {fixture, dialogRef} = render();

    (fixture.nativeElement.querySelector('#adhocFolderDeleteConfirmBtn') as HTMLButtonElement).click();
    expect(dialogRef.close).toHaveBeenLastCalledWith(true);

    (fixture.nativeElement.querySelector('#adhocFolderDeleteCancelBtn') as HTMLButtonElement).click();
    expect(dialogRef.close).toHaveBeenLastCalledWith(false);
    fixture.destroy();
  });
});
