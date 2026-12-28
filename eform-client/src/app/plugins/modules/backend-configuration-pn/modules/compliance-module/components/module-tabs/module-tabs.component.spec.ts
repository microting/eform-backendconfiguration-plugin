import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {Router} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {routes} from '../../compliance-module.routing';
import {COMPLIANCE_MODULE_URL, ComplianceModuleTabsComponent} from './module-tabs.component';

describe('ComplianceModuleTabsComponent', () => {
  let fixture: ComponentFixture<ComplianceModuleTabsComponent>;
  let router: {navigate: ReturnType<typeof vi.fn>; url: string};
  const links = () => Array.from(fixture.nativeElement.querySelectorAll('#complianceModuleTabs a')) as HTMLAnchorElement[];
  const tabLink = (tab: string) => fixture.nativeElement.querySelector(`#complianceModuleTab-${tab}`) as HTMLAnchorElement;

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

  it('shows only the five tabs of Egenkontrol, each with its icon', () => {
    expect(links().map(a => a.querySelector('.compliance-module-tab__label')!.textContent!.trim()))
      .toEqual(['Program', 'Planlægning', 'Kalender', 'Status', 'Rapporter']);
    expect(links().map(a => a.querySelector('mat-icon')!.textContent!.trim()))
      .toEqual(['tune', 'event_note', 'calendar_month', 'account_tree', 'description']);
    expect(links().map(a => a.id)).toEqual([
      'complianceModuleTab-program', 'complianceModuleTab-planning', 'complianceModuleTab-calendar',
      'complianceModuleTab-status', 'complianceModuleTab-reports',
    ]);
    for (const gone of ['templates', 'areas', 'workers', 'properties']) {
      expect(tabLink(gone), gone).toBeNull();
    }
  });

  it('renders underlined Material tab links, not filled chips, and marks the active one', () => {
    const nav = fixture.nativeElement.querySelector('#complianceModuleTabs') as HTMLElement;
    expect(nav.classList).toContain('mat-mdc-tab-nav-bar');
    expect(links().every(a => a.classList.contains('mat-mdc-tab-link'))).toBe(true);
    expect(links().some(a => a.classList.contains('tab') || a.classList.contains('tab--active'))).toBe(false);
    expect(links().map(a => a.classList.contains('mdc-tab--active'))).toEqual([true, false, false, false, false]);
    expect(links().map(a => a.getAttribute('aria-selected'))).toEqual(['true', 'false', 'false', 'false', 'false']);
    expect(nav.getAttribute('aria-label')).toBe('Egenkontrol');

    fixture.componentRef.setInput('active', 'status');
    detectChanges(fixture);
    expect(links().map(a => a.classList.contains('mdc-tab--active'))).toEqual([false, false, false, true, false]);
  });

  it('navigates through the router on click', () => {
    tabLink('planning').click();
    tabLink('calendar').click();
    tabLink('reports').click();
    expect(router.navigate.mock.calls).toEqual([
      [[`${COMPLIANCE_MODULE_URL}/planning`]],
      [[`${COMPLIANCE_MODULE_URL}/calendar`]],
      [[`${COMPLIANCE_MODULE_URL}/reports`]],
    ]);
  });

  it('carries the page\'s property to "Planlægning" only', () => {
    fixture.componentRef.setInput('propertyId', 12);
    detectChanges(fixture);
    expect(tabLink('planning').getAttribute('href')).toBe(`${COMPLIANCE_MODULE_URL}/planning?propertyId=12`);
    expect(tabLink('calendar').getAttribute('href')).toBe(`${COMPLIANCE_MODULE_URL}/calendar`);
    expect(tabLink('status').getAttribute('href')).toBe(`${COMPLIANCE_MODULE_URL}/status`);

    tabLink('planning').click();
    tabLink('status').click();
    expect(router.navigate.mock.calls).toEqual([
      [[`${COMPLIANCE_MODULE_URL}/planning`], {queryParams: {propertyId: 12}}],
      [[`${COMPLIANCE_MODULE_URL}/status`]],
    ]);
  });

  it('links every tab to a page route of its own, not a redirect', () => {
    for (const {tab} of fixture.componentInstance.tabs) {
      const route = routes[0].children!.find(r => r.path === tab);
      expect(route?.component ?? route?.loadComponent, tab).toBeDefined();
      expect(route?.redirectTo, tab).toBeUndefined();
      expect(tabLink(tab).getAttribute('href'), tab).toBe(`${COMPLIANCE_MODULE_URL}/${tab}`);
    }
  });

  describe('clicking the active tab', () => {
    beforeEach(() => {
      fixture.componentRef.setInput('active', 'calendar');
      detectChanges(fixture);
    });

    it('goes from one property\'s calendar back to "Kalender"', () => {
      router.url = `${COMPLIANCE_MODULE_URL}/calendar/7?x=1#top`;
      tabLink('calendar').click();
      expect(router.navigate.mock.calls).toEqual([[[`${COMPLIANCE_MODULE_URL}/calendar`]]]);
    });

    it('does nothing on the tab\'s own page, whatever its query string, fragment or trailing slash', () => {
      for (const url of [
        `${COMPLIANCE_MODULE_URL}/calendar`,
        `${COMPLIANCE_MODULE_URL}/calendar?page=2`,
        `${COMPLIANCE_MODULE_URL}/calendar#list`,
        `${COMPLIANCE_MODULE_URL}/calendar/`,
      ]) {
        router.url = url;
        tabLink('calendar').click();
      }
      expect(router.navigate).not.toHaveBeenCalled();
    });

    it('does nothing on each tab\'s own page', () => {
      for (const {tab} of fixture.componentInstance.tabs) {
        fixture.componentRef.setInput('active', tab);
        detectChanges(fixture);
        router.url = `${COMPLIANCE_MODULE_URL}/${tab}`;
        tabLink(tab).click();
      }
      expect(router.navigate).not.toHaveBeenCalled();
    });

    it('treats a path that only starts with the tab\'s path as another page', () => {
      router.url = `${COMPLIANCE_MODULE_URL}/calendarx`;
      tabLink('calendar').click();
      expect(router.navigate.mock.calls).toEqual([[[`${COMPLIANCE_MODULE_URL}/calendar`]]]);
    });
  });
});
