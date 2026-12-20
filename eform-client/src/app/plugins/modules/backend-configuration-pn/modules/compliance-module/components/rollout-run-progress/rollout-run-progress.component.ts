import {Component, EventEmitter, Input, OnDestroy, OnInit, Output, inject} from '@angular/core';
import {TranslatePipe} from '@ngx-translate/core';
import {Subscription} from 'rxjs';
import {ControlPropertyRunResultModel, ControlRolloutRunModel} from '../../models/compliance-rollouts.models';
import {complianceErrorText, httpStatus} from '../../services/compliance-errors';
import {ComplianceRolloutsService} from '../../services/compliance-rollouts.service';

export const MODULE_SWITCHED_OFF = 'Compliance module: Compliance (new) is switched off';

/** The answer of a property request while the module is off. */
const SWITCHED_OFF_STATUS = 404;

type Totals = Omit<ControlPropertyRunResultModel, 'messages'>;

const NO_TOTALS: Totals = {new: 0, changed: 0, unchanged: 0, leftOut: 0, skipped: 0, failed: 0};

/**
 * Runs a rollout's run in the browser: one request per property, in the run's order, the next only after the last
 * answered, showing "Ejendom 3 af 30". A property the server refuses (a group without members, a busy property, a
 * control it will not touch) is counted and its Danish text shown, and the run goes on. The first 404 (the module
 * was switched off) stops it with "Compliance (ny) er slået fra". "Kør igen" starts a new run over all properties;
 * each request is idempotent, so it finishes what a stopped or closed run left.
 */
@Component({
  selector: 'app-compliance-rollout-run-progress',
  imports: [TranslatePipe],
  templateUrl: './rollout-run-progress.component.html',
})
export class ComplianceRolloutRunProgressComponent implements OnInit, OnDestroy {
  private service = inject(ComplianceRolloutsService);

  @Input({required: true}) rolloutId!: number;
  @Input({required: true}) run!: ControlRolloutRunModel;
  /** True while requests go out, false when the run ended, stopped or could not start. */
  @Output() runningChange = new EventEmitter<boolean>();

  /** The property being run, from 1. */
  current = 0;
  finished = false;
  switchedOff = false;
  totals: Totals = {...NO_TOTALS};
  messages: string[] = [];
  error: string | null = null;

  running = false;

  readonly switchedOffText = MODULE_SWITCHED_OFF;
  private subscription = new Subscription();

  private setRunning(value: boolean): void {
    if (value !== this.running) {
      this.running = value;
      this.runningChange.emit(value);
    }
  }

  get total(): number {
    return this.run?.propertyIds.length ?? 0;
  }

  /** The properties that have answered. */
  get completed(): number {
    return this.finished ? this.total : this.current - (this.running ? 1 : 0);
  }

  ngOnInit(): void {
    this.start(this.run);
  }

  ngOnDestroy(): void {
    this.subscription.unsubscribe();
  }

  runAgain(): void {
    if (this.running) {
      return;
    }
    this.error = null;
    this.setRunning(true);
    this.subscription.add(this.service.startRun(this.rolloutId).subscribe({
      next: result => {
        if (result?.success && result.model) {
          this.start(result.model);
        } else {
          this.setRunning(false);
          this.error = complianceErrorText(result);
        }
      },
      error: e => {
        this.setRunning(false);
        this.switchedOff = httpStatus(e) === SWITCHED_OFF_STATUS;
        this.error = this.switchedOff ? null : complianceErrorText(e);
      },
    }));
  }

  private start(run: ControlRolloutRunModel): void {
    this.run = run;
    this.totals = {...NO_TOTALS};
    this.messages = [];
    this.switchedOff = false;
    this.finished = false;
    this.runFrom(0);
  }

  private runFrom(index: number): void {
    const ids = this.run.propertyIds;
    if (index >= ids.length) {
      this.finished = true;
      this.setRunning(false);
      return;
    }
    this.setRunning(true);
    this.current = index + 1;
    this.subscription.add(this.service.runProperty(this.rolloutId, this.run.runId, ids[index]).subscribe({
      next: result => result?.model
        ? this.addResult(result.model)
        : this.addFailure(result?.success ? null : result?.message),
      error: e => {
        if (httpStatus(e) === SWITCHED_OFF_STATUS) {
          this.switchedOff = true;
          this.setRunning(false);
          return;
        }
        this.addFailure(complianceErrorText(e));
        this.runFrom(index + 1);
      },
      complete: () => this.runFrom(index + 1),
    }));
  }

  private addResult(result: ControlPropertyRunResultModel): void {
    for (const key of Object.keys(NO_TOTALS) as (keyof Totals)[]) {
      this.totals[key] += result[key] ?? 0;
    }
    this.messages.push(...(result.messages ?? []));
  }

  /** A property request that brought no result: one failure, with the reason when there is one. */
  private addFailure(message: string | null | undefined): void {
    this.totals.failed += 1;
    if (message) {
      this.messages.push(message);
    }
  }
}
