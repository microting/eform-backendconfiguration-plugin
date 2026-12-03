import {ActivatedRoute} from '@angular/router';
import {Observable, distinctUntilChanged, filter, map} from 'rxjs';

/** The base of every tail-bite page; a page URL is `${TAIL_BITE_BASE}/<propertyId>/<tab>[/...]`. */
export const TAIL_BITE_BASE = '/plugins/backend-configuration-pn/tail-bite';

/**
 * The tail-bite tabs in display order: the one list the URL parser and the shell read. The Playwright page object
 * (za/tail-bite.page.ts) cannot import app code and keeps its own copy of the paths and ids in sync with this one.
 * `managerOnly`: the tab's GET endpoints need a tail-bite manager of the property (TailBiteAccess.RequireEnabledManagerAsync),
 * so the shell hides it from a caller whose my-properties entry has isManager false; the other tabs need a worker. The first
 * visible tab is where the shell lands: Overview for a manager, Locations for a worker.
 */
export const TAIL_BITE_TABS = [
  {path: 'overview', id: 'tailBiteTabOverview', label: 'Overview', managerOnly: true},
  {path: 'outbreaks', id: 'tailBiteTabOutbreaks', label: 'Outbreaks', managerOnly: true},
  {path: 'registrations', id: 'tailBiteTabRegistrations', label: 'Registrations', managerOnly: true},
  {path: 'locations', id: 'tailBiteTabLocations', label: 'Locations and QR', managerOnly: false},
  {path: 'rules', id: 'tailBiteTabRules', label: 'Outbreak rules', managerOnly: false},
  {path: 'action-types', id: 'tailBiteTabActionTypes', label: 'Action types', managerOnly: false},
  {path: 'reports', id: 'tailBiteTabReports', label: 'Reports', managerOnly: true},
] as const;

export type TailBiteTabLink = (typeof TAIL_BITE_TABS)[number];
export type TailBiteTab = TailBiteTabLink['path'];

const TAIL_BITE_URL = new RegExp(`/tail-bite/(\\d+)(?=[/?#;]|$)(?:/(${TAIL_BITE_TABS.map((t) => t.path).join('|')})(?=[/?#;]|$))?`);

/** The tabs a caller may open on a property: every tab for a tail-bite manager, the worker tabs otherwise. */
export function visibleTailBiteTabs(isManager: boolean): TailBiteTabLink[] {
  return TAIL_BITE_TABS.filter((t) => isManager || !t.managerOnly);
}

/** The property and tab in a tail-bite URL; nulls when the URL names none (the bare `tail-bite` route). */
export function parseTailBiteUrl(url: string): {propertyId: number | null; tab: TailBiteTab | null} {
  const match = TAIL_BITE_URL.exec(url.split(/[?#]/)[0]);
  return {
    propertyId: match ? Number(match[1]) : null,
    tab: (match?.[2] as TailBiteTab | undefined) ?? null,
  };
}

/**
 * The `:propertyId` of the current page. The `:propertyId` route is componentless, so its parameter is inherited
 * by the page's own route (the router's default "emptyOnly" inheritance).
 */
export function propertyIdParam(route: ActivatedRoute): Observable<number> {
  return route.paramMap.pipe(
    map((p) => Number(p.get('propertyId'))),
    filter((id) => Number.isInteger(id) && id > 0),
    distinctUntilChanged(),
  );
}
