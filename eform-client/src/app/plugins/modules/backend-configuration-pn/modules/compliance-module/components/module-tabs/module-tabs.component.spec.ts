import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {Router} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {COMPLIANCE_MODULE_URL, ComplianceModuleTabsComponent} from './module-tabs.component';

describe('ComplianceModuleTabsComponent', () => {
  let fixture: ComponentFixture<ComplianceModuleTabsComponent>;
  let router: {navigate: ReturnType<typeof vi.fn>; url: string};

  beforeEach(() => {
    router = {navigate: vi.fn(), url: '/plugins/backend-configuration-pn/compliance-module/program'};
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

  describe('clicking the active tab', () => {
    const tabLink = (tab: string) => fixture.nativeElement.querySelector(`#complianceModuleTab-${tab}`) as HTMLAnchorElement;

    beforeEach(() => {
      fixture.componentRef.setInput('active', 'properties');
      detectChanges(fixture);
    });

    it('goes from "Ejendomme › Opsætning" back to the "Ejendomme" overview', () => {
      router.url = `${COMPLIANCE_MODULE_URL}/properties/setup`;
      tabLink('properties').click();
      expect(router.navigate.mock.calls).toEqual([[[`${COMPLIANCE_MODULE_URL}/properties`]]]);
    });

    it('goes from a property card back to the "Ejendomme" overview', () => {
      router.url = `${COMPLIANCE_MODULE_URL}/properties/12?tab=areas#top`;
      tabLink('properties').click();
      expect(router.navigate.mock.calls).toEqual([[[`${COMPLIANCE_MODULE_URL}/properties`]]]);
    });

    it('does nothing on the tab\'s own page, whatever its query string, fragment or trailing slash', () => {
      for (const url of [
        `${COMPLIANCE_MODULE_URL}/properties`,
        `${COMPLIANCE_MODULE_URL}/properties?page=2`,
        `${COMPLIANCE_MODULE_URL}/properties#list`,
        `${COMPLIANCE_MODULE_URL}/properties/`,
      ]) {
        router.url = url;
        tabLink('properties').click();
      }
      expect(router.navigate).not.toHaveBeenCalled();
    });

    it('treats a path that only starts with the tab\'s path as another page', () => {
      fixture.componentRef.setInput('active', 'calendar');
      detectChanges(fixture);
      router.url = `${COMPLIANCE_MODULE_URL}/calendar/7`;
      tabLink('calendar').click();
      router.url = `${COMPLIANCE_MODULE_URL}/calendarx`;
      tabLink('calendar').click();
      expect(router.navigate.mock.calls).toEqual([
        [[`${COMPLIANCE_MODULE_URL}/calendar`]],
        [[`${COMPLIANCE_MODULE_URL}/calendar`]],
      ]);
    });
  });
});
