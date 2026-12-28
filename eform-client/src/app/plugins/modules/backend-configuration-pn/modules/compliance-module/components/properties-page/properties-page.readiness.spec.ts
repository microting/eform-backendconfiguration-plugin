import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {Router} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {PropertyOverviewRow} from '../../models/compliance-properties.models';
import {CompliancePropertiesService} from '../../services/compliance-properties.service';
import {CompliancePropertiesPageComponent} from './properties-page.component';

function row(id: number, readyCount?: number, readyTotal?: number): PropertyOverviewRow {
  return {id, name: `Ejendom ${id}`, address: null, street: null, zipCode: null, city: null, chr: null, cvr: null,
    ownerName: null, openTypedAreaCount: 0, typeColours: [], readyCount, readyTotal};
}

/** "Klar til drift" (N5): the tag after the name, "n af m" or "Klar". */
describe('CompliancePropertiesPageComponent: Klar til drift tag', () => {
  let fixture: ComponentFixture<CompliancePropertiesPageComponent>;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [CompliancePropertiesPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: CompliancePropertiesService, useValue: {list: vi.fn(() => of({success: true, message: '', model: {
          total: 3, zipCodes: [], items: [row(1, 2, 5), row(2, 5, 5), row(3)]}}))}},
        {provide: MatDialog, useValue: {open: vi.fn()}},
        {provide: Router, useValue: {navigate: vi.fn()}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  it('shows "n af m" while something is missing, "Klar" when all is there, and nothing without readyTotal', async () => {
    fixture = TestBed.createComponent(CompliancePropertiesPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
    const el = fixture.nativeElement as HTMLElement;
    const tag = (i: number) => el.querySelector(`#compliancePropertyReady-${i}`);

    expect(tag(0)?.textContent?.trim()).toBe('2 af 5');
    expect(tag(0)?.classList.contains('badge-warning')).toBe(true);
    expect(tag(1)?.textContent?.trim()).toBe('Klar');
    expect(tag(1)?.classList.contains('badge-success')).toBe(true);
    expect(tag(2)).toBeNull();
    expect(el.querySelector('#compliancePropertyName-0')?.textContent?.trim()).toBe('Ejendom 1');
  });
});
