/** "Rolle-rettigheder" (R17a): the answer of GET compliance-module/role-rights/preview. */
export interface RoleRightsPreviewModel {
  enabled: boolean;
  workers: RoleRightsPreviewWorker[];
}

export interface RoleRightsPreviewWorker {
  siteId: number;
  firstName: string;
  lastName: string;
  roleName?: string | null;
  properties: string[];
  /** Gain keys (RoleRightsGains in C#). */
  gains: string[];
}

/** The wording of each gain key: a role leader is a leader in the app only (the web stays tick-only). */
export const ROLE_RIGHTS_GAIN_TEXT: Record<string, string> = {
  appLeader: 'Compliance role rights: becomes leader in the app',
};
