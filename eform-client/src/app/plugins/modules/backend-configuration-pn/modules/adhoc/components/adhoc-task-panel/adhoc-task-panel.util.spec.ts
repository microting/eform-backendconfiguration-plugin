import {describe, expect, it} from 'vitest';
import {AdhocMeModel, AdhocTaskModel, AdhocTaskStatus} from '../../../../models';
import {
  addDays,
  buildCreateModel,
  buildUpdateModel,
  commentHeader,
  draftFromTask,
  formatTenantStamp,
  formatToastDeadline,
  newClientRequestId,
  isDraftDirty,
  isOnlyDeadlineDirty,
  isoWeek,
  monthGrid,
  panelActions,
  recipientDiff,
  tenantToday,
} from './adhoc-task-panel.util';

function panelTask(overrides: Partial<AdhocTaskModel> = {}): AdhocTaskModel {
  return {
    id: 7,
    createdByWorkerId: 300,
    createdAt: '2026-12-01T08:00:00Z',
    title: 'Skift pære',
    description: 'I laden',
    urgent: false,
    propertyId: 1,
    areaId: 10,
    tagIds: [2, 1],
    photos: [],
    visibleFrom: '2026-12-02T00:00:00Z',
    deadline: '2026-12-09T23:00:00Z',
    visibleReminder: true,
    deadlineReminder: true,
    deadlineReminderRepeat: 1,
    visibleReminderTimeMinutes: 420,
    deadlineReminderTimeMinutes: 540,
    executionRule: 1,
    assignedWorkerIds: [101, 100],
    assignmentLog: [],
    completed: false,
    completedByWorkerId: null,
    completedAt: null,
    archived: false,
    archivedAt: null,
    comments: [],
    status: AdhocTaskStatus.New,
    editVersion: 4,
    groupIds: [3],
    deadlineDate: '2026-12-10',
    deadlineTimeMinutes: 870,
    events: [],
    ...overrides,
  };
}

const me = (role: AdhocMeModel['role'], siteId: number | null = null, userId: number | null = 1): AdhocMeModel => ({
  actorKind: 1, siteId, userId, name: 'Jane Doe', role, propertyIds: [1], timeZone: 'Europe/Copenhagen',
});

