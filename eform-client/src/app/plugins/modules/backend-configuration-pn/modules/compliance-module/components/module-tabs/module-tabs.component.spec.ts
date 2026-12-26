import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {Router} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {COMPLIANCE_MODULE_URL, ComplianceModuleTabsComponent} from './module-tabs.component';

describe('ComplianceModuleTabsComponent', () => {
  let fixture: ComponentFixture<ComplianceModuleTabsComponent>;
  let router: {navigate: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    router = {navigate: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceModuleTabsComponent, TranslateModule.forRoot()],
      providers: [{provide: Router, useValue: router}],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceModuleTabsComponent);
    fixture.componentRef.setInput('active', 'program');
    detectChanges(fixture);
  });

  afterEach(() => fixture?.destroy());

  it('links "Skabeloner", "Program", "Planlægning", "Områder", "Kalender", "Status" and "Rapporter" and marks the active one', () => {
    const links = Array.from(fixture.nativeElement.querySelectorAll('a.tab')) as HTMLAnchorElement[];
    expect(links.map(a => a.textContent!.trim()))
      .toEqual(['Skabeloner', 'Program', 'Planlægning', 'Områder', 'Kalender', 'Status', 'Rapporter', 'Medarbejdere', 'Ejendomme']);
    expect(links.map(a => a.classList.contains('tab--active'))).toEqual([false, true, false, false, false, false, false, false, false]);

    links[0].click();
    links[1].click();
    links[2].click();
    links[3].click();
    expect(router.navigate.mock.calls).toEqual([
      [[`${COMPLIANCE_MODULE_URL}/templates`]],
      [[`${COMPLIANCE_MODULE_URL}/planning`]],
      [[`${COMPLIANCE_MODULE_URL}/areas`]],
    ]);
    expect(links[3].id).toBe('complianceModuleTab-areas');
  });

  it('carries the page\'s property to "Planlægning" and "Områder" only', () => {
    fixture.componentRef.setInput('propertyId', 12);
    detectChanges(fixture);
    const link = (tab: string) => fixture.nativeElement.querySelector(`#complianceModuleTab-${tab}`) as HTMLAnchorElement;
    expect(link('planning').getAttribute('href')).toBe(`${COMPLIANCE_MODULE_URL}/planning?propertyId=12`);
    expect(link('areas').getAttribute('href')).toBe(`${COMPLIANCE_MODULE_URL}/areas?propertyId=12`);
    expect(link('calendar').getAttribute('href')).toBe(`${COMPLIANCE_MODULE_URL}/calendar`);

    link('planning').click();
    link('areas').click();
    link('templates').click();
    expect(router.navigate.mock.calls).toEqual([
      [[`${COMPLIANCE_MODULE_URL}/planning`], {queryParams: {propertyId: 12}}],
      [[`${COMPLIANCE_MODULE_URL}/areas`], {queryParams: {propertyId: 12}}],
      [[`${COMPLIANCE_MODULE_URL}/templates`]],
    ]);
  });
});
