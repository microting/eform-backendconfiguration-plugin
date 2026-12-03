import {NgIf} from '@angular/common';
import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatCardModule} from '@angular/material/card';
import {MatFormFieldModule} from '@angular/material/form-field';
import {NavigationEnd, Router, RouterModule} from '@angular/router';
import {MtxSelectModule} from '@ng-matero/extensions/select';
import {TranslateModule} from '@ngx-translate/core';
import {Subscription, filter} from 'rxjs';
import {TailBitePropertyStatus} from '../../../../models';
import {BackendConfigurationPnTailBiteService} from '../../../../services';
import {TailBiteLastProperty} from '../../shared/tail-bite-last-property';
import {TailBiteOpenCountService} from '../../shared/tail-bite-open-count';
import {TAIL_BITE_BASE, TAIL_BITE_TABS, TailBiteTab, TailBiteTabLink, parseTailBiteUrl, visibleTailBiteTabs} from '../../shared/tail-bite-route';
import {PropertySelectWidthDirective} from '../../../../directives';

/**
 * The tail-bite page frame, like Kemi's container: the page's title, the property picker and the page below. Each page is
 * its own route and menu child (no tabs); the property is the `?propertyId=` query parameter, which the picker writes
 * and the pages read. The picker offers only the properties with tail biting enabled where the caller is a worker
 * (every page call is refused elsewhere). A URL without a property it offers (a menu click, a property switched off)
 * gets the last property shown, else the first; a manager-only page on a property the caller does not manage goes
 * to Locations. The Outbreaks title carries the property's open-outbreak count.
 */
@Component({
  selector: 'app-tail-bite-shell',
  templateUrl: './tail-bite-shell.component.html',
  imports: [NgIf, FormsModule, RouterModule, MatCardModule, MatFormFieldModule, MtxSelectModule, TranslateModule, PropertySelectWidthDirective],
})
export class TailBiteShellComponent implements OnInit, OnDestroy {
  private service = inject(BackendConfigurationPnTailBiteService);
  private router = inject(Router);
  private openCount = inject(TailBiteOpenCountService);
  private last = inject(TailBiteLastProperty);

  /** null until loaded; then the caller's properties with tail biting enabled, possibly none. */
  properties: TailBitePropertyStatus[] | null = null;
  /** The property whose page is shown; null until the URL is one the caller may open (no page meanwhile). */
  propertyId: number | null = null;
  /** The page shown, for its title; null on a URL that names none. */
  page: TailBiteTabLink | null = null;
  /** The shown property's open outbreaks, the chip in the Outbreaks title; 0 hides it. */
  openOutbreaks = 0;
  /** The property `openOutbreaks` belongs to, and the latest count request: an answer to an older one is dropped. */
  private countPropertyId: number | null = null;
  private countRequest = 0;
  private sub?: Subscription;

  ngOnInit(): void {
    this.sub = this.router.events.pipe(filter((e) => e instanceof NavigationEnd)).subscribe(() => this.syncFromUrl());
    // A page changed the open outbreaks without navigating: reload the chip of the property shown.
    this.sub.add(this.openCount.changed$.subscribe(() => {
      const property = this.properties?.find((p) => p.propertyId === this.propertyId);
      if (property && this.page?.path === 'outbreaks') {
        this.refreshOpenOutbreaks(property);
      }
    }));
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
    this.countRequest++; // drops an answer still in flight
  }

  /**
   * The picker's choice: the same page for the new property. An outbreak belongs to its property, so from an outbreak the
   * switch goes to the new property's list; a page the caller may not open there goes to Locations.
   */
  select(propertyId: number | null): void {
    const property = this.properties?.find((p) => p.propertyId === propertyId);
    if (!property || propertyId === this.propertyId) {
      return;
    }
    const page = parseTailBiteUrl(this.router.url).page ?? 'overview';
    this.router.navigate([TAIL_BITE_BASE, this.pageOn(property, page)], {queryParams: {propertyId}});
  }

  private syncFromUrl(): void {
    const url = parseTailBiteUrl(this.router.url);
    this.page = TAIL_BITE_TABS.find((t) => t.path === url.page) ?? null;
    // No page until the URL is one the caller may open; with no properties only the empty state shows.
    this.propertyId = null;
    if (!this.properties?.length || url.page === null) {
      return;
    }
    const fromUrl = this.properties.find((p) => p.propertyId === url.propertyId);
    const property = fromUrl
      ?? this.properties.find((p) => p.propertyId === this.last.propertyId)
      ?? this.properties[0];
    const page = this.pageOn(property, url.page);
    if (page !== url.page) {
      // A page hidden from the caller on this property (its outbreaks too).
      this.router.navigate([TAIL_BITE_BASE, page], {queryParams: {propertyId: property.propertyId}, replaceUrl: true});
      return;
    }
    if (!fromUrl) {
      // No property, or one not offered (switched off, unknown; outbreak pages too, #1477): keep the page, set the property.
      this.router.navigate([TAIL_BITE_BASE, ...url.segments],
        {queryParams: {propertyId: property.propertyId}, queryParamsHandling: 'merge', replaceUrl: true});
      return;
    }
    this.propertyId = property.propertyId;
    this.last.propertyId = property.propertyId;
    if (url.page === 'outbreaks') {
      this.refreshOpenOutbreaks(property);
    }
  }

  /**
   * Loads the open-outbreak chip of the Outbreaks pages, after every navigation there and when a page signals a change
   * through TailBiteOpenCountService. Only for a manager: the endpoint is manager-only, like the Outbreaks page. A new
   * property starts without a chip; the same property keeps its count until the refreshed one arrives.
   */
  private refreshOpenOutbreaks(property: TailBitePropertyStatus): void {
    const request = ++this.countRequest;
    if (!property.isManager || property.propertyId !== this.countPropertyId) {
      this.openOutbreaks = 0;
    }
    this.countPropertyId = property.propertyId;
    if (!property.isManager) {
      return;
    }
    const answer = (open: number) => {
      if (request === this.countRequest) {
        this.openOutbreaks = open;
      }
    };
    this.service.getOpenOutbreakCount(property.propertyId).subscribe({
      next: (res) => answer(res?.success ? res.model.open : 0),
      error: () => answer(0),
    });
  }

  /** `page` when the caller may open it on the property, else the first page they may open (Locations for a worker). */
  private pageOn(property: TailBitePropertyStatus, page: TailBiteTab): TailBiteTab {
    const visible = visibleTailBiteTabs(property.isManager);
    return visible.some((t) => t.path === page) ? page : visible[0].path;
  }
}
