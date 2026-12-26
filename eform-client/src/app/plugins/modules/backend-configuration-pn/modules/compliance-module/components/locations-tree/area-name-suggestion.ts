import {PropertyLocationModel} from '../../models/compliance-locations.models';

/** Names are compared trimmed and case-insensitively, as the server's SharedAreaStore.SameName does. */
function nameKey(name: string): string {
  return name.trim().toLowerCase();
}

/**
 * The name a new area of the type gets: the type's name while the property has no area of the type and no sibling
 * under parentId holds it; otherwise "<name> <n>" with the lowest n ≥ 2 free among the siblings (a sibling with the
 * bare name counts as number 1).
 *
 * `areas` is every area of the property, flat (as the tree's rows hold them). Siblings are the areas with the stored
 * parentId, as the server's FindSiblingAsync takes them.
 */
export function suggestAreaName(type: {id: number; name: string}, areas: PropertyLocationModel[],
                                parentId: number | null): string {
  const taken = new Set(areas.filter(area => area.parentId === parentId).map(area => nameKey(area.name)));
  if (!areas.some(area => area.areaTypeId === type.id) && !taken.has(nameKey(type.name))) {
    return type.name;
  }
  let n = 2;
  while (taken.has(nameKey(`${type.name} ${n}`))) {
    n++;
  }
  return `${type.name} ${n}`;
}
