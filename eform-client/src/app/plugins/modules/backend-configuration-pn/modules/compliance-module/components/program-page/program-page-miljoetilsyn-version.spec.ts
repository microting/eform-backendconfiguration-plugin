import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {Router} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ComplianceControlSetsService} from '../../services/compliance-control-sets.service';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';
import {MILJOETILSYN_URL} from '../miljoetilsyn-page/miljoetilsyn-page.component';
import {ComplianceProgramPageComponent} from './program-page.component';

/** E5 on Program: the version banner above the Kontroller list, and "Kør Miljøtilsyn" opening Miljøtilsyn's setup. */
describe('ComplianceProgramPageComponent with the Miljøtilsyn version banner', () => {
  let fixture: ComponentFixture<ComplianceProgramPageComponent>;
  let router: {navigate: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    router = {navigate: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceProgramPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceControlSetsService, useValue: {
          getSets: vi.fn(() => of({success: true, message: '', model: [
            {id: 2, name: 'Egne', isLocked: false, kind: 'own', templateCount: 1, updatedSinceLastRun: false,
              taskNames: [], rolloutId: null, runCount: 0, lastRunAt: null, propertyCount: 0},
            {id: 1, name: 'Miljøtilsyn', isLocked: true, kind: 'miljoetilsyn', templateCount: 1, updatedSinceLastRun: false,
              taskNames: [], rolloutId: null, runCount: 0, lastRunAt: null, propertyCount: 0},
          ]})),
        }},
        {provide: ComplianceTemplatesService, useValue: {}},
        {provide: ApiBaseService, useValue: {
          get: vi.fn(() => of({success: true, model: {show: true, version: 2, newTemplateNames: []}})),
        }},
        {provide: MatDialog, useValue: {open: vi.fn()}},
        {provide: Router, useValue: router},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  it('shows the banner above the Kontroller list and "Kør Miljøtilsyn" opens its setup', async () => {
    fixture = TestBed.createComponent(ComplianceProgramPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);

    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('#complianceMiljoetilsynVersionTitle')?.textContent?.trim())
      .toBe('Ny version 2 af Miljøtilsyn');
    const banner = el.querySelector('#complianceMiljoetilsynVersionBanner') as HTMLElement;
    const list = el.querySelector('#complianceControlList') as HTMLElement;
    expect(banner.compareDocumentPosition(list) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    (el.querySelector('#complianceMiljoetilsynVersionRunBtn') as HTMLButtonElement).click();

    expect(router.navigate).toHaveBeenCalledTimes(1);
    expect(router.navigate.mock.calls[0][0]).toEqual([MILJOETILSYN_URL]);
  });
});
