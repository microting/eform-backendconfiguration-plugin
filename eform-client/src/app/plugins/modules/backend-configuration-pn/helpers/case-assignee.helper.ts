/** A worker option of the work-order modals' "Tildelt til" picker. */
export interface AssigneeOption {
  id: number;
  name: string;
  description: string;
}

/**
 * MED-delete B: a worker resigned more than five years ago is not offered in the picker, but an existing case keeps
 * its assignee. Appends the case's assignee (named from the sites dictionary) when the server's assignment list left
 * them out entirely (`listedSiteIds`); one the picker filters out for another reason stays out.
 */
export function withCaseAssignee(options: AssigneeOption[], sites: {id: number; name: string}[],
                                 assigneeId: number | null | undefined, listedSiteIds: number[]): AssigneeOption[] {
  const assignee = sites.find(site => site.id === assigneeId);
  return assignee && !listedSiteIds.includes(assignee.id)
    ? [...options, {id: assignee.id, name: assignee.name, description: ''}]
    : options;
}
