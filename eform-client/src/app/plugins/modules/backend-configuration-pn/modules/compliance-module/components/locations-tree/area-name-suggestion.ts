import {PropertyLocationModel} from '../../models/compliance-locations.models';

/**
 * The area-type name key (AreaTypeRules.NameKey on the server): lowercase without white space, "-", "_" and ".", so
 * "Farestald-2" holds the same place as "Farestald 2". Stricter than the server's sibling check (trimmed, case
 * ignored), so a suggestion never sits next to a near twin.
 */
export function areaNameKey(name: string): string {
  return name.toLowerCase().replace(/[\s\-_.]+/g, '');
}

/** "Slagtesvin" with "2" is "Slagtesvin 2"; with "" it is "Slagtesvin" (AreaDesignation.WithDesignation). */
export function nameWithDesignation(typeName: string, designation: string): string {
  const trimmed = designation.trim();
  return trimmed ? `${typeName.trim()} ${trimmed}` : typeName.trim();
}

/**
 * The "Betegnelse" helper (E1): the designation a new area of the type gets after the type's name. "" while the
 * property has no area of the type and no sibling under parentId holds the bare name; otherwise the lowest n ≥ 2
 * whose "<name> <n>" no sibling holds (a sibling with the bare name counts as number 1). The first area is never
 * renamed "… 1". Server twin: AreaDesignation.Suggest, which N3's matrix uses.
 *
 * `areas` is every area of the property, flat (as the tree's rows hold them). Siblings are the areas with the stored
 * parentId, as the server's FindSiblingAsync takes them.
 */
export function suggestDesignation(type: {id: number; name: string}, areas: PropertyLocationModel[],
                                   parentId: number | null): string {
  const taken = new Set(areas.filter(area => area.parentId === parentId).map(area => areaNameKey(area.name)));
  if (!areas.some(area => area.areaTypeId === type.id) && !taken.has(areaNameKey(type.name))) {
    return '';
  }
  let n = 2;
  while (taken.has(areaNameKey(nameWithDesignation(type.name, `${n}`)))) {
    n++;
  }
  return `${n}`;
}

/** The name a new area of the type gets: the type's name with the suggested designation. */
export function suggestAreaName(type: {id: number; name: string}, areas: PropertyLocationModel[],
                                parentId: number | null): string {
  return nameWithDesignation(type.name, suggestDesignation(type, areas, parentId));
}
