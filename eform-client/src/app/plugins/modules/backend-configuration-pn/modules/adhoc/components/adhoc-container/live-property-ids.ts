/** The properties the live hub follows: the filtered one when the list is filtered, else every property of `me`. */
export function adhocLivePropertyIds(filterPropertyId: number | null, mePropertyIds: readonly number[]): number[] {
  return filterPropertyId != null ? [filterPropertyId] : [...mePropertyIds];
}
