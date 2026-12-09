import {describe, it, expect, afterEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {HttpErrorResponse} from '@angular/common/http';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {Overlay} from '@angular/cdk/overlay';
import {NoopAnimationsModule} from '@angular/platform-browser/animations';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Observable, Subject, of, throwError} from 'rxjs';
import {AdhocRuleModel} from '../../../../models';
import {BackendConfigurationPnAdhocService, BackendConfigurationPnWorkerTagsService} from '../../../../services';
import {detectChanges} from '../../../../testing/detect-changes';
import {ActivatedRoute, Router} from '@angular/router';
import {AdhocRuleEnableModalComponent} from '../adhoc-rule-enable-modal/adhoc-rule-enable-modal.component';
import {AdhocRulesComponent} from './adhoc-rules.component';

const GROUPS = [{id: 7, name: 'Teknik'}, {id: 9, name: 'Staldfolk'}];

const rule = (over: Partial<AdhocRuleModel> = {}): AdhocRuleModel =>
  ({key: 'submit_only', enabled: false, appliesToAll: true, groupIds: [], oldClientInstalls30d: 0, ...over});

describe('AdhocRulesComponent', () => {
  let fixture: ComponentFixture<AdhocRulesComponent>;
  let component: AdhocRulesComponent;
  let adhoc: {getRules: Mock; updateSubmitOnlyRule: Mock};
  let workerTags: {getWorkerTags: Mock};
  let dialog: {open: Mock};
  let router: {navigate: Mock};
  const route = {snapshot: {}};

  function render(
    getRules: Observable<any> = of({success: true, model: rule()}),
    groups: Observable<any> = of({success: true, model: GROUPS}),
  ): void {
    adhoc = {
      getRules: vi.fn().mockReturnValue(getRules),
      updateSubmitOnlyRule: vi.fn().mockImplementation((m) => of({success: true, model: rule({...m, oldClientInstalls30d: 0})})),
    };
    workerTags = {getWorkerTags: vi.fn().mockReturnValue(groups)};
    dialog = {open: vi.fn().mockReturnValue({afterClosed: () => of(false)})};
    router = {navigate: vi.fn().mockResolvedValue(true)};
    TestBed.configureTestingModule({
      imports: [AdhocRulesComponent, NoopAnimationsModule, TranslateModule.forRoot()],
      providers: [
        {provide: BackendConfigurationPnAdhocService, useValue: adhoc},
        {provide: BackendConfigurationPnWorkerTagsService, useValue: workerTags},
        {provide: Router, useValue: router},
        {provide: ActivatedRoute, useValue: route},
        {provide: MatDialog, useValue: dialog},
        {provide: Overlay, useValue: {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', {'Group {{id}}': 'Gruppe {{id}}', 'All employees': 'Alle medarbejdere'});
    translate.use('da');
    fixture = TestBed.createComponent(AdhocRulesComponent);
    component = fixture.componentInstance;
    detectChanges(fixture);
  }

  const el = (): HTMLElement => fixture.nativeElement;
  const q = <T extends Element = HTMLElement>(sel: string): T => el().querySelector(sel) as T;
  const toggleButton = (): HTMLButtonElement => q('#adhocRuleSubmitOnlyToggle button[role="switch"]');
  const clickToggle = (): void => {
    toggleButton().click();
    detectChanges(fixture);
  };
  const click = (sel: string): void => {
    q<HTMLButtonElement>(sel).click();
    detectChanges(fixture);
  };
  const lastPut = () => adhoc.updateSubmitOnlyRule.mock.lastCall[0];

  afterEach(() => fixture?.destroy());

  describe('loading', () => {
    it('loads_ruleAndGroups_rendersCardSwitchChipsMeaningAndDisabledNewRule', () => {
      render();

      expect(adhoc.getRules).toHaveBeenCalledTimes(1);
      expect(workerTags.getWorkerTags).toHaveBeenCalledWith();
      expect(q('#adhocRules .adhoc-rules__intro')).not.toBeNull();
      expect(q('#adhocRuleSubmitOnly h3')).not.toBeNull();
      expect(toggleButton().getAttribute('aria-checked')).toBe('false');
      expect(q('#adhocRuleEveryone').classList).toContain('chip-selected');
      expect(q('#adhocRuleEveryone').getAttribute('aria-pressed')).toBe('true');
      expect(q('#adhocRuleEveryone').textContent).toContain('check');
      expect(q('#adhocRuleGroup-7').textContent).toContain('Teknik');
      expect(q('#adhocRuleGroup-9').classList).not.toContain('chip-selected');
      expect(el().querySelectorAll('#adhocRuleMeaning li').length).toBe(3);
      expect(q('#adhocRuleMeaning').classList).toContain('alert--info');
      expect(q<HTMLButtonElement>('#adhocNewRuleBtn').disabled).toBe(true);
      expect(q('#adhocRulesError')).toBeNull();
    });

    it('loadFailure_showsError', () => {
      render(of({success: false, message: 'nope'}));
      expect(q('#adhocRulesError')).not.toBeNull();
      expect(q('#adhocRuleSubmitOnly')).toBeNull();
    });

    it('a network failure shows the error too', () => {
      render(throwError(() => new HttpErrorResponse({status: 500})));
      expect(q('#adhocRulesError')).not.toBeNull();
      expect(router.navigate).not.toHaveBeenCalled();
    });

    it('get403_goesBackToTheList', () => {
      render(throwError(() => new HttpErrorResponse({status: 403})));
      expect(router.navigate).toHaveBeenCalledWith(['..'], {relativeTo: route});
    });

    it('renders nothing but the intro while loading', () => {
      render(new Subject<any>());
      expect(q('#adhocRuleSubmitOnly')).toBeNull();
      expect(q('#adhocRulesError')).toBeNull();
      expect(q('#adhocNewRuleBtn')).toBeNull();
    });
  });

  describe('switch and confirm (P10)', () => {
    it('enable_noOldClients_putsEnabledTrue_withoutDialog', () => {
      render();
      clickToggle();

      expect(dialog.open).not.toHaveBeenCalled();
      expect(lastPut()).toEqual({enabled: true, appliesToAll: true, groupIds: []});
      expect(toggleButton().getAttribute('aria-checked')).toBe('true');
    });

    it('enable_withOldClients_opensDialogNamingTheCount_confirm_puts', () => {
      render(of({success: true, model: rule({oldClientInstalls30d: 2})}));
      dialog.open.mockReturnValue({afterClosed: () => of(true)});
      clickToggle();

      expect(dialog.open).toHaveBeenCalledTimes(1);
      expect(dialog.open.mock.lastCall[0]).toBe(AdhocRuleEnableModalComponent);
      expect(dialog.open.mock.lastCall[1].data).toEqual({oldClientInstalls30d: 2});
      expect(lastPut()).toEqual({enabled: true, appliesToAll: true, groupIds: []});
    });

    it('enable_withOldClients_cancel_sendsNothing_andSwitchStaysOff', () => {
      render(of({success: true, model: rule({appliesToAll: false, groupIds: [7], oldClientInstalls30d: 1})}));
      clickToggle();

      expect(dialog.open).toHaveBeenCalledTimes(1);
      expect(adhoc.updateSubmitOnlyRule).not.toHaveBeenCalled();
      expect(toggleButton().getAttribute('aria-checked')).toBe('false');
      expect(q('#adhocRuleGroup-7').classList).toContain('chip-selected');
      expect(q('#adhocRuleEveryone').classList).not.toContain('chip-selected');
    });

    it('disable_neverAsks', () => {
      render(of({success: true, model: rule({enabled: true, oldClientInstalls30d: 5})}));
      expect(toggleButton().getAttribute('aria-checked')).toBe('true');
      clickToggle();

      expect(dialog.open).not.toHaveBeenCalled();
      expect(lastPut()).toEqual({enabled: false, appliesToAll: true, groupIds: []});
    });
  });

  describe('scope (P4, P5)', () => {
    it('everyone_clearsGroups', () => {
      render(of({success: true, model: rule({enabled: true, appliesToAll: false, groupIds: [7, 9]})}));
      click('#adhocRuleEveryone');
      expect(lastPut()).toEqual({enabled: true, appliesToAll: true, groupIds: []});
    });

    it('selectingAGroup_clearsEveryone', () => {
      render();
      click('#adhocRuleGroup-7');
      expect(lastPut()).toEqual({enabled: false, appliesToAll: false, groupIds: [7]});
      expect(q('#adhocRuleEveryone').classList).not.toContain('chip-selected');
      expect(q('#adhocRuleGroup-7').classList).toContain('chip-selected');
      expect(q('#adhocRuleGroup-7').getAttribute('aria-pressed')).toBe('true');
    });

    it('a second group is added to the first', () => {
      render(of({success: true, model: rule({appliesToAll: false, groupIds: [7]})}));
      click('#adhocRuleGroup-9');
      expect(lastPut()).toEqual({enabled: false, appliesToAll: false, groupIds: [7, 9]});
    });

    it('removingTheLastGroup_fallsBackToEveryone', () => {
      render(of({success: true, model: rule({enabled: true, appliesToAll: false, groupIds: [7]})}));
      click('#adhocRuleGroup-7');
      expect(lastPut()).toEqual({enabled: true, appliesToAll: true, groupIds: []});
      expect(q('#adhocRuleEveryone').classList).toContain('chip-selected');
    });

    it('clickingEveryoneWhenOn_sendsNothing', () => {
      render();
      click('#adhocRuleEveryone');
      expect(adhoc.updateSubmitOnlyRule).not.toHaveBeenCalled();
    });

    it('unknownRuleGroup_isShownAndRemovable', () => {
      render(of({success: true, model: rule({appliesToAll: false, groupIds: [7, 42]})}));
      expect(q('#adhocRuleGroup-42').textContent).toContain('Gruppe 42');
      expect(q('#adhocRuleGroup-42').classList).toContain('chip-selected');

      click('#adhocRuleGroup-42');
      expect(lastPut()).toEqual({enabled: false, appliesToAll: false, groupIds: [7]});
      expect(q('#adhocRuleGroup-42')).toBeNull();
    });

    it('appliesToAll true + stored groupIds -> chips unselected, enabled', () => {
      render(of({success: true, model: rule({enabled: true, appliesToAll: true, groupIds: [7, 9]})}));
      expect(q('#adhocRuleEveryone').getAttribute('aria-pressed')).toBe('true');
      for (const id of [7, 9]) {
        const chip = q<HTMLButtonElement>(`#adhocRuleGroup-${id}`);
        expect(chip.classList).not.toContain('chip-selected');
        expect(chip.getAttribute('aria-pressed')).toBe('false');
        expect(chip.textContent).not.toContain('check');
        expect(chip.disabled).toBe(false);
        expect(chip.getAttribute('aria-disabled')).toBe('false');
      }
    });

    it('groups of an "everyone" rule are not shown as selected', () => {
      render(of({success: true, model: rule({appliesToAll: true, groupIds: [7]})}));
      expect(q('#adhocRuleGroup-7').classList).not.toContain('chip-selected');
      click('#adhocRuleGroup-7');
      expect(lastPut()).toEqual({enabled: false, appliesToAll: false, groupIds: [7]});
    });
  });

  describe('save failures and concurrency (P3)', () => {
    it('save_success_showsServerModel', () => {
      render();
      adhoc.updateSubmitOnlyRule.mockReturnValue(of({success: true, model: rule({appliesToAll: false, groupIds: [9]})}));
      click('#adhocRuleGroup-7');

      expect(q('#adhocRuleGroup-9').classList).toContain('chip-selected');
      expect(q('#adhocRuleGroup-7').classList).not.toContain('chip-selected');
    });

    it('save_refused_reloadsServerState', () => {
      render();
      adhoc.updateSubmitOnlyRule.mockReturnValue(of({success: false, message: 'Only leaders'}));
      clickToggle();

      expect(adhoc.getRules).toHaveBeenCalledTimes(2);
      expect(toggleButton().getAttribute('aria-checked')).toBe('false');
      expect(component.saving).toBe(false);
    });

    it('a network failure reloads too', () => {
      render();
      adhoc.updateSubmitOnlyRule.mockReturnValue(throwError(() => new HttpErrorResponse({status: 500})));
      click('#adhocRuleGroup-7');

      expect(adhoc.getRules).toHaveBeenCalledTimes(2);
      expect(q('#adhocRuleEveryone').classList).toContain('chip-selected');
      expect(router.navigate).not.toHaveBeenCalled();
    });

    it('save_403_goesBackToTheList', () => {
      render();
      adhoc.updateSubmitOnlyRule.mockReturnValue(throwError(() => new HttpErrorResponse({status: 403})));
      clickToggle();

      expect(router.navigate).toHaveBeenCalledWith(['..'], {relativeTo: route});
      expect(component.saving).toBe(false);
    });

    it('save fails and the reload fails too: the switch shows the stored rule again', () => {
      render();
      adhoc.updateSubmitOnlyRule.mockReturnValue(throwError(() => new HttpErrorResponse({status: 500})));
      adhoc.getRules.mockReturnValue(throwError(() => new HttpErrorResponse({status: 500})));
      clickToggle();

      expect(adhoc.getRules).toHaveBeenCalledTimes(2);
      expect(toggleButton().getAttribute('aria-checked')).toBe('false');
      expect(q('#adhocRulesError')).not.toBeNull();
    });

    it('controlsDisabledWhileSaving', () => {
      render();
      const reply = new Subject<any>();
      adhoc.updateSubmitOnlyRule.mockReturnValue(reply);
      click('#adhocRuleGroup-7');

      expect(component.saving).toBe(true);
      // Chips keep their look (no native disabled), are aria-disabled and ignore clicks.
      expect(q<HTMLButtonElement>('#adhocRuleEveryone').disabled).toBe(false);
      expect(q('#adhocRuleEveryone').getAttribute('aria-disabled')).toBe('true');
      expect(q('#adhocRuleGroup-9').getAttribute('aria-disabled')).toBe('true');
      expect(q('#adhocRuleScope').getAttribute('aria-busy')).toBe('true');
      expect(toggleButton().disabled).toBe(true);
      click('#adhocRuleGroup-9');
      click('#adhocRuleEveryone');
      expect(adhoc.updateSubmitOnlyRule).toHaveBeenCalledTimes(1);

      reply.next({success: true, model: rule({appliesToAll: false, groupIds: [7]})});
      reply.complete();
      detectChanges(fixture);
      expect(component.saving).toBe(false);
      expect(q('#adhocRuleEveryone').getAttribute('aria-disabled')).toBe('false');
    });
  });
});
