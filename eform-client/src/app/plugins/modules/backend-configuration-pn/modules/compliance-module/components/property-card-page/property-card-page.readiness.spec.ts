import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {PropertyReadinessModel} from '../../models/compliance-property-readiness.models';
import {CompliancePropertyCardService} from '../../services/compliance-property-card.service';
import {CompliancePropertyReadinessService} from '../../services/compliance-property-readiness.service';
import {ComplianceLocationsService} from '../../services/compliance-locations.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {ComplianceMiljoeteamAssignDialogComponent} from '../miljoeteam-banner/assign-dialog/assign-dialog.component';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {PROPERTY_SETUP_URL} from '../properties-page/properties-page.component';
import {CompliancePropertyDialogComponent} from '../properties-page/property-dialog/property-dialog.component';
import {CompliancePropertyCardPageComponent} from './property-card-page.component';

/** "Klar til drift" (N5) in the card's slot: what each missing item's button does, and the reads after a save. */
describe('CompliancePropertyCardPageComponent: Klar til drift', () => {
  let fixture: ComponentFixture<CompliancePropertyCardPageComponent>;
  let readiness: {get: ReturnType<typeof vi.fn>};
  let router: {navigate: ReturnType<typeof vi.fn>};
  let dialog: {open: ReturnType<typeof vi.fn>};
  let answer: PropertyReadinessModel;

  beforeEach(() => {
    answer = {readyCount: 0, readyTotal: 5, miljoeteamTagId: 42, items: [
      {key: 'masterData', ok: false}, {key: 'areas', ok: false}, {key: 'workers', ok: false},
      {key: 'miljoeteam', ok: false}, {key: 'controls', ok: false},
    ]};
    readiness = {get: vi.fn(() => of({success: true, message: '', model: structuredClone(answer)}))};
    router = {navigate: vi.fn()};
    dialog = {open: vi.fn(() => ({afterClosed: () => of('saved')}))};
    TestBed.configureTestingModule({
      imports: [CompliancePropertyCardPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: CompliancePropertyReadinessService, useValue: readiness},
        {provide: CompliancePropertyCardService, useValue: {
          get: vi.fn(() => of({success: true, message: '', model: {id: 11, name: 'Klargården', address: 'Klarvej 1',
            street: null, zipCode: null, city: 'Vejle', chr: null, cvr: null, ownerName: null}})),
          closedAreas: vi.fn(() => of({success: true, message: '', model: []})),
          controls: vi.fn(() => of({success: true, message: '', model: {liveControlCount: 0, rollouts: []}})),
        }},
        {provide: ComplianceLocationsService, useValue: {getTree: vi.fn(() => of({success: true, message: '', model: []}))}},
        {provide: ComplianceWorkersService, useValue: {list: vi.fn(() => of({success: true, message: '',
          model: {activeCount: 0, resignedCount: 0, rows: []}}))}},
        {provide: ApiBaseService, useValue: {get: vi.fn(() => of({success: true, message: '', model: []}))}},
        {provide: Router, useValue: router},
        {provide: MatDialog, useValue: dialog},
        {provide: ActivatedRoute, useValue: {snapshot: {paramMap: convertToParamMap({id: '11'}),
          queryParamMap: convertToParamMap({})}}},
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

  async function render(): Promise<HTMLElement> {
    fixture = TestBed.createComponent(CompliancePropertyCardPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
    return fixture.nativeElement as HTMLElement;
  }

  function press(el: HTMLElement, key: string): void {
    el.querySelector<HTMLButtonElement>(`#compliancePropertyReadinessAction-${key}`)!.click();
    detectChanges(fixture);
  }

  it('reads the property\'s readiness into the slot', async () => {
    const el = await render();

    expect(readiness.get).toHaveBeenCalledWith(11);
    expect(el.querySelector('#compliancePropertyCardReadiness #compliancePropertyReadinessTitle')?.textContent?.trim())
      .toBe('Klar til drift: 0 af 5');
  });

  it('leaves the slot empty when the read fails', async () => {
    readiness.get.mockReturnValue(of({success: false, message: 'Nej'}));
    const el = await render();

    expect(el.querySelector('#compliancePropertyCardReadiness')?.children.length).toBe(0);
  });

  it('"Ret stamdata" opens R7\'s dialog and reads the box again after the save', async () => {
    const el = await render();
    press(el, 'masterData');

    expect(dialog.open.mock.calls[0][0]).toBe(CompliancePropertyDialogComponent);
    expect(readiness.get).toHaveBeenCalledTimes(2);
  });

  it('sends the other buttons where Skallen does', async () => {
    const el = await render();

    press(el, 'areas');
    press(el, 'controls');
    expect(router.navigate.mock.calls.map(c => c[0])).toEqual([[PROPERTY_SETUP_URL], [`${COMPLIANCE_MODULE_URL}/program`]]);

    press(el, 'workers');
    expect(el.querySelector('#compliancePropertyCardTabWorkers')?.getAttribute('aria-selected')).toBe('true');
  });

  it('"Vælg fra Miljøteam" opens "Tildel Miljøteam" on the property, or Grupper while Miljøteam is not set up', async () => {
    const el = await render();
    press(el, 'miljoeteam');

    expect(dialog.open.mock.calls[0][0]).toBe(ComplianceMiljoeteamAssignDialogComponent);
    expect(dialog.open.mock.calls[0][1].data).toEqual({property: {id: 11, name: 'Klargården', city: 'Vejle'}, tagId: 42});
    expect(readiness.get).toHaveBeenCalledTimes(2);

    fixture.componentInstance.readiness = {...answer, miljoeteamTagId: null};
    detectChanges(fixture);
    press(el, 'miljoeteam');
    expect(router.navigate).toHaveBeenCalledWith([`${COMPLIANCE_MODULE_URL}/worker-groups`]);
  });
});
