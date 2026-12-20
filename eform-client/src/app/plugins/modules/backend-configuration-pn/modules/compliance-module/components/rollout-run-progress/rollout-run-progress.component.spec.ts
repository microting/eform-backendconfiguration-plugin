import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {HttpErrorResponse} from '@angular/common/http';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Subject, of, throwError} from 'rxjs';
import {OperationDataResult} from 'src/app/common/models';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ControlPropertyRunResultModel, ControlRolloutRunModel} from '../../models/compliance-rollouts.models';
import {ComplianceRolloutsService} from '../../services/compliance-rollouts.service';
import {ComplianceRolloutRunProgressComponent} from './rollout-run-progress.component';

const PROPERTY_IDS = Array.from({length: 30}, (_, i) => 101 + i);

function run(runId: number): ControlRolloutRunModel {
  return {runId, runNumber: runId - 69, propertyIds: [...PROPERTY_IDS], startedAt: '', finishedAt: null,
    new: 0, changed: 0, unchanged: 0, leftOut: 0, failed: 0};
}

function result(overrides: Partial<ControlPropertyRunResultModel> = {}): OperationDataResult<ControlPropertyRunResultModel> {
  return {success: true, message: '', model: {new: 1, changed: 0, unchanged: 2, leftOut: 0, skipped: 0, failed: 0,
    messages: [], ...overrides}};
}

describe('ComplianceRolloutRunProgressComponent', () => {
  let fixture: ComponentFixture<ComplianceRolloutRunProgressComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let answers: Subject<OperationDataResult<ControlPropertyRunResultModel>>[];

  beforeEach(() => {
    answers = [];
    service = {
      runProperty: vi.fn(() => {
        const answer = new Subject<OperationDataResult<ControlPropertyRunResultModel>>();
        answers.push(answer);
        return answer;
      }),
      startRun: vi.fn(() => of({success: true, message: '', model: run(71)})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceRolloutRunProgressComponent, TranslateModule.forRoot()],
      providers: [{provide: ComplianceRolloutsService, useValue: service}],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  function render(): void {
    fixture = TestBed.createComponent(ComplianceRolloutRunProgressComponent);
    fixture.componentRef.setInput('rolloutId', 40);
    fixture.componentRef.setInput('run', run(70));
    detectChanges(fixture);
  }

  function answer(index: number, value: OperationDataResult<ControlPropertyRunResultModel>): void {
    answers[index].next(value);
    answers[index].complete();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string): string => q(selector)!.textContent!.trim().replace(/\s+/g, ' ');

  it('posts one property at a time and shows "Ejendom 3 af 30"', () => {
    render();
    expect(service.runProperty.mock.calls).toEqual([[40, 70, 101]]);
    expect(text('#complianceRunProgressText')).toBe('Ejendom 1 af 30');

    answer(0, result());
    expect(service.runProperty).toHaveBeenCalledTimes(2);
    answer(1, {success: false, message: 'Gruppen har ingen medarbejdere på ejendommen', model: {new: 0, changed: 0,
      unchanged: 0, leftOut: 0, skipped: 0, failed: 1, messages: ['Gruppen har ingen medarbejdere på ejendommen']}});
    expect(service.runProperty.mock.calls.map(c => c[2])).toEqual([101, 102, 103]);
    expect(text('#complianceRunProgressText')).toBe('Ejendom 3 af 30');

    answer(2, result({failed: 1, messages: ['Vandsystem: Opgaven kan være lavet i hånden; den røres ikke']}));
    for (let i = 3; i < 30; i++) {
      answer(i, result());
    }
    expect(service.runProperty.mock.calls.map(c => c[2])).toEqual(PROPERTY_IDS);
    expect(text('#complianceRunProgressText')).toBe('Ejendom 30 af 30');
    expect(q('#complianceRunDone')).not.toBeNull();
    expect(text('#complianceRunNew')).toBe('29');
    expect(text('#complianceRunFailed')).toBe('2');
    expect(Array.from(fixture.nativeElement.querySelectorAll('#complianceRunMessages li'))
      .map((li: any) => li.textContent.trim())).toEqual([
      'Gruppen har ingen medarbejdere på ejendommen',
      'Vandsystem: Opgaven kan være lavet i hånden; den røres ikke',
    ]);
  });

  it('stops with a message on a 404 and offers Kør igen', () => {
    render();
    answer(0, result());
    answer(1, result());
    expect(q('#complianceRunAgainBtn')).toBeNull();

    answers[2].error(new HttpErrorResponse({status: 404, statusText: 'Not Found'}));
    detectChanges(fixture);
    expect(service.runProperty).toHaveBeenCalledTimes(3);
    expect(text('#complianceRunSwitchedOff')).toBe('Compliance (ny) er slået fra');
    expect(q('#complianceRunDone')).toBeNull();

    q<HTMLButtonElement>('#complianceRunAgainBtn')!.click();
    detectChanges(fixture);
    expect(service.startRun).toHaveBeenCalledWith(40);
    // A new run over all properties, from the first.
    expect(service.runProperty.mock.calls.at(-1)).toEqual([40, 71, 101]);
    expect(q('#complianceRunSwitchedOff')).toBeNull();
    expect(text('#complianceRunProgressText')).toBe('Ejendom 1 af 30');
    expect(text('#complianceRunNew')).toBe('0');
  });

  it('counts a failed request and goes on with the next property', () => {
    render();
    answers[0].error(new HttpErrorResponse({status: 500, error: {message: 'Uventet fejl'}}));
    detectChanges(fixture);
    expect(service.runProperty.mock.calls.map(c => c[2])).toEqual([101, 102]);
    expect(text('#complianceRunFailed')).toBe('1');
    expect(text('#complianceRunMessages')).toBe('Uventet fejl');
  });

  it('says when it runs: true from the first request, false when the run ends or stops', () => {
    fixture = TestBed.createComponent(ComplianceRolloutRunProgressComponent);
    const states: boolean[] = [];
    fixture.componentInstance.runningChange.subscribe(value => states.push(value));
    fixture.componentRef.setInput('rolloutId', 40);
    fixture.componentRef.setInput('run', {...run(70), propertyIds: [101, 102]});
    detectChanges(fixture);
    expect(states).toEqual([true]);

    answer(0, result());
    answers[1].error(new HttpErrorResponse({status: 404}));
    detectChanges(fixture);
    expect(states).toEqual([true, false]);
  });
});
