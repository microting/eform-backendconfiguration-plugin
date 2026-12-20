import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {provideRouter} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {EMPTY, Subject, of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ControlRoundsModel, ControlStatusSetModel, ControlStatusSetRowModel} from '../../models/compliance-status.models';
import {ComplianceOfficeRegistrationService} from '../../services/compliance-office-registration.service';
import {ComplianceStatusService} from '../../services/compliance-status.service';
import {COMPLIANCE_GENERIC_ERROR} from '../../services/compliance-templates.service';
import {ComplianceStatusPageComponent} from './status-page.component';

const NUMBERS = {done: 1, due: 1, percent: 100, notDone: 0, openFollowUps: 0, controlPoints: 1};

const SETS: ControlStatusSetRowModel[] = [
  {setId: 1, name: 'Miljøtilsyn', isLocked: true, propertyCount: 1, numbers: NUMBERS},
];

const SET: ControlStatusSetModel = {
  ...SETS[0],
  properties: [{
    id: 11, name: 'Ejendom A', chr: '12345', numbers: NUMBERS,
    groups: [{
      folderId: 3, name: 'Kontrolplan', numbers: NUMBERS, areas: [],
      controls: [{linkId: 21, name: 'Gyllebeholder – Tank 2', stateText: 'Kører', numbers: NUMBERS}],
    }],
  }],
};

const ROUNDS: ControlRoundsModel = {
  linkId: 21, controlName: 'Gyllebeholder – Tank 2', propertyName: 'Ejendom A', subControls: [],
  rounds: [{
    complianceId: 501, date: '2026-12-06', due: true, done: true, doneDate: '2026-12-07', workerInitials: 'JH',
    registeredByOffice: true, registeredByName: 'Anne Kontor', remindOn: null, canRegister: false,
    followUpsPending: true,
    deviations: [{fieldId: 1, fieldLabel: 'Låg', text: 'Revnet', adhocTaskId: null, open: false}],
  }],
};

const WARNING = 'Opfølgningen kunne ikke oprettes – den oprettes ved næste forsøg';

describe('ComplianceStatusPageComponent – Opret opfølgninger igen', () => {
  let fixture: ComponentFixture<ComplianceStatusPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let office: {retryFollowUps: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    vi.useFakeTimers({toFake: ['Date']});
    vi.setSystemTime(new Date(2026, 11, 20, 10, 0, 0));
    service = {
      getSets: vi.fn(() => of({success: true, message: '', model: structuredClone(SETS)})),
      getSet: vi.fn(() => of({success: true, message: '', model: structuredClone(SET)})),
      getRounds: vi.fn(() => of({success: true, message: '', model: structuredClone(ROUNDS)})),
    };
    office = {retryFollowUps: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceStatusPageComponent, TranslateModule.forRoot()],
      providers: [
        provideRouter([]),
        {provide: ComplianceStatusService, useValue: service},
        {provide: ComplianceOfficeRegistrationService, useValue: office},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => {
    fixture?.destroy();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const all = <T extends HTMLElement>(selector: string): T[] => Array.from(fixture.nativeElement.querySelectorAll(selector));
  const clean = (el: Element | null) => el?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const retryButton = () => q<HTMLButtonElement>('#complianceStatusRetryFollowUps-501');

  /** The Status tab with set 1 open and control 21's rounds in the panel. */
  async function openPanel(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceStatusPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
    q<HTMLButtonElement>('#complianceStatusToggle-1')!.click();
    detectChanges(fixture);
    q<HTMLButtonElement>('#complianceStatusDone-21')!.click();
    detectChanges(fixture);
  }

  it('calls the service, reloads the numbers and the panel, and shows the follow-ups and the warnings', async () => {
    const answer = new Subject<unknown>();
    office.retryFollowUps.mockReturnValue(answer);
    await openPanel();
    expect(service.getSets).toHaveBeenCalledTimes(1);
    expect(service.getRounds).toHaveBeenCalledTimes(1);

    retryButton()!.click();
    detectChanges(fixture);
    expect(office.retryFollowUps).toHaveBeenCalledWith(501);
    expect(retryButton()!.disabled).toBe(true);

    // A second click while the first runs posts nothing more.
    fixture.componentInstance.retryFollowUps(501);
    expect(office.retryFollowUps).toHaveBeenCalledTimes(1);

    service.getRounds.mockReturnValue(of({success: true, message: '', model: {
      ...structuredClone(ROUNDS), rounds: [{...structuredClone(ROUNDS.rounds[0]), followUpsPending: false}],
    }}));
    answer.next({success: true, message: '', model: {
      caseId: 9001, followUpTaskIds: [41], alreadyRegistered: true, warnings: [WARNING],
    }});
    answer.complete();
    detectChanges(fixture);

    expect(service.getSets).toHaveBeenCalledTimes(2);
    expect(service.getSet).toHaveBeenLastCalledWith(1, '2026-01-01', '2026-12-20');
    expect(service.getRounds).toHaveBeenCalledTimes(2);
    expect(service.getRounds).toHaveBeenLastCalledWith(21, '2026-01-01', '2026-12-20');
    expect(clean(q('#complianceStatusRegistered'))).toBe('#41 Åbn i Adhoc');
    expect(all('.complianceStatusRegisteredWarning').map(clean)).toEqual([WARNING]);
    expect(q('#complianceStatusAlreadyRegistered')).toBeNull();
    expect(q('#complianceStatusError')).toBeNull();
    expect(retryButton()).toBeNull();
  });

  it('shows the generic error and enables the button again when the interceptor completes without an answer',
    async () => {
      office.retryFollowUps.mockReturnValue(EMPTY);
      await openPanel();

      retryButton()!.click();
      detectChanges(fixture);

      expect(clean(q('#complianceStatusError'))).toBe(da[COMPLIANCE_GENERIC_ERROR]);
      expect(retryButton()!.disabled).toBe(false);
      expect(service.getSets).toHaveBeenCalledTimes(1);
      expect(service.getRounds).toHaveBeenCalledTimes(1);
      expect(q('#complianceStatusRegistered')).toBeNull();
    });

  it('shows the server\'s reason for a refusal and enables the button again', async () => {
    office.retryFollowUps.mockReturnValue(throwError(() => ({status: 409, error: {message: 'Prøv igen om lidt'}})));
    await openPanel();

    retryButton()!.click();
    detectChanges(fixture);

    expect(clean(q('#complianceStatusError'))).toBe('Prøv igen om lidt');
    expect(retryButton()!.disabled).toBe(false);
    expect(service.getRounds).toHaveBeenCalledTimes(1);
  });
});
