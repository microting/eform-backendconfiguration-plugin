import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {HttpErrorResponse} from '@angular/common/http';
import {Router} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ControlChange, ControlEffectiveState, ControlPlanningRowModel} from '../../models/compliance-planning.models';
import {CompliancePlanningService} from '../../services/compliance-planning.service';
import {COMPLIANCE_TEMPLATES_URL} from '../templates-page/templates-page.component';
import {ComplianceOwnPointsRowComponent} from './own-points-row.component';

const ROW: ControlPlanningRowModel = {
  linkId: 3, name: 'Fodersystem', placeName: 'Stald 1', rhythmText: 'Hver uge', startDate: null, workerTagId: 7,
  workerTagName: 'Staldfolk', state: ControlEffectiveState.NotStarted, stateText: 'Ikke startet',
  lastChange: ControlChange.Unchanged, pendingChangeText: null, warnings: [], ownPointsCount: 2, ownPointsLinkId: 30,
};

describe('ComplianceOwnPointsRowComponent', () => {
  let fixture: ComponentFixture<ComplianceOwnPointsRowComponent>;
  let service: {createOwnPoints: ReturnType<typeof vi.fn>};
  let router: {navigate: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    service = {createOwnPoints: vi.fn(() => of({success: true, message: '', model: 40}))};
    router = {navigate: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceOwnPointsRowComponent, TranslateModule.forRoot()],
      providers: [
        {provide: CompliancePlanningService, useValue: service},
        {provide: Router, useValue: router},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  function render(row: ControlPlanningRowModel): void {
    fixture = TestBed.createComponent(ComplianceOwnPointsRowComponent);
    fixture.componentRef.setInput('row', row);
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);

  it('opens the editor on the own-points template and shows "+ Egne punkter (2)"', () => {
    render(ROW);

    const button = q<HTMLButtonElement>('#complianceOwnPoints-3')!;
    expect(button.textContent!.trim()).toBe('+ Egne punkter (2)');
    button.click();
    detectChanges(fixture);
    expect(service.createOwnPoints).toHaveBeenCalledWith(3);
    expect(router.navigate).toHaveBeenCalledWith([COMPLIANCE_TEMPLATES_URL, 40]);
  });

  it('shows the server\'s Danish refusal and stays on the page', () => {
    service.createOwnPoints.mockReturnValueOnce(throwError(() => new HttpErrorResponse({
      status: 409, error: {success: false, message: 'Kontrollen er lukket'},
    })));
    render({...ROW, ownPointsCount: 0});

    expect(q('#complianceOwnPoints-3')!.textContent!.trim()).toBe('+ Egne punkter (0)');
    q<HTMLButtonElement>('#complianceOwnPoints-3')!.click();
    detectChanges(fixture);
    expect(router.navigate).not.toHaveBeenCalled();
    expect(q('#complianceOwnPointsError-3')!.textContent!.trim()).toBe('Kontrollen er lukket');
  });
});
