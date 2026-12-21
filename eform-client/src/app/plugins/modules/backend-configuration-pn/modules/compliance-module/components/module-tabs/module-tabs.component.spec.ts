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

  it('links "Skabeloner", "Program", "Planlægning", "Kalender", "Status" and "Rapporter" and marks the active one', () => {
    const links = Array.from(fixture.nativeElement.querySelectorAll('a.tab')) as HTMLAnchorElement[];
    expect(links.map(a => a.textContent!.trim())).toEqual(['Skabeloner', 'Program', 'Planlægning', 'Kalender', 'Status', 'Rapporter']);
    expect(links.map(a => a.classList.contains('tab--active'))).toEqual([false, true, false, false, false, false]);

    links[0].click();
    links[1].click();
    links[2].click();
    expect(router.navigate.mock.calls).toEqual([
      [[`${COMPLIANCE_MODULE_URL}/templates`]],
      [[`${COMPLIANCE_MODULE_URL}/planning`]],
    ]);
  });
});
