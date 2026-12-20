import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {provideRouter} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ControlRoundModel, ControlRoundsModel} from '../../models/compliance-status.models';
import {ComplianceStatusRoundsPanelComponent} from './status-rounds-panel.component';

function round(complianceId: number, extra: Partial<ControlRoundModel> = {}): ControlRoundModel {
  return {
    complianceId, date: '2026-12-01T00:00:00', due: true, done: true, doneDate: '2026-12-02T00:00:00',
    workerInitials: 'JH', registeredByOffice: true, registeredByName: 'Anne Kontor', deviations: [], remindOn: null,
    canRegister: false, followUpsPending: false, ...extra,
  };
}

const ROUNDS: ControlRoundsModel = {
  linkId: 22, controlName: 'Gyllebeholder – Tank 2', propertyName: 'Ejendom A', subControls: [],
  rounds: [
    round(5, {followUpsPending: true}),
    round(4),
    round(3, {registeredByOffice: false, registeredByName: null}),
    round(2, {followUpsPending: undefined}),
  ],
};

describe('ComplianceStatusRoundsPanelComponent – Opret opfølgninger igen', () => {
  let fixture: ComponentFixture<ComplianceStatusRoundsPanelComponent>;
  let retried: number[];

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [ComplianceStatusRoundsPanelComponent, TranslateModule.forRoot()],
      providers: [provideRouter([])],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceStatusRoundsPanelComponent);
    fixture.componentRef.setInput('rounds', structuredClone(ROUNDS));
    retried = [];
    fixture.componentInstance.retryFollowUps.subscribe((id: number) => retried.push(id));
    detectChanges(fixture);
  });

  afterEach(() => fixture?.destroy());

  const button = (id: number) =>
    fixture.nativeElement.querySelector(`#complianceStatusRetryFollowUps-${id}`) as HTMLButtonElement | null;

  it('shows the button only on a round whose follow-ups are pending, and emits its id', () => {
    expect(button(5)?.textContent?.trim()).toBe('Opret opfølgninger igen');
    expect(button(4)).toBeNull();
    expect(button(3)).toBeNull();
    expect(button(2)).toBeNull();

    button(5)!.click();
    expect(retried).toEqual([5]);
  });

  it('disables the button while that round is being retried, and enables it again after', () => {
    fixture.componentRef.setInput('retryingId', 5);
    detectChanges(fixture);
    expect(button(5)!.disabled).toBe(true);

    fixture.componentRef.setInput('retryingId', null);
    detectChanges(fixture);
    expect(button(5)!.disabled).toBe(false);
  });
});