describe('adhoc-task-panel.util', () => {
  it('buildUpdateModel_echoesHiddenFields_leavesAssigneesAndPhotosAlone', () => {
    const task = panelTask();
    const draft = {...draftFromTask(task), title: '  Skift pære nu '};

    const model = buildUpdateModel(task, draft);

    expect(model.title).toBe('Skift pære nu');
    expect(model.visibleFrom).toBe('2026-12-02T00:00:00Z');
    expect(model.visibleReminder).toBe(true);
    expect(model.visibleReminderTimeMinutes).toBe(420);
    expect(model.deadlineReminder).toBe(true);
    expect(model.deadlineReminderRepeat).toBe(1);
    expect(model.deadlineReminderTimeMinutes).toBe(540);
    expect(model.executionRule).toBe(1);
    expect(model.assignedWorkerIds).toBeNull();
    expect(model.photoIds).toBeNull();
    expect(model.deadline).toBeNull();
    expect(model.skipAssigneeReconcile).toBe(true);
    expect(model.skipPhotoReconcile).toBe(true);
    expect(model.deadlineDate).toBe('2026-12-10');
    expect(model.deadlineTimeMinutes).toBe(870);
    expect(model.expectedEditVersion).toBe(4);
    expect(buildUpdateModel(panelTask({editVersion: undefined}), draft).expectedEditVersion).toBe(0);
  });

  it('buildCreateModel_noRecipients_sendsD1Defaults_andFolder', () => {
    const draft = {...draftFromTask(null), title: 'Skift pære', propertyId: 1};

    const model = buildCreateModel(draft, {siteIds: [], groupIds: []}, 12, 'req-1');

    expect(model).toMatchObject({
      title: 'Skift pære', propertyId: 1, folderId: 12, clientRequestId: 'req-1', executionRule: 0,
      deadlineReminder: true, deadlineReminderTimeMinutes: 480, deadlineReminderRepeat: 0,
      visibleFrom: null, visibleReminder: false, assignedWorkerIds: [], groupIds: [],
      deadlineDate: null, deadlineTimeMinutes: null,
    });
  });

  it('buildCreateModel_withRecipients_sendsSitesAndGroups', () => {
    const draft = {...draftFromTask(null), title: 'x', propertyId: 1, deadline: {date: '2026-12-10', timeMinutes: null}};

    const model = buildCreateModel(draft, {siteIds: [100], groupIds: [3]}, null, 'req-2');

    expect(model.assignedWorkerIds).toEqual([100]);
    expect(model.groupIds).toEqual([3]);
    expect(model.folderId).toBeNull();
    expect(model.deadlineDate).toBe('2026-12-10');
  });

  it('isDraftDirty_tagOrderIgnored_titleWhitespaceIgnored', () => {
    const base = draftFromTask(panelTask());
    expect(isDraftDirty(base, {...base, tagIds: [1, 2], title: ' Skift pære '})).toBe(false);
    expect(isDraftDirty(base, {...base, tagIds: [1]})).toBe(true);
    expect(isDraftDirty(base, {...base, urgent: true})).toBe(true);
  });

  it('isOnlyDeadlineDirty_trueOnlyForDeadline', () => {
    const base = draftFromTask(panelTask());
    const deadline = {date: '2026-12-11', timeMinutes: 870};
    expect(isOnlyDeadlineDirty(base, {...base, deadline})).toBe(true);
    expect(isOnlyDeadlineDirty(base, {...base, deadline, title: 'Nyt'})).toBe(false);
    expect(isOnlyDeadlineDirty(base, base)).toBe(false);
  });

  it('draftFromTask_usesDeadlineDate_notLegacyDeadline', () => {
    expect(draftFromTask(panelTask()).deadline).toEqual({date: '2026-12-10', timeMinutes: 870});
    expect(draftFromTask(panelTask({deadlineDate: null, deadlineTimeMinutes: null})).deadline)
      .toEqual({date: null, timeMinutes: null});
  });

  it('recipientDiff_addedRemovedChanged', () => {
    const diff = recipientDiff({siteIds: [100, 101], groupIds: [3]}, {siteIds: [101, 102], groupIds: [3, 4]});
    expect(diff.added).toEqual({siteIds: [102], groupIds: [4]});
    expect(diff.removed).toEqual({siteIds: [100], groupIds: []});
    expect(diff.changed).toBe(true);
    expect(recipientDiff({siteIds: [1], groupIds: []}, {siteIds: [1], groupIds: []}).changed).toBe(false);
  });

  it('tenantToday_usesTenantZone_notBrowser', () => {
    const now = new Date('2026-12-09T23:30:00Z');
    expect(tenantToday('Europe/Copenhagen', now)).toBe('2026-12-10');
    expect(tenantToday('UTC', now)).toBe('2026-12-09');
    expect(tenantToday(undefined, now)).toBe('2026-12-10');
  });

  it('addDays_crossesMonthAndYear', () => {
    expect(addDays('2026-12-28', 7)).toBe('2027-01-04');
    expect(addDays('2026-03-01', -1)).toBe('2026-02-28');
  });

  it('isoWeek_yearBoundary', () => {
    expect(isoWeek('2027-01-01')).toBe(53);
    expect(isoWeek('2026-12-28')).toBe(53);
    expect(isoWeek('2027-01-04')).toBe(1);
  });

  it('monthGrid_december2026_startsMonday_weekNumbers', () => {
    const grid = monthGrid(2026, 11);
    expect(grid[0].days[0]).toEqual({date: '2026-11-30', inMonth: false});
    expect(grid[0].week).toBe(49);
    expect(grid[0].days[1]).toEqual({date: '2026-12-01', inMonth: true});
    expect(grid.length).toBe(5);
    expect(grid[4].days[3].date).toBe('2026-12-31');
    expect(grid[4].week).toBe(53);
  });

  it('formatToastDeadline_dateAndTime', () => {
    expect(formatToastDeadline({date: '2026-12-10', timeMinutes: 870})).toBe('10.12.2026 kl. 14.30');
    expect(formatToastDeadline({date: '2026-12-10', timeMinutes: null})).toBe('10.12.2026');
    expect(formatToastDeadline({date: null, timeMinutes: null})).toBe('');
  });

  it('formatTenantStamp_tenantZone', () => {
    expect(formatTenantStamp('2026-12-09T13:05:00Z', 'Europe/Copenhagen')).toBe('09.12 14.05');
    expect(formatTenantStamp(null)).toBe('');
  });

  it('newClientRequestId_isAUuid_eachCall', () => {
    const a = newClientRequestId();
    expect(a).toMatch(/^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/);
    expect(newClientRequestId()).not.toBe(a);
  });

  it('commentHeader_tenantZone', () => {
    const header = commentHeader({authorWorkerId: 0, authorName: 'Jane Doe', createdAt: '2026-12-09T13:05:00Z', text: 'x'},
      'Europe/Copenhagen');
    expect(header).toBe('[Jane Doe; 09.12.2026; kl: 14:05]');
  });

  describe('panelActions_perStatusAndRole', () => {
    const owner = me('owner');
    const creatorEmployee = me('employee', 300, 9);
    const otherEmployee = me('employee', 999, 9);
    const status = (s: AdhocTaskStatus) => panelTask({status: s});

    it('fordel: no Markér udført, first dispatch label', () => {
      const a = panelActions(status(AdhocTaskStatus.ToDistribute), owner);
      expect(a.showComplete).toBe(false);
      expect(a.dispatchLabelKey).toBe('Send out task');
      expect(a.canDispatch).toBe(true);
      expect(a.showArchive).toBe(true);
      expect(a.showRestore).toBe(false);
    });

    it('ny and igang: Markér udført and "again"', () => {
      for (const s of [AdhocTaskStatus.New, AdhocTaskStatus.InProgress]) {
        const a = panelActions(status(s), owner);
        expect(a.showComplete).toBe(true);
        expect(a.dispatchLabelKey).toBe('Send out task again');
      }
    });

    it('udf: Arkivér, no Markér udført', () => {
      const a = panelActions(status(AdhocTaskStatus.Done), owner);
      expect(a.showComplete).toBe(false);
      expect(a.showArchive).toBe(true);
      expect(a.canEdit).toBe(true);
    });

    it('ark: Gendan + Slet, read-only', () => {
      const a = panelActions(status(AdhocTaskStatus.Archived), owner);
      expect(a.showRestore).toBe(true);
      expect(a.showArchive).toBe(false);
      expect(a.canEdit).toBe(false);
      expect(a.canComment).toBe(false);
      expect(a.canDispatch).toBe(false);
      expect(a.canDelete).toBe(true);
    });

    it('legacy flags count as archived', () => {
      expect(panelActions(panelTask({status: undefined, archived: true}), owner).showRestore).toBe(true);
    });

    it('leader is leaderish', () => {
      const a = panelActions(status(AdhocTaskStatus.New), me('leader'));
      expect(a.canDispatch && a.canMoveFolder && a.canCreateTag).toBe(true);
    });

    it('employee creator edits but does not dispatch', () => {
      const a = panelActions(status(AdhocTaskStatus.New), creatorEmployee);
      expect(a.canEdit).toBe(true);
      expect(a.canDelete).toBe(true);
      expect(a.canDispatch).toBe(false);
      expect(a.canMoveFolder).toBe(false);
      expect(a.canCreateTag).toBe(false);
    });

    it('web user creator via the Created event', () => {
      const task = panelTask({createdByWorkerId: 0, events: [{type: 1, actorUserId: 9} as any]});
      expect(panelActions(task, me('employee', null, 9)).canEdit).toBe(true);
    });

    it('employee non-creator: no edit, dispatch or delete', () => {
      const a = panelActions(status(AdhocTaskStatus.New), otherEmployee);
      expect(a.canEdit).toBe(false);
      expect(a.canDispatch).toBe(false);
      expect(a.canDelete).toBe(false);
      expect(a.showArchive).toBe(false);
      expect(a.canComment).toBe(true);
    });
  });
});
