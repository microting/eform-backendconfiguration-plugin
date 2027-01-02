import {Overlay} from '@angular/cdk/overlay';
import {HttpErrorResponse} from '@angular/common/http';
import {Component, DestroyRef, OnInit, inject} from '@angular/core';
import {takeUntilDestroyed} from '@angular/core/rxjs-interop';
import {MatCard, MatCardContent} from '@angular/material/card';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {MatProgressBar} from '@angular/material/progress-bar';
import {MatSlideToggle, MatSlideToggleChange} from '@angular/material/slide-toggle';
import {Store} from '@ngrx/store';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {Observable, defaultIfEmpty, filter, finalize, of} from 'rxjs';
import {OperationResult} from 'src/app/common/models';
import {EformNewSubheaderComponent} from 'src/app/common/modules/eform-shared/components';
import {loadAppMenu, selectCurrentUserIsFirstUser} from 'src/app/state';
import {confirmChemicalAction} from '../chemicals/helpers/chemical-discard-confirm';
import {ComplianceModuleService} from '../compliance-module/compliance-module.service';

/** What the last switch request ended in; null before the first one. */
export type PluginSettingsOutcome = 'switchedOn' | 'switchedOff' | 'logbooksOn' | 'logbooksOff' | 'failed' | 'forbidden';

/**
 * The plugin's settings page (/plugins/backend-configuration-pn/settings, linked from the host's Plugins page). It
 * holds two switches: "Compliance (ny)" for this tenant, and under it "Logbøger". Admins may open it; only the first
 * user may switch, the same rule as [FirstUserOnly] on PUT compliance-module/status and logbooks-switch (the host's
 * isFirstUser, read from the auth state). Switching the module off asks first, because it removes the module's menu
 * entry; after a module switch the host menu is reloaded, so the entry appears or goes without a page reload.
 * "Logbøger" can only be switched while the module is on.
 */
@Component({
  selector: 'app-backend-configuration-plugin-settings-page',
  imports: [TranslatePipe, MatCard, MatCardContent, MatIcon, MatProgressBar, MatSlideToggle, EformNewSubheaderComponent],
  templateUrl: './plugin-settings-page.component.html',
})
export class BackendConfigurationPluginSettingsPageComponent implements OnInit {
  private store = inject(Store);
  private moduleService = inject(ComplianceModuleService);
  private dialog = inject(MatDialog);
  private overlay = inject(Overlay);
  private translate = inject(TranslateService);
  private destroyRef = inject(DestroyRef);

  /** The module's state as the server last reported it. */
  enabled = false;
  /** The logbook switch as the server last reported it: on only while the module is on too. */
  logbooksEnabled = false;
  loaded = false;
  loadFailed = false;
  isFirstUser = false;
  /** The state being switched to while a switch request is in flight (switching on publishes a template: slow). */
  switchingTo: boolean | null = null;
  /** A logbook switch request or read-back is in flight (no progress panel: it is one row write). */
  switchingLogbooks = false;
  outcome: PluginSettingsOutcome | null = null;
  /** The server's message for a refused switch. */
  failureMessage = '';

  ngOnInit(): void {
    this.store.select(selectCurrentUserIsFirstUser)
      .pipe(takeUntilDestroyed(this.destroyRef))
      .subscribe((isFirstUser) => (this.isFirstUser = !!isFirstUser));
    this.loadStatus();
  }

  get busy(): boolean {
    return this.switchingTo !== null || this.switchingLogbooks;
  }

  get canSwitch(): boolean {
    return this.loaded && this.isFirstUser && !this.busy;
  }

  get canSwitchLogbooks(): boolean {
    return this.canSwitch && this.enabled;
  }

  onToggle(event: MatSlideToggleChange): void {
    const wanted = event.checked;
    // The toggle keeps showing the server's state until the server has accepted the change.
    event.source.checked = this.enabled;
    if (!this.canSwitch || wanted === this.enabled) {
      return;
    }
    (wanted ? of(true) : this.confirmSwitchOff())
      .pipe(filter(Boolean))
      .subscribe(() => this.switchTo(wanted));
  }

