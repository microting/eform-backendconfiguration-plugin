import {describe, it, expect, vi} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {detectChanges} from '../../../../testing/detect-changes';
import {AdhocRuleEnableModalComponent} from './adhoc-rule-enable-modal.component';

describe('AdhocRuleEnableModalComponent', () => {
  it('modal_showsCount_confirmClosesTrue_cancelClosesFalse', () => {
    const dialogRef = {close: vi.fn()};
    TestBed.configureTestingModule({
      imports: [AdhocRuleEnableModalComponent, TranslateModule.forRoot()],
      providers: [
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: MAT_DIALOG_DATA, useValue: {oldClientInstalls30d: 3}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', {
      'Switch the rule on?': 'Slå reglen til?',
      adhocOldClientsWarning: '{{count}} enheder har brugt en gammel version af Adhoc-appen de seneste 30 dage.',
      'Switch on': 'Slå til',
    });
    translate.use('da');
    const fixture = TestBed.createComponent(AdhocRuleEnableModalComponent);
    detectChanges(fixture);
    const el: HTMLElement = fixture.nativeElement;

    expect(el.querySelector('#adhocRuleEnableTitle').textContent).toContain('Slå reglen til?');
    expect(el.querySelector('#adhocRuleEnableText').textContent)
      .toContain('3 enheder har brugt en gammel version af Adhoc-appen de seneste 30 dage.');
    expect(el.querySelector('#adhocRuleEnableConfirmBtn').textContent).toContain('Slå til');

    (el.querySelector('#adhocRuleEnableConfirmBtn') as HTMLButtonElement).click();
    expect(dialogRef.close).toHaveBeenLastCalledWith(true);
    (el.querySelector('#adhocRuleEnableCancelBtn') as HTMLButtonElement).click();
    expect(dialogRef.close).toHaveBeenLastCalledWith(false);
    fixture.destroy();
  });
});
