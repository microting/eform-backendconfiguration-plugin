import {FieldFrequencyUnit} from '../models/compliance-templates.models';

export interface FrequencyOption {
  /** Translation key. */
  label: string;
  unit: FieldFrequencyUnit | null;
  every: number | null;
}

/**
 * The values of "Vis feltet" that part 1 supports, in the order the editor offers them (ComplianceFrequencyOptions.cs).
 * "Andet …" adds every N days, weeks or months (CUSTOM_FREQUENCY_UNITS). The server accepts nothing else (isFrequencyAllowed).
 */
export const FREQUENCY_OPTIONS: FrequencyOption[] = [
  {label: 'Always', unit: null, every: null},
  {label: 'Compliance module: Every week', unit: FieldFrequencyUnit.Week, every: 1},
  {label: 'Compliance module: Every 2nd week', unit: FieldFrequencyUnit.Week, every: 2},
  {label: 'Compliance module: Every 3rd week', unit: FieldFrequencyUnit.Week, every: 3},
  {label: 'Compliance module: Every 4th week', unit: FieldFrequencyUnit.Week, every: 4},
  {label: 'Every month', unit: FieldFrequencyUnit.Month, every: 1},
  {label: 'Compliance module: Every 3rd month', unit: FieldFrequencyUnit.Month, every: 3},
  {label: 'Compliance module: Every 6th month', unit: FieldFrequencyUnit.Month, every: 6},
  {label: 'Compliance module: Every 12th month', unit: FieldFrequencyUnit.Month, every: 12},
  {label: 'Never', unit: FieldFrequencyUnit.Never, every: null},
];

/** The option a field's frequency is, or undefined for a value the editor does not offer. */
export function frequencyOptionOf(unit: FieldFrequencyUnit | null, every: number | null): FrequencyOption | undefined {
  return FREQUENCY_OPTIONS.find(o => o.unit === (unit ?? null) && o.every === (every ?? null));
}

export interface CustomFrequencyUnit {
  unit: FieldFrequencyUnit;
  /** Translation key of the unit in "Hver N …". */
  label: string;
  /** Translation key of "Hver {{n}}. …". */
  everyLabel: string;
  /** The highest N the server accepts (ComplianceFrequencyOptions.cs). */
  max: number;
}

/** "Andet …": every N days, weeks or months, N from 1 to max. */
export const CUSTOM_FREQUENCY_UNITS: CustomFrequencyUnit[] = [
  {unit: FieldFrequencyUnit.Day, label: 'Compliance module: days', everyLabel: 'Compliance module: Every {{n}}. day', max: 365},
  {unit: FieldFrequencyUnit.Week, label: 'Compliance module: weeks', everyLabel: 'Compliance module: Every {{n}}. week', max: 52},
  {unit: FieldFrequencyUnit.Month, label: 'Compliance module: months', everyLabel: 'Compliance module: Every {{n}}. month', max: 24},
];

export const FREQUENCY_NOT_ALLOWED =
  'Compliance module: Every N must be a whole number: days 1-365, weeks 1-52, months 1-24';

export function customFrequencyUnitOf(unit: FieldFrequencyUnit | null): CustomFrequencyUnit | undefined {
  return CUSTOM_FREQUENCY_UNITS.find(u => u.unit === unit);
}

/** An "Andet …" value: a unit of CUSTOM_FREQUENCY_UNITS with an N the list does not offer. */
export function isCustomFrequency(unit: FieldFrequencyUnit | null, every: number | null): boolean {
  return customFrequencyUnitOf(unit) !== undefined && frequencyOptionOf(unit, every) === undefined;
}

/**
 * Whether the server would accept the frequency (ComplianceFrequencyOptions.IsAllowed): a value of the list, or an
 * "Andet …" unit with a whole N from 1 to the unit's max.
 */
export function isFrequencyAllowed(unit: FieldFrequencyUnit | null, every: number | null): boolean {
  if (frequencyOptionOf(unit, every)) {
    return true;
  }
  const custom = customFrequencyUnitOf(unit);
  return !!custom && every != null && Number.isInteger(every) && every >= 1 && every <= custom.max;
}

export interface FrequencyLabel {
  /** Translation key; '' for a value the editor does not know. */
  key: string;
  params: {n?: number};
}

/** How a frequency reads. */
export function frequencyLabelOf(unit: FieldFrequencyUnit | null, every: number | null): FrequencyLabel {
  const option = frequencyOptionOf(unit, every);
  if (option) {
    return {key: option.label, params: {}};
  }
  const custom = customFrequencyUnitOf(unit);
  if (!custom || every == null) {
    return {key: '', params: {}};
  }
  return unit === FieldFrequencyUnit.Day && every === 1
    ? {key: 'Compliance module: Every day', params: {}}
    : {key: custom.everyLabel, params: {n: every}};
}
