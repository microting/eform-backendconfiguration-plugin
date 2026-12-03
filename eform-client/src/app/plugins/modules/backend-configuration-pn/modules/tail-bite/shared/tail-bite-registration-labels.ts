import {TailBiteActionTypeName, TailBitePhotoRef} from '../../../models';

/** Each registration's photo uuids, in the server's order (oldest first). */
export function photosByRegistration(photos: TailBitePhotoRef[]): Map<number, string[]> {
  const byRegistration = new Map<number, string[]>();
  for (const p of photos) {
    byRegistration.set(p.registrationId, [...(byRegistration.get(p.registrationId) ?? []), p.photoUuid]);
  }
  return byRegistration;
}

/** Action type names by id: the tree's live list, extended by the names a registration list sends (deleted types included). */
export function actionTypeNames(live: TailBiteActionTypeName[], listed: TailBiteActionTypeName[]): Map<number, string> {
  return new Map([...live, ...listed].map((a) => [a.id, a.name]));
}

/** A registration's action types as one cell: names joined ", ", "#id" for an unknown one, "–" for none. */
export function actionTypeLabel(ids: number[], names: Map<number, string>): string {
  return ids.map((id) => names.get(id) ?? `#${id}`).join(', ') || '–';
}
