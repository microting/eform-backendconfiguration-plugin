import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {MatCard} from '@angular/material/card';
import {MatDialog} from '@angular/material/dialog';
import {MatSlideToggle, MatSlideToggleChange} from '@angular/material/slide-toggle';
import {TranslatePipe} from '@ngx-translate/core';
import {Subscription, finalize} from 'rxjs';
import {SharedAreasSwitchModel, SharedAreasSwitchRunModel} from '../../models/compliance-shared-areas-switch.models';
import {complianceErrorText, requireAnswer} from '../../services/compliance-errors';
import {ComplianceSharedAreasSwitchService} from '../../services/compliance-shared-areas-switch.service';
import {ComplianceModuleTabsComponent} from '../module-tabs/module-tabs.component';
import {
  ComplianceSharedAreasSwitchDialogComponent,
  SharedAreasSwitchDialogData,
} from './shared-areas-switch-dialog/shared-areas-switch-dialog.component';

export const SHARED_AREAS_LOAD_ERROR = 'Compliance settings: The setting could not be loaded';
export const SHARED_AREAS_SAVE_ERROR = 'Compliance settings: The setting could not be saved';

/** A server time as "dd-MM-yyyy HH:mm" on the Copenhagen clock. The server writes UTC, without a zone. */
export function formatRunDate(value: string): string {
  const utc = /[zZ]|[+-]\d\d:?\d\d$/.test(value) ? value : `${value}Z`;
  const parts = Object.fromEntries(new Intl.DateTimeFormat('da-DK', {
    timeZone: 'Europe/Copenhagen', day: '2-digit', month: '2-digit', year: 'numeric',
    hour: '2-digit', minute: '2-digit', hourCycle: 'h23',
  }).formatToParts(new Date(utc)).map(p => [p.type, p.value]));
  return `${parts['day']}-${parts['month']}-${parts['year']} ${parts['hour']}:${parts['minute']}`;
}

/**
 * "Fælles områder" (6c): "Brug fælles områder i Adhoc og flydelag". Reached from "Områder", so the module tabs show
 * "Områder" as the active one. Turning it on reads the preview and asks first, turning it off asks first; the toggle
 * stays as it is until the server has answered. A refusal is shown as it comes.
 */
@Component({
  selector: 'app-compliance-settings-page',
  imports: [MatCard, MatSlideToggle, TranslatePipe, ComplianceModuleTabsComponent],
  templateUrl: './settings-page.component.html',
})
export class ComplianceSettingsPageComponent implements OnInit, OnDestroy {
  private service = inject(ComplianceSharedAreasSwitchService);
  private dialog = inject(MatDialog);

  enabled = false;
  lastRun: SharedAreasSwitchRunModel | null = null;
  loaded = false;
  /** A preview or a save is under way. */
  busy = false;
  /** The switch is being turned on: the run links every property in the request. */
  turningOn = false;
  error: string | null = null;

  private subs = new Subscription();

  ngOnInit(): void {
    this.subs.add(this.service.get().pipe(requireAnswer(), finalize(() => (this.loaded = true))).subscribe({
      next: result => (result?.success ? this.apply(result.model) : this.fail(result, SHARED_AREAS_LOAD_ERROR)),
      error: e => this.fail(e, SHARED_AREAS_LOAD_ERROR),
    }));
  }

  ngOnDestroy(): void {
    this.subs.unsubscribe();
  }

  get lastRunDate(): string | null {
    return this.lastRun ? formatRunDate(this.lastRun.finishedAt ?? this.lastRun.startedAt) : null;
  }

  /** The toggle goes back at once; it moves when the server says the setting changed. */
  onToggle(event: MatSlideToggleChange): void {
    event.source.checked = this.enabled;
    if (this.busy || !this.loaded) {
      return;
    }
    this.error = null;
    if (!event.checked) {
      this.confirm({enabled: false, properties: []});
      return;
    }
    this.busy = true;
    this.subs.add(this.service.preview().pipe(requireAnswer(), finalize(() => (this.busy = false))).subscribe({
      next: result => {
        if (result?.success) {
          this.confirm({enabled: true, properties: result.model?.properties ?? []});
        } else {
          this.fail(result, SHARED_AREAS_LOAD_ERROR);
        }
      },
      error: e => this.fail(e, SHARED_AREAS_LOAD_ERROR),
    }));
  }

  private confirm(data: SharedAreasSwitchDialogData): void {
    this.dialog.open<ComplianceSharedAreasSwitchDialogComponent, SharedAreasSwitchDialogData, boolean>(
      ComplianceSharedAreasSwitchDialogComponent, {data, width: '560px', maxWidth: '95vw'})
      .afterClosed().subscribe(confirmed => {
        if (confirmed) {
          this.save(data.enabled);
        }
      });
  }

  private save(enabled: boolean): void {
    this.busy = true;
    this.turningOn = enabled;
    this.subs.add(this.service.set(enabled).pipe(requireAnswer(), finalize(() => {
      this.busy = false;
      this.turningOn = false;
    })).subscribe({
      next: result => (result?.success ? this.apply(result.model) : this.fail(result, SHARED_AREAS_SAVE_ERROR)),
      error: e => this.fail(e, SHARED_AREAS_SAVE_ERROR),
    }));
  }

  private apply(model: SharedAreasSwitchModel | null | undefined): void {
    this.enabled = !!model?.enabled;
    this.lastRun = model?.lastRun ?? null;
  }

  private fail(e: unknown, fallback: string): void {
    this.error = complianceErrorText(e, fallback);
  }
}