  onLogbooksToggle(event: MatSlideToggleChange): void {
    const wanted = event.checked;
    event.source.checked = this.logbooksEnabled;
    if (!this.canSwitchLogbooks || wanted === this.logbooksEnabled) {
      return;
    }
    this.switchingLogbooks = true;
    this.send(this.moduleService.setLogbooks(wanted), wanted ? 'logbooksOn' : 'logbooksOff',
      () => (this.logbooksEnabled = wanted), () => (this.switchingLogbooks = false));
  }

  private switchTo(enabled: boolean): void {
    this.switchingTo = enabled;
    this.send(this.moduleService.setStatus(enabled), enabled ? 'switchedOn' : 'switchedOff', () => {
      this.enabled = enabled;
      this.store.dispatch(loadAppMenu());
      // On again: read the kept logbook row back.
      if (enabled) {
        this.reloadLogbooks();
      } else {
        this.logbooksEnabled = false;
      }
    }, () => (this.switchingTo = null));
  }

  /** Sends a switch request and settles it as `succeeded` or as a failure; `settled` runs either way. */
  private send(request: Observable<OperationResult>, succeeded: PluginSettingsOutcome, onSuccess: () => void,
               settled: () => void): void {
    this.outcome = null;
    this.failureMessage = '';
    // The host's error interceptor ends some failures (5xx after its retries, 401) without next or error:
    // defaultIfEmpty turns that into a null answer, which settles as failed, so the page never goes quiet.
    request
      .pipe(defaultIfEmpty(null), finalize(settled))
      .subscribe({
        next: (result) => {
          if (result?.success) {
            onSuccess();
            this.outcome = succeeded;
          } else {
            this.outcome = 'failed';
            this.failureMessage = result?.message ?? '';
            // A refused switch can still have changed something ("on, but an activation step failed"): read it back.
            this.loadStatus();
          }
        },
        error: (error: HttpErrorResponse) => {
          this.outcome = error?.status === 403 ? 'forbidden' : 'failed';
          this.loadStatus();
        },
      });
  }

  /**
   * After the module is on again: only the logbook switch is read back; an unread one stays shown as off. The page
   * counts as busy until it is read, so a click cannot be overwritten by the late answer.
   */
  private reloadLogbooks(): void {
    this.switchingLogbooks = true;
    this.moduleService.getStatus().pipe(defaultIfEmpty(null), finalize(() => (this.switchingLogbooks = false))).subscribe({
      next: (result) => (this.logbooksEnabled = !!result?.success && !!result.model?.logbooksEnabled),
      error: () => (this.logbooksEnabled = false),
    });
  }

  private loadStatus(): void {
    const fail = () => {
      this.loaded = false;
      this.loadFailed = true;
    };
    this.moduleService.getStatus().pipe(defaultIfEmpty(null)).subscribe({
      next: (result) => {
        if (!result?.success) {
          fail();
          return;
        }
        this.loaded = true;
        this.loadFailed = false;
        this.enabled = !!result.model?.enabled;
        this.logbooksEnabled = !!result.model?.logbooksEnabled;
      },
      error: fail,
    });
  }

  /** The plugin's platform confirm (DeleteModalComponent). Emits once: true after "Switch off". */
  private confirmSwitchOff(): Observable<boolean> {
    const t = (key: string) => this.translate.instant(key);
    return confirmChemicalAction(this.dialog, this.overlay, {
      headerText: t('Plugin settings: Switch off Compliance (new)?'),
      fields: [{header: t('Plugin settings: Removes the menu entry'), text: t('Compliance module: Compliance (new)')}],
      discardText: t('Plugin settings: Switch off'),
      keepText: t('Cancel'),
      confirmId: 'pluginSettingsSwitchOffConfirm',
    });
  }
}
