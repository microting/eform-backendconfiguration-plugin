import {WorkerListRow} from './compliance-workers.models';

/** ComplianceWorkerGroupModels.cs: "Compliance (ny)" › "Grupper" (R11). */
export type WorkerGroupKind = 'normal' | 'miljoeteam';
export type MiljoeteamState = 'missing' | 'ok' | 'deletedOutside';

export interface WorkerGroupMember {
  siteId: number;
  name: string;
  initials: string | null;
  roleName: string | null;
}

export interface WorkerGroupOpenTasks {
  propertyId: number;
  propertyName: string;
  count: number;
  /** The group's live members with access to the property. */
  members: WorkerGroupMember[];
}

export interface WorkerGroupRow {
  tagId: number;
  name: string;
  /** Ansvarsområde. */
  description: string | null;
  kind: WorkerGroupKind;
  locked: boolean;
  members: WorkerGroupMember[];
  openTasks: WorkerGroupOpenTasks[];
}

export interface WorkerGroupListModel {
  groups: WorkerGroupRow[];
}

export interface WorkerGroupSaveModel {
  name: string;
  description: string | null;
}

export interface StandardGroupPreviewRow {
  name: string;
  exists: boolean;
}

export interface StandardGroupsPreviewModel {
  names: StandardGroupPreviewRow[];
  miljoeteamMissing: boolean;
}

export interface StandardGroupsResultModel {
  created: string[];
  skipped: string[];
}

export interface MiljoeteamProperty {
  id: number;
  name: string;
  city: string | null;
}

export interface MiljoeteamStatusModel {
  state: MiljoeteamState;
  tagId: number | null;
  name: string | null;
  propertyCount: number;
  /** Live properties without an active Miljøteam member (empty unless the state is ok). */
  without: MiljoeteamProperty[];
}

export interface MiljoeteamAssignResultModel {
  names: string[];
}

/** Ansvarsområde, at most (WorkerGroupNames.DescriptionMaxLength). */
export const GROUP_DESCRIPTION_MAX_LENGTH = 500;
export const GROUP_NAME_MAX_LENGTH = 255;

/** A translation key with its parameters. */
export interface TextKey {
  key: string;
  params?: Record<string, string | number>;
}

/** Open controls on a property that only one member (or nobody) can solve. */
export function coverageText(tasks: WorkerGroupOpenTasks): TextKey {
  if (tasks.members.length === 0) {
    return {key: 'Compliance groups: Nobody'};
  }
  if (tasks.members.length === 1) {
    return {key: 'Compliance groups: Only {{name}} – consider one more', params: {name: tasks.members[0].name}};
  }
  return {key: 'Compliance groups: {{names}}', params: {names: tasks.members.map(m => m.name).join(', ')}};
}

/** Some property with open controls is covered by exactly one member. */
export function singleCover(group: WorkerGroupRow): boolean {
  return group.openTasks.some(t => t.members.length === 1);
}

/** The list subtitle: the single-cover warning, else the Ansvarsområde up to its first "." or ",". */
export function groupSubtitle(group: WorkerGroupRow): TextKey | string | null {
  if (singleCover(group)) {
    return {key: 'Compliance groups: Only one can solve the tasks on a property'};
  }
  const description = group.description?.trim();
  if (!description) {
    return null;
  }
  const cut = description.search(/[.,]/);
  return cut > 0 ? description.slice(0, cut) : description;
}

/** The banner's heading, singular or plural. */
export function bannerHeading(status: MiljoeteamStatusModel): TextKey {
  const count = status.without.length;
  return count === 1
    ? {key: 'Compliance groups: 1 property lacks a worker from Miljøteam'}
    : {key: 'Compliance groups: {{count}} properties lack a worker from Miljøteam', params: {count}};
}

/** "Tildel Miljøteam": the active workers not in Miljøteam, with and without access to the property. */
export function miljoeteamCandidates(rows: WorkerListRow[], tagId: number, propertyId: number): {
  withAccess: WorkerListRow[]; others: WorkerListRow[];
} {
  const candidates = rows.filter(r => !r.tags.some(t => t.id === tagId));
  return {
    withAccess: candidates.filter(r => r.properties.some(p => p.id === propertyId)),
    others: candidates.filter(r => !r.properties.some(p => p.id === propertyId)),
  };
}
