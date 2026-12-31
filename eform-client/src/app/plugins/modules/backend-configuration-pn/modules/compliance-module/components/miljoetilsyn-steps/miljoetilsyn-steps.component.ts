import {Component, Input, inject} from '@angular/core';
import {Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {MILJOETILSYN_SETUP_URL} from '../miljoetilsyn-page/miljoetilsyn-page.component';

/** Step 2, "Staldafsnit" (E4), for `?propertyIds=1,2`. */
export const MILJOETILSYN_SECTIONS_URL = `${MILJOETILSYN_SETUP_URL}/sections`;
/** Step 3, "Tjeklister" (E4), for `?propertyIds=1,2`. */
export const MILJOETILSYN_TEMPLATES_URL = `${MILJOETILSYN_SETUP_URL}/templates`;

export type MiljoetilsynStep = 1 | 2 | 3;

const STEP_URLS: Record<MiljoetilsynStep, string> = {
  1: MILJOETILSYN_SETUP_URL,
  2: MILJOETILSYN_SECTIONS_URL,
  3: MILJOETILSYN_TEMPLATES_URL,
};

/** The address of a step for the chosen properties. */
export function openMiljoetilsynStep(router: Router, step: MiljoetilsynStep, propertyIds: number[]): void {
  void router.navigate([STEP_URLS[step]], {queryParams: {propertyIds: propertyIds.join(',')}});
}

/**
 * The top bar of the three Miljøtilsyn steps (Skallen's): "Miljøtilsyn · ‹ejendom›" and the step chips, with a slot
 * for Tilbage on the left (`stepsBack`) and one for the actions on the right (`stepsActions`). A step done before the
 * current one is pale green and opens it again; the steps after it wait for "Næste".
 */
@Component({
  selector: 'app-compliance-miljoetilsyn-steps',
  imports: [TranslatePipe],
  templateUrl: './miljoetilsyn-steps.component.html',
})
export class ComplianceMiljoetilsynStepsComponent {
  private router = inject(Router);

  @Input({required: true}) step!: MiljoetilsynStep;
  /** The property's name or "N ejendomme"; null until loaded. */
  @Input() subtitle: string | null = null;
  @Input() propertyIds: number[] = [];

  readonly steps: {step: MiljoetilsynStep; label: string}[] = [
    {step: 1, label: 'Compliance miljoetilsyn: 1 Control plan, environmental technology and slurry tanks'},
    {step: 2, label: 'Compliance miljoetilsyn: 2 Stall sections'},
    {step: 3, label: 'Compliance miljoetilsyn: 3 Checklists'},
  ];

  open(step: MiljoetilsynStep): void {
    if (step < this.step) {
      openMiljoetilsynStep(this.router, step, this.propertyIds);
    }
  }
}
