export interface CalendarPrepareCompleteResult {
  sdkCaseId: number;
  templateId: number | null;
  propertyId: number;
  complianceId: number;
  assignedSiteId: number | null;
  deadline: string;
  eventStart: string;
  /** Name of the eForm the case is on (`templateId`); may be a removed eForm. */
  caseEformName?: string | null;
  /** The task's eForm (AreaRule.EformId): what the wizard, task list and Compliance rows show. */
  taskEformId?: number | null;
  /** The items-planning Planning.RelatedEFormId: what the scheduler creates new cases from. */
  planningEformId?: number | null;
}
