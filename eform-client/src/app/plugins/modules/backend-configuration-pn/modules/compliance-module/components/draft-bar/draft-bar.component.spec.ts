import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ComplianceDraftBarComponent} from './draft-bar.component';

describe('ComplianceDraftBarComponent', () => {
  let fixture: ComponentFixture<ComplianceDraftBarComponent>;

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [ComplianceDraftBarComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceDraftBarComponent);
    fixture.componentRef.setInput('scopeLabel', 'Compliance draft bar: properties');
  });

  afterEach(() => fixture?.destroy());

  const text = (selector: string) =>
    (fixture.nativeElement.querySelector(selector) as HTMLElement | null)?.textContent?.replace(/\s+/g, ' ').trim();

  it('says nothing is transferred before approval while the draft is empty', () => {
    detectChanges(fixture);
    expect(text('#complianceDraftBarEmpty')).toBe('Ingen ændringer. Ret i matricen – intet overføres, før du godkender.');
    expect(fixture.nativeElement.querySelector('#complianceDraftBarApprove')).toBeNull();
  });

  it('shows the totals and emits undo and approve', () => {
    fixture.componentRef.setInput('plus', 3);
    fixture.componentRef.setInput('minus', 1);
    fixture.componentRef.setInput('scopeCount', 2);
    detectChanges(fixture);
    expect(text('#complianceDraftBarTotals')).toBe('+3 · −1 i kladden på 2 ejendomme · kladde, ikke overført endnu');
    let undo = 0;
    let approve = 0;
    fixture.componentInstance.undo.subscribe(() => undo++);
    fixture.componentInstance.approve.subscribe(() => approve++);
    (fixture.nativeElement.querySelector('#complianceDraftBarUndo') as HTMLButtonElement).click();
    (fixture.nativeElement.querySelector('#complianceDraftBarApprove') as HTMLButtonElement).click();
    expect([undo, approve]).toEqual([1, 1]);
  });
});
