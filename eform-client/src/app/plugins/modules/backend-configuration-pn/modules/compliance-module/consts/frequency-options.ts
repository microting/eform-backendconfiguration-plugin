import {FieldFrequencyUnit} from '../models/compliance-templates.models';

export interface FrequencyOption {
  /** Translation key. */
  label: string;
  unit: FieldFrequencyUnit | null;
  every: number | null;
}

/**
 * The values of "Vis feltet" that part 1 supports, in the order the editor offers them (ComplianceFrequencyOptions.cs).
 * The server accepts nothing else.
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
