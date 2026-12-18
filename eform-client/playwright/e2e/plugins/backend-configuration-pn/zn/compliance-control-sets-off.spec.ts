import { test, expect } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk, loginAs } from '../archive-api-helpers';
import { STATUS_API, sidebarEntries, waitForSidebar } from './compliance-module.helpers';
import {
  CalendarTask,
  PLANNING_URL,
  PROGRAM_URL,
  calendarWeek,
  createCalendarTask,
  eformIdByLabel,
  expectCalendarTitles,
  expectPartThreeStatus,
  expectRedirectedToStartPage,
  expectTimeLeftBefore,
  nextUtcMonday,
  openCalendarOn,
  openTaskListOn,
  propertyIdByName,
  seedPropertiesAndWorkers,
  taskListOf,
  taskListRow,
  taskListRows,
  workerGroupByName,
} from './compliance-control-sets.helpers';
import { UI_TIMEOUT } from '../wait-helpers';

/**
 * Part 3 of the Compliance module while it is OFF (shard zn, baseline 5 of the spec). This file never sets the switch
 * and sorts first in the shard, so it runs before any spec turns the module on. The binding rule: no existing tenant
 * sees any change in what it already uses, so "Program" and "Planlægning" are nowhere, their URLs redirect, and a
 * property's calendar and task list show exactly the tasks the API listed before the tests.
 *
 * The property is seeded here (a fresh CI database has none): a property, a worker group and a worker through the
 * plugin's pages, and one weekly calendar task from today through the calendar's own API.
 */

// Each test signs in through the login page (up to a minute on a cold app) and then makes at most six page calls
// (API_TIMEOUT / SLOW_API_TIMEOUT each): 5 minutes.
const LOGIN_AND_PAGE_TIMEOUT = 300000;
// The setup's own budget (beforeAll's test.setTimeout), named so the date guard adds up the same value.
const SETUP_TIMEOUT = 480000;

const rand = generateRandmString(6);
const property = {
  name: `KS Ejendom ${rand}`,
  chrNumber: generateRandmString(5),
  address: generateRandmString(5),
  cvrNumber: '1111111',
};
const group = `KS-gruppe-${rand}`;
const worker = {
  name: `KS${rand}`,
  surname: 'Medarbejder',
  language: 'Dansk',
  workerEmail: `ks-${rand.toLowerCase()}@example.com`,
};
const taskTitle = `KS Opgave ${rand}`;

let propertyId = 0;
/** This week's calendar and the task list of the property, as the API listed them before any test ran. */
let calendarBefore: CalendarTask[] = [];
let taskListBefore: CalendarTask[] = [];

test.describe('Control sets, rollouts and "Planlægning", switched off', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.beforeAll(async ({ browser }) => {
    // Sign-in (a minute), a property (one dialog and its list refresh), a worker group, a worker provisioned through
    // the SDK (SLOW_API_TIMEOUT plus two list calls) and eight API calls (API_TIMEOUT / SLOW_API_TIMEOUT): 8 minutes.
    test.setTimeout(SETUP_TIMEOUT);
    // The calendar read here is compared with the page's week in a test: this setup and both tests, 18 minutes.
    expectTimeLeftBefore(nextUtcMonday(), SETUP_TIMEOUT + 2 * LOGIN_AND_PAGE_TIMEOUT,
      'the calendar test compares this week across the setup and the tests');
    const page = await browser.newPage();
    try {
      const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      // Fail here, not in a later assertion, if the tenant is not the one this file is written for.
      const status = await callOk(page.request, 'GET', STATUS_API, token, 'reading the compliance module status');
      expect(status.model?.enabled, 'the module starts off on this tenant').toBe(false);

      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
      await seedPropertiesAndWorkers(page, [property], [{ property: property.name, group, worker }]);

      propertyId = await propertyIdByName(page.request, token, property.name);
      const members = (await workerGroupByName(page.request, token, group, propertyId)).memberSiteIds ?? [];
      expect(members, 'the worker is a member of the group on the property').toHaveLength(1);
      const eformId = await eformIdByLabel(page.request, token, 'Kvittering');
      await createCalendarTask(page.request, token, propertyId, taskTitle, eformId, members);

      calendarBefore = await calendarWeek(page.request, token, propertyId);
      expect(calendarBefore.map(t => t.title), 'the API lists the seeded task this week').toContain(taskTitle);
      taskListBefore = await taskListOf(page.request, token, [propertyId]);
      expect(taskListBefore.map(t => t.title), 'the API lists the seeded task in the task list').toContain(taskTitle);
    } finally {
      await page.close();
    }
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('no "Program" or "Planlægning" anywhere, and both URLs redirect to the start page', async ({ page }) => {
    // The menu: no entry leads into the module (by link: items planning has an entry of its own called "Planlægning").
    const entries = await sidebarEntries(page);
    expect(entries.filter(e => (e.href ?? '').includes('/compliance-module')), 'no sidebar entry links to the module')
      .toEqual([]);
    expect(entries.filter(e => e.label === 'Program'), 'no sidebar entry is called "Program"').toEqual([]);

    for (const path of [PROGRAM_URL, PLANNING_URL]) {
      await expectRedirectedToStartPage(page, path);
    }

    // Not even by API: every part 3 controller answers 404 while the module is off.
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await expectPartThreeStatus(page.request, token, propertyId);
  });

  test('a seeded property\'s calendar and task list show the same tasks as read via API before the spec', async ({
    page,
  }) => {
    expect(propertyId, 'beforeAll seeded the property').toBeGreaterThan(0);

    // The calendar: this week's blocks are the tasks the API listed, active ones not dimmed.
    const week = await openCalendarOn(page, propertyId, property.name);
    expect(week.map(t => [t.id, t.title, t.status]), 'the calendar reads the tasks the API listed')
      .toEqual(calendarBefore.map(t => [t.id, t.title, t.status]));
    await expectCalendarTitles(page, calendarBefore.map(t => t.title), 'the calendar shows the tasks the API listed');
    await expect(page.locator('app-calendar-container .task-block.gcal-task--inactive'), 'no seeded task is dimmed')
      .toHaveCount(calendarBefore.filter(t => !t.status).length, { timeout: UI_TIMEOUT });

    // The task list, narrowed to the property: the same rows.
    const rows = await openTaskListOn(page, propertyId, property.name);
    expect(rows.map(t => [t.id, t.title, t.status]), 'the task list reads the tasks the API listed')
      .toEqual(taskListBefore.map(t => [t.id, t.title, t.status]));
    await expect(taskListRows(page), 'the task list shows as many rows as the API listed')
      .toHaveCount(taskListBefore.length, { timeout: UI_TIMEOUT });
    for (const task of taskListBefore) {
      await expect(taskListRow(page, task.title).locator(`.mat-column-status .badge.${task.status ? 'ja' : 'nej'}`),
        `"${task.title}" is shown ${task.status ? 'active' : 'inactive'}`).toHaveCount(1, { timeout: UI_TIMEOUT });
    }
  });
});
