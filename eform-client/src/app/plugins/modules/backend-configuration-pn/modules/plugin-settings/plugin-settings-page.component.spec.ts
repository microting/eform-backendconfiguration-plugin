import {describe, it, expect, beforeEach, vi} from 'vitest';
import type {Mock} from 'vitest';
import {Overlay} from '@angular/cdk/overlay';
import {HttpErrorResponse} from '@angular/common/http';
import {DestroyRef, EventEmitter, Injector, runInInjectionContext} from '@angular/core';
import {MatDialog} from '@angular/material/dialog';
import {MatSlideToggleChange} from '@angular/material/slide-toggle';
import {Store} from '@ngrx/store';
import {TranslateService} from '@ngx-translate/core';
import {BehaviorSubject, EMPTY, Subject, of, throwError} from 'rxjs';
import {loadAppMenu} from 'src/app/state';
import {ComplianceModuleService} from '../compliance-module/compliance-module.service';
import {BackendConfigurationPluginSettingsPageComponent} from './plugin-settings-page.component';

describe('BackendConfigurationPluginSettingsPageComponent', () => {
  let isFirstUser$: BehaviorSubject<boolean>;
  let moduleService: {getStatus: Mock; setStatus: Mock; setLogbooks: Mock};
  let dispatch: Mock;
  let dialogOpen: Mock;

  const status = (enabled: boolean, logbooksEnabled = false) => of({success: true, model: {enabled, logbooksEnabled}});

  /** A toggle change asking for `checked`, with a source the page resets to the stored state. */
  function toggle(checked: boolean): MatSlideToggleChange {
    return {checked, source: {checked}} as unknown as MatSlideToggleChange;
  }

  /** Makes the next dialog a confirm whose "Switch off" button is `confirmed` and whose closing is `closed`. */
  function mockConfirmDialog() {
    const confirmed = new EventEmitter<unknown>();
    const closed = new Subject<unknown>();
    const ref = {componentInstance: {delete: confirmed}, close: vi.fn(), afterClosed: () => closed};
    dialogOpen.mockReturnValue(ref);
    return {confirmed, closed, ref};
  }

  function build(): BackendConfigurationPluginSettingsPageComponent {
    const injector = Injector.create({
      providers: [
        {provide: Store, useValue: {select: vi.fn().mockReturnValue(isFirstUser$), dispatch}},
        {provide: ComplianceModuleService, useValue: moduleService},
        {provide: MatDialog, useValue: {open: dialogOpen}},
        {provide: Overlay, useValue: {scrollStrategies: {reposition: () => ({})}}},
        {provide: TranslateService, useValue: {instant: (key: string) => key}},
        {provide: DestroyRef, useValue: {onDestroy: vi.fn()}},
      ],
    });
    const page = runInInjectionContext(injector, () => new BackendConfigurationPluginSettingsPageComponent());
    page.ngOnInit();
    return page;
  }

  beforeEach(() => {
    isFirstUser$ = new BehaviorSubject(true);
    dispatch = vi.fn();
    dialogOpen = vi.fn();
    moduleService = {
      getStatus: vi.fn().mockReturnValue(status(false)),
      setStatus: vi.fn().mockReturnValue(of({success: true})),
      setLogbooks: vi.fn().mockReturnValue(of({success: true})),
    };
  });

  it('reads the module status and lets the first user switch', () => {
    const page = build();

    expect(moduleService.getStatus).toHaveBeenCalledTimes(1);
    expect(page.loaded).toBe(true);
    expect(page.enabled).toBe(false);
    expect(page.canSwitch).toBe(true);
  });

  it('shows the state read only to an admin who is not the first user', () => {
    isFirstUser$.next(false);
    const page = build();

    expect(page.canSwitch).toBe(false);
    const change = toggle(true);
    page.onToggle(change);

    expect(moduleService.setStatus).not.toHaveBeenCalled();
    expect(change.source.checked).toBe(false);
  });

  it('switches on without asking, then reloads the host menu', () => {
    const page = build();
    const change = toggle(true);

    page.onToggle(change);

    expect(dialogOpen).not.toHaveBeenCalled();
    expect(change.source.checked).toBe(false);
    expect(moduleService.setStatus).toHaveBeenCalledWith(true);
    expect(page.enabled).toBe(true);
    expect(page.outcome).toBe('switchedOn');
    expect(page.busy).toBe(false);
    expect(dispatch).toHaveBeenCalledWith(loadAppMenu());
  });

  it('shows progress while the switch is in flight', () => {
    const answer = new Subject<{success: boolean}>();
    moduleService.setStatus.mockReturnValue(answer);
    const page = build();

    page.onToggle(toggle(true));
    expect(page.busy).toBe(true);
    expect(page.switchingTo).toBe(true);
    expect(page.canSwitch).toBe(false);

    answer.next({success: true});
    answer.complete();
    expect(page.busy).toBe(false);
    expect(page.switchingTo).toBeNull();
  });

  it('asks before switching off and does nothing when the user cancels', () => {
    moduleService.getStatus.mockReturnValue(status(true));
    const page = build();
    const {closed} = mockConfirmDialog();

    const change = toggle(false);
    page.onToggle(change);
    expect(dialogOpen).toHaveBeenCalledTimes(1);
    expect(change.source.checked).toBe(true);

    closed.next(undefined);
    expect(moduleService.setStatus).not.toHaveBeenCalled();
    expect(page.enabled).toBe(true);
  });

  it('switches off once confirmed and reloads the host menu', () => {
    moduleService.getStatus.mockReturnValue(status(true));
    const page = build();
    const {confirmed, ref} = mockConfirmDialog();

    page.onToggle(toggle(false));
    confirmed.emit();

    expect(ref.close).toHaveBeenCalled();
    expect(moduleService.setStatus).toHaveBeenCalledWith(false);
    expect(page.enabled).toBe(false);
    expect(page.outcome).toBe('switchedOff');
    expect(dispatch).toHaveBeenCalledWith(loadAppMenu());
  });

  it('shows the server message of a refused switch and reads the state back', () => {
    const page = build();
    moduleService.setStatus.mockReturnValue(of({success: false, message: 'The compliance module is on, but its activation step X failed.'}));
    moduleService.getStatus.mockReturnValue(status(true));

    page.onToggle(toggle(true));

    expect(page.outcome).toBe('failed');
    expect(page.failureMessage).toBe('The compliance module is on, but its activation step X failed.');
    expect(moduleService.getStatus).toHaveBeenCalledTimes(2);
    expect(page.enabled).toBe(true);
    expect(dispatch).not.toHaveBeenCalled();
  });

  it('names the first-user rule when the server answers 403', () => {
    const page = build();
    moduleService.setStatus.mockReturnValue(throwError(() => new HttpErrorResponse({status: 403})));

    page.onToggle(toggle(true));

    expect(page.outcome).toBe('forbidden');
    expect(page.enabled).toBe(false);
    expect(page.busy).toBe(false);
  });

  it('reports a failed switch on any other error', () => {
    const page = build();
    moduleService.setStatus.mockReturnValue(throwError(() => new HttpErrorResponse({status: 500})));

    page.onToggle(toggle(true));

    expect(page.outcome).toBe('failed');
    expect(page.failureMessage).toBe('');
  });

  it('offers no switch when the status cannot be read', () => {
    moduleService.getStatus.mockReturnValue(throwError(() => new Error('offline')));
    const page = build();

    expect(page.loadFailed).toBe(true);
    expect(page.canSwitch).toBe(false);
    page.onToggle(toggle(true));
    expect(moduleService.setStatus).not.toHaveBeenCalled();
  });

  it('settles a switch the host interceptor ends without an answer as failed', () => {
    const page = build();
    moduleService.setStatus.mockReturnValue(EMPTY);

    page.onToggle(toggle(true));

    expect(page.outcome).toBe('failed');
    expect(page.busy).toBe(false);
    expect(moduleService.getStatus).toHaveBeenCalledTimes(2);
  });

  it('says the status could not be read when the host interceptor ends the read without an answer', () => {
    moduleService.getStatus.mockReturnValue(EMPTY);
    const page = build();

    expect(page.loadFailed).toBe(true);
    expect(page.canSwitch).toBe(false);
  });

  describe('the Logbøger switch', () => {
    it('reads the logbook switch and lets the first user switch it while the module is on', () => {
      moduleService.getStatus.mockReturnValue(status(true, true));
      const page = build();

      expect(page.logbooksEnabled).toBe(true);
      expect(page.canSwitchLogbooks).toBe(true);
    });

    it('is disabled while the module is off and sends nothing', () => {
      const page = build();
      const change = toggle(true);

      expect(page.canSwitchLogbooks).toBe(false);
      page.onLogbooksToggle(change);

      expect(moduleService.setLogbooks).not.toHaveBeenCalled();
      expect(change.source.checked).toBe(false);
    });

    it('is read only to an admin who is not the first user', () => {
      isFirstUser$.next(false);
      moduleService.getStatus.mockReturnValue(status(true));
      const page = build();

      expect(page.canSwitchLogbooks).toBe(false);
      page.onLogbooksToggle(toggle(true));
      expect(moduleService.setLogbooks).not.toHaveBeenCalled();
    });

    it('switches on and off without asking and leaves the module and the menu alone', () => {
      moduleService.getStatus.mockReturnValue(status(true));
      const page = build();

      const on = toggle(true);
      page.onLogbooksToggle(on);
      expect(on.source.checked).toBe(false);
      expect(moduleService.setLogbooks).toHaveBeenCalledWith(true);
      expect(page.logbooksEnabled).toBe(true);
      expect(page.outcome).toBe('logbooksOn');

      page.onLogbooksToggle(toggle(false));
      expect(moduleService.setLogbooks).toHaveBeenLastCalledWith(false);
      expect(page.logbooksEnabled).toBe(false);
      expect(page.outcome).toBe('logbooksOff');

      expect(dialogOpen).not.toHaveBeenCalled();
      expect(moduleService.setStatus).not.toHaveBeenCalled();
      expect(page.enabled).toBe(true);
      expect(dispatch).not.toHaveBeenCalled();
    });

    it('blocks both switches while the logbook switch is in flight', () => {
      const answer = new Subject<{success: boolean}>();
      moduleService.setLogbooks.mockReturnValue(answer);
      moduleService.getStatus.mockReturnValue(status(true));
      const page = build();

      page.onLogbooksToggle(toggle(true));
      expect(page.busy).toBe(true);
      expect(page.canSwitch).toBe(false);
      expect(page.canSwitchLogbooks).toBe(false);
      expect(page.switchingTo).toBeNull();

      answer.next({success: true});
      answer.complete();
      expect(page.busy).toBe(false);
      expect(page.canSwitchLogbooks).toBe(true);
    });

    it('names the first-user rule when the server answers 403', () => {
      moduleService.getStatus.mockReturnValue(status(true));
      const page = build();
      moduleService.setLogbooks.mockReturnValue(throwError(() => new HttpErrorResponse({status: 403})));

      page.onLogbooksToggle(toggle(true));

      expect(page.outcome).toBe('forbidden');
      expect(page.logbooksEnabled).toBe(false);
      expect(page.busy).toBe(false);
    });

    it('shows the server message of a refused switch and reads the state back', () => {
      moduleService.getStatus.mockReturnValue(status(true));
      const page = build();
      moduleService.setLogbooks.mockReturnValue(of({success: false, message: 'Writing the logbook switch failed; try again.'}));

      page.onLogbooksToggle(toggle(true));

      expect(page.outcome).toBe('failed');
      expect(page.failureMessage).toBe('Writing the logbook switch failed; try again.');
      expect(moduleService.getStatus).toHaveBeenCalledTimes(2);
      expect(page.logbooksEnabled).toBe(false);
    });

    it('settles a switch the host interceptor ends without an answer as failed', () => {
      moduleService.getStatus.mockReturnValue(status(true));
      const page = build();
      moduleService.setLogbooks.mockReturnValue(EMPTY);

      page.onLogbooksToggle(toggle(true));

      expect(page.outcome).toBe('failed');
      expect(page.busy).toBe(false);
    });

    it('shows logbooks off while the module is off, and the module on again reads the earlier state back', () => {
      moduleService.getStatus.mockReturnValue(status(true, true));
      const page = build();
      const {confirmed} = mockConfirmDialog();

      page.onToggle(toggle(false));
      confirmed.emit();
      expect(page.enabled).toBe(false);
      expect(page.logbooksEnabled).toBe(false);
      expect(page.canSwitchLogbooks).toBe(false);
      expect(moduleService.setLogbooks).not.toHaveBeenCalled();

      page.onToggle(toggle(true));
      expect(page.enabled).toBe(true);
      expect(page.logbooksEnabled).toBe(true);
      expect(page.canSwitchLogbooks).toBe(true);
    });
  });
});
