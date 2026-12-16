import {TailBiteActionTypeName, TailBiteLocationNode, TailBiteRegistrationList} from '../../../../models';
import {parseServerUtc} from '../../shared/tail-bite-dates';
import {actionTypeLabel, actionTypeNames, photosByRegistration} from '../../shared/tail-bite-registration-labels';
import {locationTitle, nodeMap} from '../../shared/tail-bite-tree';
import {TailBiteGalleryItem} from '../tail-bite-outbreak-detail/tail-bite-outbreak-view';

/** One registration as the registrations tab shows it. */
export interface TailBiteRegistrationListRow {
  registrationId: number;
  effectiveAt: Date | null;
  /** The registration's locations as paths, joined ", " (a registration can cover several pens). */
  location: string;
  /** Summed over the registration's pens; null for an imported registration, whose counts are unknown. */
  minor: number | null;
  severe: number | null;
  actions: string;
  siteName: string;
  comment: string | null;
  /** Shown photo uuids, oldest first; none on a cancelled registration. */
  photos: string[];
  cancelled: boolean;
  cancelReason: string | null;
  imported: boolean;
  legacyRawText: string | null;
  outbreakIds: number[];
}

/**
 * The page's rows. `nodes` is the whole tree (removed locations included, so a registration on a deleted pen keeps its
 * path); `liveActionTypes` the tree's own list, which the list's names (deleted types included) extend.
 */
export function registrationRows(
  list: TailBiteRegistrationList,
  nodes: TailBiteLocationNode[],
  liveActionTypes: TailBiteActionTypeName[],
  deletedLocationLabel: string,
): TailBiteRegistrationListRow[] {
  const byId = nodeMap(nodes);
  const actionName = actionTypeNames(liveActionTypes, list.actionTypes);
  const photosOf = photosByRegistration(list.photos);
  const sum = (values: number[]) => values.reduce((a, b) => a + b, 0);
  return list.items.map((r) => ({
    registrationId: r.registrationId,
    effectiveAt: parseServerUtc(r.effectiveAt),
    location: r.pens.map((p) => (byId.has(p.locationId) ? locationTitle(p.locationId, byId) : deletedLocationLabel)).join(', ') || '–',
    minor: r.imported ? null : sum(r.pens.map((p) => p.minor)),
    severe: r.imported ? null : sum(r.pens.map((p) => p.severe)),
    actions: actionTypeLabel(r.actionTypeIds, actionName),
    siteName: r.siteName,
    comment: r.comment,
    photos: r.cancelled ? [] : photosOf.get(r.registrationId) ?? [],
    cancelled: r.cancelled,
    cancelReason: r.cancelReason,
    imported: r.imported,
    legacyRawText: r.legacyRawText,
    outbreakIds: r.outbreakIds,
  }));
}

/** Every photo of the shown rows, in row order (newest registration first), for the photo viewer. */
export function registrationGallery(rows: TailBiteRegistrationListRow[]): TailBiteGalleryItem[] {
  return rows.flatMap((r) => r.photos.map((uuid) => ({
    uuid, registrationId: r.registrationId, effectiveAt: r.effectiveAt, pens: r.location, siteName: r.siteName,
  })));
}
