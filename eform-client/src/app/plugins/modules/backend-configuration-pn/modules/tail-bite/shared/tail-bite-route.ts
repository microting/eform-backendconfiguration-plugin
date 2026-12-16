import {inject} from '@angular/core';
import {ActivatedRoute, CanActivateFn, Params, Router, UrlMatchResult, UrlSegment} from '@angular/router';
import {Observable, distinctUntilChanged, filter, map} from 'rxjs';

/** The base of every tail-bite page; a page URL is `${TAIL_BITE_BASE}/<page>[/...]?propertyId=<id>`. */
export const TAIL_BITE_BASE = '/plugins/backend-configuration-pn/tail-bite';

/**
 * The tail-bite pages in menu order: each is a child of the Halebid menu group (EformBackendConfigurationPlugin, E2EId
 * `backend-configuration-pn-tail-bite-<path>`), and `label` is its title. The Playwright page object (za/tail-bite.page.ts)
 * cannot import app code and keeps its own copy of the paths. `managerOnly`: the page's GET endpoints need a tail-bite
 * manager of the property (TailBiteAccess.RequireEnabledManagerAsync), so the container sends a caller whose my-properties
 * entry has isManager false to the first page they may open (Locations); the other pages need a worker.
 */
export const TAIL_BITE_TABS = [
  {path: 'overview', label: 'Overview', managerOnly: true},
  {path: 'outbreaks', label: 'Outbreaks', managerOnly: true},
  {path: 'registrations', label: 'Registrations', managerOnly: true},
  {path: 'locations', label: 'Locations and QR', managerOnly: false},
  {path: 'rules', label: 'Outbreak rules', managerOnly: false},
  {path: 'action-types', label: 'Action types', managerOnly: false},
  {path: 'reports', label: 'Reports', managerOnly: true},
] as const;

export type TailBiteTabLink = (typeof TAIL_BITE_TABS)[number];
export type TailBiteTab = TailBiteTabLink['path'];

const BASE_PATH = /\/tail-bite(?:\/([^?#;]*))?(?:;[^?#]*)?(?:\?([^#]*))?/;

/** The pages a caller may open on a property: every page for a tail-bite manager, the worker pages otherwise. */
export function visibleTailBiteTabs(isManager: boolean): TailBiteTabLink[] {
  return TAIL_BITE_TABS.filter((t) => isManager || !t.managerOnly);
}

/**
 * A tail-bite URL: its page (null for none or an unknown one), the path segments after `tail-bite` (`['outbreaks', '12']`
 * on an outbreak) and its `?propertyId=` (null when missing or not a positive integer).
 */
export function parseTailBiteUrl(url: string): {page: TailBiteTab | null; segments: string[]; propertyId: number | null} {
  const match = BASE_PATH.exec(url);
  const segments = (match?.[1] ?? '').split('/').filter((s) => s !== '');
  const page = TAIL_BITE_TABS.find((t) => t.path === segments[0])?.path ?? null;
  const id = Number(new URLSearchParams(match?.[2] ?? '').get('propertyId') ?? NaN);
  return {page, segments, propertyId: Number.isInteger(id) && id > 0 ? id : null};
}

/** The `?propertyId=` of the current page, once per valid value. */
export function propertyIdParam(route: ActivatedRoute): Observable<number> {
  return route.queryParamMap.pipe(
    map((p) => Number(p.get('propertyId'))),
    filter((id) => Number.isInteger(id) && id > 0),
    distinctUntilChanged(),
  );
}

/** A link from before the menu group, which named the property in the path: `tail-bite/<propertyId>[/<page>[/...]]`. */
export function legacyTailBiteUrl(segments: UrlSegment[]): UrlMatchResult | null {
  return segments.length > 0 && /^\d+$/.test(segments[0].path) ? {consumed: segments} : null;
}

/**
 * Where an old link goes: the same page (the overview when it names none or an unknown one) with the property as
 * `?propertyId=`; its other query parameters are kept.
 */
export function legacyTailBiteTarget(segments: string[], queryParams: Params): {commands: string[]; queryParams: Params} {
  const [propertyId, page, ...rest] = segments;
  const known = TAIL_BITE_TABS.some((t) => t.path === page);
  return {
    commands: [TAIL_BITE_BASE, ...(known ? [page, ...rest] : ['overview'])],
    queryParams: {...queryParams, propertyId},
  };
}

/** Sends an old link (bookmarks, links sent out before the menu group) to its page in the current form. */
export const redirectLegacyTailBiteUrl: CanActivateFn = (route) => {
  const target = legacyTailBiteTarget(route.url.map((s) => s.path), route.queryParams);
  return inject(Router).createUrlTree(target.commands, {queryParams: target.queryParams, fragment: route.fragment ?? undefined});
};
