/**
 * `GET adhoc/rules` (spec §9, §17.1): the "Medarbejdere sender kun opgaver ind" rule. `oldClientInstalls30d` counts
 * Adhoc app installs seen in the last 30 days on a version that does not know the rule (R-2).
 */
export interface AdhocRuleModel {
  key: string;
  enabled: boolean;
  appliesToAll: boolean;
  groupIds: number[];
  oldClientInstalls30d: number;
}

/** `PUT adhoc/rules/submit_only`: the whole rule; the scope is either everyone or the groups (W33). */
export interface AdhocRuleUpdateModel {
  enabled: boolean;
  appliesToAll: boolean;
  groupIds: number[];
}
