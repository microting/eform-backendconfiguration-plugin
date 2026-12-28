import {Component, DestroyRef, EventEmitter, OnInit, Output, inject, signal} from '@angular/core';
import {takeUntilDestroyed} from '@angular/core/rxjs-interop';
import {MatIcon} from '@angular/material/icon';
import {finalize} from 'rxjs';
import {TranslatePipe} from '@ngx-translate/core';
import {MiljoetilsynVersionModel} from '../../models/compliance-miljoetilsyn-version.models';
import {ComplianceMiljoetilsynVersionService} from '../../services/compliance-miljoetilsyn-version.service';

const DISMISS_FAILED = 'Compliance module: The notice could not be hidden. Try again.';

/**
 * "Ny version N af Miljøtilsyn" on Egenkontrol › Program (E5): shown once Microting publishes a version that adds
 * checklists to a Miljøtilsyn that has run, until a run switches one on or the customer answers "Ikke relevant for os".
 * "Kør Miljøtilsyn" emits `run`; the page opens Miljøtilsyn's Start. Shows nothing while the server says hidden or
 * the request fails (the banner is a notice, never a blocker).
 */
@Component({
  selector: 'app-compliance-miljoetilsyn-version-banner',
  imports: [MatIcon, TranslatePipe],
  providers: [ComplianceMiljoetilsynVersionService],
  templateUrl: './miljoetilsyn-version-banner.component.html',
})
export class ComplianceMiljoetilsynVersionBannerComponent implements OnInit {
  private service = inject(ComplianceMiljoetilsynVersionService);
  private destroyRef = inject(DestroyRef);

  @Output() run = new EventEmitter<void>();

  /** The banner to show, or null when hidden. */
  readonly state = signal<MiljoetilsynVersionModel | null>(null);
  readonly dismissing = signal(false);
  readonly error = signal<string | null>(null);

  ngOnInit(): void {
    this.service.getVersion().pipe(takeUntilDestroyed(this.destroyRef)).subscribe({
      next: result => this.state.set(result?.success && result.model?.show ? result.model : null),
      error: () => undefined, // the banner is a notice: a failed read just shows none
    });
  }

  dismiss(): void {
    this.dismissing.set(true);
    this.error.set(null);
    this.service.dismiss().pipe(
      finalize(() => this.dismissing.set(false)),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe({
      next: result => {
        if (result?.success) {
          this.state.set(null);
        } else {
          this.error.set(DISMISS_FAILED);
        }
      },
      error: () => this.error.set(DISMISS_FAILED),
    });
  }
}
