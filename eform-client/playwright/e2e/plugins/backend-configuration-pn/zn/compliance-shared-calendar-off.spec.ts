import { test, expect } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, call, callOk, loginAs } from '../archive-api-helpers';
import { STATUS_API, sidebarEntries, waitForSidebar } from './compliance-module.helpers';
import { UI_TIMEOUT } from '../wait-helpers';
import { expectRedirectedToStartPage } from './compliance-control-sets.helpers';
import {
  CALENDAR_TEXT,
  SHARED_CALENDARS_API,
  SHARED_CALENDARS_URL,
  expectDeadLink,
  openPublicCalendar,
  wellFormedUnknownCode,
} from './compliance-shared-calendar.helpers';

/**
 * Part 5 of the Compliance module while it is OFF (shard zn): the shared calendar. This file never sets the switch;
 * it sorts after part 3's compliance-sets spec, whose teardown turns the module off, and before
 * compliance-shared-calendar.spec.ts, which turns it on. The binding rule: no existing tenant sees any change, so the
 * tab "Kalender" is nowhere, its URLs redirect, its endpoints answer 404, and even a well-formed code on the public
 * page reads as a dead link (ComplianceModuleFilter answers the anonymous call 404 too).
 */

// Signing in through the login page (up to a minute on a cold app), two guarded URLs, a public page in a fresh
// context and four API calls (API_TIMEOUT each): 5 minutes.
const LOGIN_AND_PAGE_TIMEOUT = 300000;

test.describe('The shared calendar, switched off', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test('no "Kalender" tab, /compliance-module/calendar redirects, and /p/kalender#<43 valid characters> shows "Linket virker ikke"', async ({
    page,
    browser,
  }) => {
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    // Fail here, not in a later assertion, if the tenant is not the one this file is written for.
    const status = await callOk(page.request, 'GET', STATUS_API, token, 'reading the compliance module status');
    expect(status.model?.enabled, 'the module is off on this tenant').toBe(false);

    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
    const entries = await sidebarEntries(page);
    expect(entries.filter(e => (e.href ?? '').includes('/compliance-module')), 'no sidebar entry links to the module')
      .toEqual([]);

    // The tab's page and a property's calendar: the guard sends the user to the start page, with no tab shown.
    for (const path of [SHARED_CALENDARS_URL, `${SHARED_CALENDARS_URL}/1`]) {
      await expectRedirectedToStartPage(page, path);
      await expect(page.locator('#complianceModuleTab-calendar'), `no "${CALENDAR_TEXT.tab}" tab after ${path}`)
        .toHaveCount(0, { timeout: UI_TIMEOUT });
    }

    // Not even by API.
    await call(page.request, 'GET', SHARED_CALENDARS_API, token, 'GET compliance-module/shared-calendars (expecting 404)',
      { status: 404 });
    await call(page.request, 'GET', `${SHARED_CALENDARS_API}/1?from=2026-11-30&to=2027-01-10`, token,
      'GET compliance-module/shared-calendars/1 (expecting 404)', { status: 404 });

    // The public page, in a fresh context without storage state: a well-formed code goes out in its header, the
    // switch answers 404 and the page says the link does not work.
    const context = await browser.newContext();
    try {
      const anonymous = await context.newPage();
      const answer = await openPublicCalendar(anonymous, wellFormedUnknownCode(), 'switched off');
      expect(answer.status, 'the public call answers 404 while the module is off').toBe(404);
      expect(answer.codeOnlyInHeader, 'the code went in the header only, without a login').toBe(true);
      await expectDeadLink(anonymous);
      await expect(anonymous.locator('#loginBtn'), 'the public page asks for no login').toHaveCount(0, { timeout: UI_TIMEOUT });
    } finally {
      await context.close();
    }
  });
});
