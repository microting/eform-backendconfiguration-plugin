import {Component, inject, input} from '@angular/core';
import {Router} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {finalize} from 'rxjs';
import {ControlPlanningRowModel} from '../../models/compliance-planning.models';
import {CompliancePlanningService} from '../../services/compliance-planning.service';
import {COMPLIANCE_GENERIC_ERROR, complianceErrorMessage} from '../../services/compliance-templates.service';
import {COMPLIANCE_TEMPLATES_URL} from '../templates-page/templates-page.component';

/**
 * "+ Egne punkter (n)" below a control: makes (on the first click) the property's own-points template for the control
 * and opens it in part 2's template editor. The server says "Feltet kan ikke vises oftere end kontrollen" there.
 */
@Component({
  selector: 'app-compliance-own-points-row',
  imports: [TranslatePipe],
  templateUrl: './own-points-row.component.html',
})
export class ComplianceOwnPointsRowComponent {
  private service = inject(CompliancePlanningService);
  private router = inject(Router);

  readonly row = input.required<ControlPlanningRowModel>();

  busy = false;
  error: string | null = null;

  open(): void {
    this.busy = true;
    this.error = null;
    this.service.createOwnPoints(this.row().linkId).pipe(finalize(() => this.busy = false)).subscribe({
      next: result => result?.success
        ? this.router.navigate([COMPLIANCE_TEMPLATES_URL, result.model])
        : this.showError(result),
      error: e => this.showError(e),
    });
  }

  private showError(error: unknown): void {
    this.error = complianceErrorMessage(error) ?? COMPLIANCE_GENERIC_ERROR;
  }
}
