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
import {TAIL_BITE_BASE, TailBiteTab, TailBiteTabLink, parseTailBiteUrl, visibleTailBiteTabs} from '../../shared/tail-bite-route';
import {PropertySelectWidthDirective} from '../../../../directives';
import {COMPLIANCE_REPORT_BASE} from '../../../compliance-report/store';

/**
 * The tail-bite area: property picker, the "Authority report" link, the tabs (TAIL_BITE_TABS) and the page below
 * them. The property lives in the URL
 * (`tail-bite/<propertyId>/<tab>`); the picker navigates, the pages read the route. The picker offers only the
 * properties with tail biting enabled where the caller is a worker (every page call is refused elsewhere); the bare
 * `tail-bite` URL opens the first of them. A manager-only tab is shown only on a property the caller manages; a URL on
 * a hidden tab goes to the property's first visible one.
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
  /** The tabs the caller may open on the selected property. */
  links: TailBiteTabLink[] = [];
  /** null until loaded; then the caller's properties with tail biting enabled, possibly none. */
  properties: TailBitePropertyStatus[] | null = null;
  /** The property whose page is shown; null until the URL is known to be one the caller may open (no page meanwhile). */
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
    // A detail page (outbreaks/:id) belongs to its property: switching goes to the new property's list, or to its first
    // tab when the caller cannot open the current one there.
    this.router.navigate([this.base, propertyId, this.tabOn(propertyId, parseTailBiteUrl(this.router.url).tab)]);
  }

  private syncFromUrl(): void {
    const fromUrl = parseTailBiteUrl(this.router.url);
    // No tabs and no page until the URL is one the caller may open; with no properties only the empty state shows.
    this.propertyId = null;
    if (!this.properties?.length) {
      return;
    }
    const property = this.properties.find((p) => p.propertyId === fromUrl.propertyId);
    const first = this.properties[0].propertyId;
    if (fromUrl.propertyId === null) {
      // Bare URL: open the first property on its first tab.
      this.router.navigate([this.base, first, this.tabOn(first, null)], {replaceUrl: true});
      return;
    }
    if (!property) {
      // Not offered (switched off, unknown; outbreak pages too, #1477): swap only the property segment, keep the rest.
      this.router.navigateByUrl(this.router.url.replace(/\/tail-bite\/\d+/, `/tail-bite/${first}`), {replaceUrl: true});
      return;
    }
    const visible = visibleTailBiteTabs(property.isManager);
    if (fromUrl.tab !== null && !visible.some((t) => t.path === fromUrl.tab)) {
      // A tab hidden from the caller on this property (its detail pages too): the property's first visible tab instead.
      this.router.navigate([this.base, property.propertyId, visible[0].path], {replaceUrl: true});
      return;
    }
    this.propertyId = property.propertyId;
    this.links = visible;
  }

  /** `tab` when the caller may open it on the property, else the property's first visible tab. */
  private tabOn(propertyId: number, tab: TailBiteTab | null): TailBiteTab {
    const visible = visibleTailBiteTabs(this.properties?.find((p) => p.propertyId === propertyId)?.isManager ?? false);
    return visible.find((t) => t.path === tab)?.path ?? visible[0].path;
  }
}
