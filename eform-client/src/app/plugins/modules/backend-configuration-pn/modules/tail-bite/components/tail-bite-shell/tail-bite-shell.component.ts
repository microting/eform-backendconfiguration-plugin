import {NgFor, NgIf} from '@angular/common';
import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatCardModule} from '@angular/material/card';
import {MatFormFieldModule} from '@angular/material/form-field';
import {MatIconModule} from '@angular/material/icon';
import {MatTabsModule} from '@angular/material/tabs';
import {NavigationEnd, Router, RouterModule} from '@angular/router';
import {MtxSelectModule} from '@ng-matero/extensions/select';
import {TranslateModule} from '@ngx-translate/core';
import {Subscription, filter} from 'rxjs';
import {TailBitePropertyStatus} from '../../../../models';
import {BackendConfigurationPnTailBiteService} from '../../../../services';
import {TAIL_BITE_BASE, parseTailBiteUrl} from '../../shared/tail-bite-route';
import {PropertySelectWidthDirective} from '../../../../directives';
import {COMPLIANCE_REPORT_BASE} from '../../../compliance-report/store';

/**
 * The tail-bite area: property picker, the "Authority report" link, the four tabs and the page below them. The property lives in the URL
 * (`tail-bite/<propertyId>/<tab>`); the picker navigates, the pages read the route. The picker offers only the
 * properties with tail biting enabled where the caller is a worker (every page call is refused elsewhere); the bare
 * `tail-bite` URL opens the first of them.
 */
@Component({
  selector: 'app-tail-bite-shell',
  templateUrl: './tail-bite-shell.component.html',
  imports: [NgFor, NgIf, FormsModule, RouterModule, MatCardModule, MatFormFieldModule, MatIconModule, MatTabsModule, MtxSelectModule, TranslateModule, PropertySelectWidthDirective],
})
export class TailBiteShellComponent implements OnInit, OnDestroy {
  private service = inject(BackendConfigurationPnTailBiteService);
  private router = inject(Router);

  readonly base = TAIL_BITE_BASE;
  /** The authority report is the Halebid section of the compliance Rapport; the header links to it for the property. */
  readonly complianceReportUrl = COMPLIANCE_REPORT_BASE;
  readonly links = [
    {path: 'outbreaks', id: 'tailBiteTabOutbreaks', label: 'Outbreaks'},
    {path: 'locations', id: 'tailBiteTabLocations', label: 'Locations and QR'},
    {path: 'rules', id: 'tailBiteTabRules', label: 'Outbreak rules'},
    {path: 'action-types', id: 'tailBiteTabActionTypes', label: 'Action types'},
  ];
  /** null until loaded; then the caller's properties with tail biting enabled, possibly none. */
  properties: TailBitePropertyStatus[] | null = null;
  propertyId: number | null = null;
  private sub?: Subscription;

  ngOnInit(): void {
    this.sub = this.router.events.pipe(filter((e) => e instanceof NavigationEnd)).subscribe(() => this.syncFromUrl());
    this.syncFromUrl();
    this.service.getMyProperties().subscribe({
      next: (res) => {
        this.properties = res?.success ? res.model : [];
        this.syncFromUrl();
      },
      // A failed call shows the empty state instead of a blank page.
      error: () => {
        this.properties = [];
        this.syncFromUrl();
      },
    });
  }

  ngOnDestroy(): void {
    this.sub?.unsubscribe();
  }

  select(propertyId: number | null): void {
    if (propertyId === null || propertyId === this.propertyId) {
      return;
    }
    // A detail page (outbreaks/:id) belongs to its property: switching goes to the new property's list.
    this.router.navigate([this.base, propertyId, parseTailBiteUrl(this.router.url).tab ?? 'outbreaks']);
  }

  private syncFromUrl(): void {
    const fromUrl = parseTailBiteUrl(this.router.url);
    this.propertyId = fromUrl.propertyId;
    if (!this.properties) {
      return;
    }
    if (this.properties.length === 0) {
      // Nothing to show: no tabs and no page, only the empty state.
      this.propertyId = null;
    } else if (this.propertyId === null) {
      // Bare URL: open the first property on the outbreaks tab.
      this.router.navigate([this.base, this.properties[0].propertyId, 'outbreaks'], {replaceUrl: true});
    } else if (!this.properties.some((p) => p.propertyId === this.propertyId)) {
      // Not offered (switched off, unknown; outbreak pages too, #1477): swap only the property segment, keep the rest.
      const first = this.properties[0].propertyId;
      this.router.navigateByUrl(this.router.url.replace(/\/tail-bite\/\d+/, `/tail-bite/${first}`), {replaceUrl: true});
    }
  }
}
