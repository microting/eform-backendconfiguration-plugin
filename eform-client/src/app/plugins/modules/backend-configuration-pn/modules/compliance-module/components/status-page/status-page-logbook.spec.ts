import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {provideRouter} from '@angular/router';
import {MatDialog} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ComplianceFeatureFlagsStore} from '../../services/compliance-feature-flags.store';
import {ComplianceLogbookStatusService} from '../../services/compliance-logbook-status.service';
import {ComplianceStatusService} from '../../services/compliance-status.service';
import {ComplianceStatusPageComponent} from './status-page.component';

/** Roadmap L5: the logbook packs exist only while logbooks are on (the flag off is also status-page.component.spec.ts). */
describe('ComplianceStatusPageComponent with logbooks', () => {
  let fixture: ComponentFixture<ComplianceStatusPageComponent>;
  let getLogbooks: ReturnType<typeof vi.fn>;

  function render(logbooks: boolean): void {
    getLogbooks = vi.fn(() => of({success: true, message: '', model: [
      {templateId: 7, name: 'Skadedyr', propertyCount: 1, entryCount: 2, deviationCount: 0, openFollowUps: 0},
    ]}));
    TestBed.configureTestingModule({
      imports: [ComplianceStatusPageComponent, TranslateModule.forRoot()],
      providers: [
        provideRouter([]),
        {provide: ComplianceStatusService, useValue: {getSets: vi.fn(() => of({success: true, message: '', model: []}))}},
        {provide: ComplianceLogbookStatusService, useValue: {getLogbooks, getEntries: vi.fn()}},
        {provide: MatDialog, useValue: {open: vi.fn()}},
      ],
    });
    TestBed.inject(ComplianceFeatureFlagsStore).logbooks.set(logbooks);
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceStatusPageComponent);
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  const q = (selector: string): HTMLElement | null => fixture.nativeElement.querySelector(selector);

  it('flag off: no logbook packs and nothing read', () => {
    render(false);

    expect(q('#complianceLogbookStatus')).toBeNull();
    expect(getLogbooks).not.toHaveBeenCalled();
  });

  it('flag on: the packs sit below the sets, read for the page\'s period', () => {
    render(true);

    expect(q('.table-scroll #complianceStatusTable + app-compliance-logbook-status-panel #complianceLogbookStatus'))
      .not.toBeNull();
    const component = fixture.componentInstance;
    expect(getLogbooks).toHaveBeenCalledWith(component.from, component.to);
    expect(q('#complianceLogbookStatusToggle-7')!.textContent!.trim()).toBe('Logbog · Skadedyr · udfyldes ved behov');
  });
});
