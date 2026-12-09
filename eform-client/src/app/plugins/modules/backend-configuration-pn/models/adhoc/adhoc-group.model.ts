/** Mirrors C# `AdhocGroupModel` (`GET groups?propertyId`): a worker group (SDK tag) with its members on the property. */
export interface AdhocGroupModel {
  id: number;
  name: string;
  memberSiteIds: number[];
}
