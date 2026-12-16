/**
 * One worker's use of one mobile app, as IndexDeviceUser reports it (#1335).
 * `hasAccess` is the permission, not the install; `version` is null until the
 * app has reported one.
 */
export interface AppInstallModel {
  hasAccess: boolean;
  version: string | null;
  model: string | null;
  manufacturer: string | null;
  osVersion: string | null;
  /** The app's latest released version, from the list baked into the plugin. */
  latestVersion?: string | null;
  /** The reported version is lower than `latestVersion`: "Skal opdateres". */
  needsUpdate?: boolean;
  /** "android" | "ios" when the install reported its platform; null otherwise. */
  platform?: string | null;
  /** The customer's minimum for this install's platform; null when none is set. */
  minimumVersion?: string | null;
  /** The reported version is lower than `minimumVersion`: "Under minimum". */
  belowMinimum?: boolean;
}
