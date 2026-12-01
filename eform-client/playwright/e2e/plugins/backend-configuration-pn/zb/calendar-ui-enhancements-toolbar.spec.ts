import { test, expect } from '@playwright/test';
import { fillInDialog } from '../dialog-helpers';
import { generateRandmString } from '../../../helper-functions';
import { CalendarUiEnhancementsPage } from '../calendar-ui-enhancements.page';
import { UI_TIMEOUT } from '../wait-helpers';
import { assigneeWorkerOptions } from '../calendar-assignee.helper';
import { setUpCalendarUiEnhancementsSuite } from '../calendar-ui-enhancements.fixture';

// Groups C onward. Groups A–B are in ze/calendar-ui-enhancements.spec.ts.
test.describe.serial('Calendar UI enhancements (toolbar and views)', () => {
  const { property } = setUpCalendarUiEnhancementsSuite();

  // =======================================================================
  // C. Property pill — the toolbar's property dropdown (3 tests)
  //
  // #1209 retired the calendar's left column: the pill no longer toggles a
  // sidebar (which was the dead-pill bug — in a view mode that hid the
  // sidebar, clicking the pill did nothing visible). It is now the trigger of
  // the property dropdown itself, so "the pill does something" is asserted as
  // "the panel opens and a pick changes the selection".
  // =======================================================================
  test.describe('Property pill — property dropdown', () => {
    test('C1: the pill opens the property dropdown and lists the property', async ({ page }) => {
      const calendarPage = new CalendarUiEnhancementsPage(page);

      // The sidebar is gone from every view mode, not merely hidden.
      await expect(page.locator('app-calendar-sidebar')).toHaveCount(0, { timeout: UI_TIMEOUT });

      await calendarPage.clickPropertyPill();
      await expect(
        calendarPage.propertyMenuPanel().locator('.property-item').filter({ hasText: property.name })
      ).toBeVisible({ timeout: UI_TIMEOUT });
    });

    test('C2: Escape closes the property dropdown without changing the selection', async ({ page }) => {
      const calendarPage = new CalendarUiEnhancementsPage(page);

      const labelBefore = (await page.locator('#calendarPropertyButton .pill-label').textContent())?.trim();
      await calendarPage.clickPropertyPill();
      await page.keyboard.press('Escape');
      await calendarPage.propertyMenuPanel().waitFor({ state: 'detached', timeout: UI_TIMEOUT });

      const labelAfter = (await page.locator('#calendarPropertyButton .pill-label').textContent())?.trim();
      expect(labelAfter).toBe(labelBefore);
    });

    test('C3: picking a property closes the dropdown and names it on the pill', async ({ page }) => {
      const calendarPage = new CalendarUiEnhancementsPage(page);

      await calendarPage.selectProperty(property.name);

      await expect(calendarPage.propertyMenuPanel()).toHaveCount(0, { timeout: UI_TIMEOUT });
      await expect(page.locator('#calendarPropertyButton .pill-label'))
        .toHaveText(property.name as string, { timeout: UI_TIMEOUT });
    });
  });

  // =======================================================================
  // CB. Calendars multi-select (#1209) — 4 tests
  // The calendars dropdown replaces the sidebar's calendar list. It stays
  // open while calendars are checked, and its button label takes the
  // mock-up's three forms.
  // =======================================================================
  test.describe('Calendars dropdown — multi-select', () => {
    test('CB1: Vælg alle / Ryd drive the button label, and the panel stays open', async ({ page }) => {
      const calendarPage = new CalendarUiEnhancementsPage(page);

      await calendarPage.openBoardMenu();

      await calendarPage.boardMenuPanel().locator('#calendarBoardsClear').click();
      // Still open: the panel stops click propagation so MatMenu's
      // close-on-click never fires for a multi-select gesture.
      await expect(calendarPage.boardMenuPanel()).toBeVisible({ timeout: UI_TIMEOUT });
      await expect(calendarPage.boardMenuPanel().locator('.board-checkbox.active'))
        .toHaveCount(0, { timeout: UI_TIMEOUT });
      // "Alle kalendere", NOT "vælg en kalender": an empty filter is "no
      // filter" server-side (GetTasksForWeek only narrows when BoardIds is
      // non-empty), so the grid is showing every calendar and the label says so.
      await expect(page.locator('#calendarBoardsButton .pill-label'))
        .toHaveText('Alle kalendere', { timeout: UI_TIMEOUT });

      // The label's three forms depend on how many calendars the property has,
      // so derive the expectation from the rendered rows rather than assuming
      // the seed's count: one calendar names itself, several read "Alle
      // kalendere" once every one is checked.
      const rows = calendarPage.boardMenuPanel().locator('.board-item');
      const rowCount = await rows.count();
      expect(rowCount).toBeGreaterThan(0);
      const soleName = ((await rows.first().locator('.board-name').textContent()) ?? '').trim();

      await calendarPage.boardMenuPanel().locator('#calendarBoardsSelectAll').click();
      await expect(calendarPage.boardMenuPanel()).toBeVisible({ timeout: UI_TIMEOUT });
      await expect(calendarPage.boardMenuPanel().locator('.board-checkbox.active'))
        .toHaveCount(rowCount, { timeout: UI_TIMEOUT });
      await expect(page.locator('#calendarBoardsButton .pill-label'))
        .toHaveText(rowCount === 1 ? soleName : 'Alle kalendere', { timeout: UI_TIMEOUT });

      await calendarPage.closeBoardMenu();
    });

    test('CB2: Escape closes the calendars dropdown', async ({ page }) => {
      const calendarPage = new CalendarUiEnhancementsPage(page);

      await calendarPage.openBoardMenu();
      await page.keyboard.press('Escape');
      await expect(calendarPage.boardMenuPanel()).toHaveCount(0, { timeout: UI_TIMEOUT });
    });

    test('CB3: arrow keys move through the calendar rows and Enter toggles one', async ({ page }) => {
      const calendarPage = new CalendarUiEnhancementsPage(page);

      await calendarPage.openBoardMenu();
      // Every row is a real mat-menu-item, so the panel's FocusKeyManager owns
      // them: MatMenu focuses the first item on open ("Vælg alle"), and
      // ArrowDown walks the list in DOM order. Two steps land on the first
      // calendar row (Vælg alle -> Ryd -> first row).
      const firstRow = calendarPage.boardMenuPanel().locator('.board-row-toggle').first();
      await page.keyboard.press('ArrowDown');
      await page.keyboard.press('ArrowDown');
      await expect(firstRow).toBeFocused({ timeout: UI_TIMEOUT });

      const checkedBefore = await firstRow.getAttribute('aria-checked');
      await page.keyboard.press('Enter');
      await expect(firstRow).toHaveAttribute(
        'aria-checked',
        checkedBefore === 'true' ? 'false' : 'true',
        { timeout: UI_TIMEOUT }
      );

      await calendarPage.closeBoardMenu();
    });

    test('CB4: the row actions trigger is arrow-key reachable and opens its menu', async ({ page }) => {
      const calendarPage = new CalendarUiEnhancementsPage(page);

      await calendarPage.openBoardMenu();
      // Item order is DOM order: Vælg alle, Ryd, [row toggle, row ⋮], ...
      // The ⋮ is a mat-menu-item submenu trigger, so it joins the panel's
      // FocusKeyManager (as a plain icon-button it was skipped entirely) and
      // Right-Arrow opens it — MatMenuTrigger._handleKeydown's submenu branch.
      await page.keyboard.press('ArrowDown');
      await page.keyboard.press('ArrowDown');
      await page.keyboard.press('ArrowDown');

      const actions = calendarPage.boardMenuPanel().locator('.board-menu-btn').first();
      await expect(actions).toBeFocused({ timeout: UI_TIMEOUT });
      // Focus must not land on something invisible.
      await expect(actions).toBeVisible({ timeout: UI_TIMEOUT });

      await page.keyboard.press('ArrowRight');
      // #1210 replaced the inline rename form that used to open here with the
      // three actions Rediger / Dupliker / Slet, each of which hands over to a
      // dialog.
      const actionsPanel = calendarPage.boardActionsPanel();
      await expect(actionsPanel.locator('.board-action-edit')).toBeVisible({ timeout: UI_TIMEOUT });
      await expect(actionsPanel.locator('.board-action-duplicate')).toBeVisible({ timeout: UI_TIMEOUT });
      await expect(actionsPanel.locator('.board-action-delete')).toBeVisible({ timeout: UI_TIMEOUT });

      // Escape must close this submenu — and ONLY this submenu. The CDK keyboard
      // dispatcher hands the event to the top-most overlay, and MatMenu forwards
      // a close to its parent for 'click'/'tab' but not for 'keydown', so the
      // calendars panel is still open underneath.
      await page.keyboard.press('Escape');
      await expect(actionsPanel).toHaveCount(0, { timeout: UI_TIMEOUT });
      await expect(page.locator('#calendarBoardsButton')).toHaveAttribute('aria-expanded', 'true', {
        timeout: UI_TIMEOUT,
      });

      await calendarPage.closeBoardMenu();
    });
  });

  // =======================================================================
  // G. Sticky day-of-week header (regression for cd637cbd) — 2 tests
  // The mtx-grid host had `overflow: hidden` from @ng-matero/extensions,
  // which captured `position: sticky` on the header row and made it scroll
  // with content instead of staying pinned to the wrapper top. The SCSS fix
  // adds `&,` to the overflow override so the host becomes overflow:visible
  // and sticky resolves to the actual scrolling .week-grid-wrapper.
  // =======================================================================
  test.describe('Calendar — sticky day-of-week header', () => {
    test('G1: week view — header stays pinned at partial and max scroll', async ({ page }) => {
      const calendarPage = new CalendarUiEnhancementsPage(page);

      // Week is the default viewMode in calendar-container.component.ts; just
      // wait for the grid to render before measuring.
      await page.locator('app-calendar-week-grid').waitFor({ state: 'visible', timeout: 10000 });
      await page.waitForTimeout(500);

      await calendarPage.assertHeaderStaysSticky('partial');
      await calendarPage.assertHeaderStaysSticky('max');
    });

    test('G2: day view — header stays pinned at partial and max scroll', async ({ page }) => {
      const calendarPage = new CalendarUiEnhancementsPage(page);

      await calendarPage.switchToDayView();
      // Re-wait after the view switch — Angular re-instantiates the
      // <app-calendar-week-grid> when *ngSwitchCase flips from 'week' to 'day'.
      await page.locator('app-calendar-week-grid').waitFor({ state: 'visible', timeout: 10000 });
      await page.waitForTimeout(500);

      // Reset scrollTop in case the wrapper inherited a non-zero offset
      // from prior interactions in the same beforeEach session.
      await calendarPage
        .getWeekGridWrapper()
        .evaluate(el => { (el as HTMLElement).scrollTop = 0; });

      await calendarPage.assertHeaderStaysSticky('partial');
      await calendarPage.assertHeaderStaysSticky('max');
    });
  });

  // =======================================================================
  // H. View-switch preserves the navigated week (regression for the
  //    currentDate-reset removal). Switching from week → day or week →
  //    schedule used to snap currentDate back to today; it now snaps to
  //    Monday of the currently-viewed week. Schedule-view chevron also
  //    advances 7 days per click (was 1).
  // =======================================================================
  test.describe('Calendar — view-switch preserves navigated week', () => {
    // Test-side helpers (kept inline — test-only date math)
    // Local-tz Monday of the current week. Mirrors getMondayOfWeek in
    // calendar-container.component.ts so the tests reason in the same
    // timezone as the running app.
    function mondayOfThisWeekLocal(): Date {
      const d = new Date();
      d.setHours(0, 0, 0, 0);
      const dow = d.getDay(); // 0=Sun … 6=Sat
      const diff = dow === 0 ? -6 : 1 - dow;
      d.setDate(d.getDate() + diff);
      return d;
    }
    function addDays(d: Date, n: number): Date {
      const out = new Date(d);
      out.setDate(out.getDate() + n);
      return out;
    }
    // Mirror calendar-header.component.ts displayDate format for day/schedule views.
    // The Playwright runtime is da-DK (matches the dev environment).
    function formatLongDate(d: Date, locale = 'da-DK'): string {
      const formatted = d.toLocaleDateString(locale, {
        weekday: 'long', day: 'numeric', month: 'long', year: 'numeric',
      });
      return formatted.charAt(0).toUpperCase() + formatted.slice(1);
    }

    test('H1: schedule view preserves the navigated week (not today)', async ({ page }) => {
      const calendarPage = new CalendarUiEnhancementsPage(page);
      await page.locator('app-calendar-week-grid').waitFor({ state: 'visible', timeout: 10000 });

      // Navigate two weeks forward in week view
      await calendarPage.navigateToNextWeek();
      await calendarPage.navigateToNextWeek();

      // Switch to schedule (Tidsplan)
      await calendarPage.switchToScheduleView();

      // Header should now show the Monday of (today's-week + 14d), in long format
      const expected = formatLongDate(addDays(mondayOfThisWeekLocal(), 14));
      const actual = await calendarPage.getCalendarHeaderDateText();
      expect(actual).toBe(expected);
    });

    test('H2: day view lands on Monday of the navigated week', async ({ page }) => {
      const calendarPage = new CalendarUiEnhancementsPage(page);
      await page.locator('app-calendar-week-grid').waitFor({ state: 'visible', timeout: 10000 });

      await calendarPage.navigateToNextWeek();
      await calendarPage.navigateToNextWeek();

      await calendarPage.switchToDayView();

      const expectedMonday = addDays(mondayOfThisWeekLocal(), 14);
      const expectedHeader = formatLongDate(expectedMonday);
      const actualHeader = await calendarPage.getCalendarHeaderDateText();
      expect(actualHeader).toBe(expectedHeader);

      // The single day-grid column header should also show that Monday's date.
      // Post-redesign the header is a two-line stack: uppercase locale short
      // weekday in .day-header-weekday on line 1, bare day-of-month in
      // .day-header-number on line 2 (see calendar-week-grid.component.html
      // dayHeaderTpl). Query both sub-elements directly so the assertion
      // isn't coupled to innerText line-break behaviour, and derive the
      // expected weekday via toLocaleDateString({weekday: 'short'}) — same
      // call production's getWeekdayShort uses — so a future Intl/locale
      // change updates expected + actual in lockstep instead of failing
      // here on a hard-coded "MAN.". Locale follows the rest of this suite
      // (formatLongDate, line 575) which the test environment runs as 'da-DK'.
      const dayCol = page
        .locator('app-calendar-week-grid .mat-mdc-header-cell:not(.mat-column-time-axis)')
        .first();
      const expectedWeekdayShort = expectedMonday
        .toLocaleDateString('da-DK', { weekday: 'short' })
        .toUpperCase();
      await expect(dayCol.locator('.day-header-weekday')).toHaveText(expectedWeekdayShort);
      await expect(dayCol.locator('.day-header-number')).toHaveText(
        String(expectedMonday.getDate())
      );
    });

    test('H3: schedule chevron advances one week per click', async ({ page }) => {
      const calendarPage = new CalendarUiEnhancementsPage(page);
      await page.locator('app-calendar-week-grid').waitFor({ state: 'visible', timeout: 10000 });

      // Get into schedule view at this week's Monday (no navigation yet)
      await calendarPage.switchToScheduleView();
      const before = await calendarPage.getCalendarHeaderDateText();
      expect(before).toBe(formatLongDate(mondayOfThisWeekLocal()));

      // One chevron click should advance 7 days (NOT 1 day, post-fix)
      await calendarPage.navigateToNextWeek();

      const after = await calendarPage.getCalendarHeaderDateText();
      expect(after).toBe(formatLongDate(addDays(mondayOfThisWeekLocal(), 7)));
    });

    // Mirror calendar-header.component.ts displayDate for WEEK view: locale
    // month names untouched (da-DK ⇒ lowercase, never capitalized); a week
    // straddling a month border names both months ("juni - juli 2026"); a
    // year border keeps each month's own year ("december 2026 - januar 2027").
    // See 2026-07-15-calendar-week-title-two-months-design.md.
    function formatWeekTitle(monday: Date, locale = 'da-DK'): string {
      const sunday = addDays(monday, 6);
      const m1 = monday.toLocaleDateString(locale, { month: 'long' });
      const m2 = sunday.toLocaleDateString(locale, { month: 'long' });
      const y1 = monday.getFullYear();
      const y2 = sunday.getFullYear();
      if (m1 === m2 && y1 === y2) return `${m1} ${y1}`;
      if (y1 === y2) return `${m1} - ${m2} ${y1}`;
      return `${m1} ${y1} - ${m2} ${y2}`;
    }

    test('H4: week title is lowercase and names both months on border weeks', async ({ page }) => {
      const calendarPage = new CalendarUiEnhancementsPage(page);
      await page.locator('app-calendar-week-grid').waitFor({ state: 'visible', timeout: 10000 });

      // Current week: title must match the rule exactly — in particular the
      // month name keeps the locale's lowercase (no manual capitalization).
      let monday = mondayOfThisWeekLocal();
      const initial = await calendarPage.getCalendarHeaderDateText();
      expect(initial).toBe(formatWeekTitle(monday));
      expect(initial.charAt(0)).toBe(initial.charAt(0).toLowerCase());

      // Walk forward to the next month-border week (always within 5 steps)
      // and assert both month names appear, joined by the spaced hyphen.
      let steps = 0;
      while (monday.getMonth() === addDays(monday, 6).getMonth() && steps < 5) {
        await calendarPage.navigateToNextWeek();
        monday = addDays(monday, 7);
        steps++;
      }
      expect(monday.getMonth()).not.toBe(addDays(monday, 6).getMonth());
      const crossTitle = await calendarPage.getCalendarHeaderDateText();
      expect(crossTitle).toBe(formatWeekTitle(monday));
      expect(crossTitle).toContain(' - ');
    });

    test('H5: day view from the CURRENT week lands on today (dags dato)', async ({ page }) => {
      const calendarPage = new CalendarUiEnhancementsPage(page);
      await page.locator('app-calendar-week-grid').waitFor({ state: 'visible', timeout: 10000 });

      // NO navigation — the visible week is the current week. Switching to
      // day view must show today, not the week's Monday (2026-07-17 design:
      // "Når jeg i kalenderen står i ugevisning og vælger Dag, så skal dags
      // dato vises"). H2 keeps covering the navigated-week → Monday case.
      await calendarPage.switchToDayView();

      const today = new Date();
      today.setHours(0, 0, 0, 0);
      const actualHeader = await calendarPage.getCalendarHeaderDateText();
      expect(actualHeader).toBe(formatLongDate(today));

      // The single day-grid column header shows today's weekday + number
      // (same two-line stack assertions as H2).
      const dayCol = page
        .locator('app-calendar-week-grid .mat-mdc-header-cell:not(.mat-column-time-axis)')
        .first();
      const expectedWeekdayShort = today
        .toLocaleDateString('da-DK', { weekday: 'short' })
        .toUpperCase();
      await expect(dayCol.locator('.day-header-weekday')).toHaveText(expectedWeekdayShort);
      await expect(dayCol.locator('.day-header-number')).toHaveText(String(today.getDate()));
    });
  });

  // =======================================================================
  // I. Edit-mode reconstructs custom multi-day weekly rules. Regression
  //    coverage for Layer 3 of the calendar custom-repeat reconstruction
  //    feature: Layer 1 added RepeatWeekdaysCsv to AreaRulePlanning;
  //    Layer 2 surfaced it on the response DTO + accepted it on
  //    create/update; Layer 3 (this test) verifies the modal reconstructs
  //    a CalendarRepeatMeta from the persisted fields and lands on the
  //    synthesized 'customCurrent' option with the readable summary.
  // =======================================================================
  test.describe('Edit-mode meta reconstruction (custom multi-day weekly)', () => {
    test('I1: edit-mode reconstructs custom multi-day weekly', async ({ page }) => {
      const calendarPage = new CalendarUiEnhancementsPage(page);
      const eventTitle = `I1-${generateRandmString(5)}`;

      // ----- Step 1: open create-modal at Monday slot -----------------
      // openCreateModalAt9AM advances one week then clicks Monday@9. The
      // create-modal's Repeat dropdown defaults to 'none' which is what
      // we want to override.
      await calendarPage.openCreateModalAt9AM();
      await page.locator('#calendarEventTitle').fill(eventTitle);
      // Backend validation requires eForm + planning tag + at least one
      // assignee — same pattern as createSimpleEvent in calendar-resize.spec.ts.
      const eform = page.locator('#calendarEventEform');
      await eform.click();
      await page.locator('.ng-dropdown-panel').waitFor({ state: 'visible', timeout: 5000 });
      await page.locator('.ng-dropdown-panel .ng-option').first().click();
      await page.waitForTimeout(300);
      const planningTag = page.locator('#calendarEventPlanningTag');
      await planningTag.click();
      await page.locator('.ng-dropdown-panel').waitFor({ state: 'visible', timeout: 5000 });
      await page.locator('.ng-dropdown-panel .ng-option').first().click();
      await page.waitForTimeout(300);
      const assignee = page.locator('#calendarEventAssignee');
      await assignee.click();
      await page.locator('.ng-dropdown-panel').waitFor({ state: 'visible', timeout: 5000 });
      await assigneeWorkerOptions(page).first().click();
      await page.locator('#calendarEventTitle').click();
      await page.waitForTimeout(300);

      // ----- Step 2: open repeat dropdown → Tilpasset… ----------------
      // The repeat select is [searchable]="false", so click .ng-select-container.
      const repeatRow = page
        .locator('.gcal-row')
        .filter({ has: page.locator('mat-icon.gcal-icon:has-text("sync")') });
      await repeatRow.locator('.ng-select-container').first().click();
      await page.locator('.ng-dropdown-panel').waitFor({ state: 'visible', timeout: 5000 });
      // Custom is always the LAST repeat option per
      // calendar-repeat.service.buildRepeatSelectOptions ordering.
      await page.locator('.ng-dropdown-panel .ng-option').last().click();

      // ----- Step 3: configure custom rule -----------------------------
      // Custom-repeat dialog opens. Set step=2, unit defaults to 'week'.
      await page
        .locator('.custom-repeat-dialog')
        .waitFor({ state: 'visible', timeout: 10000 });
      const stepInput = page.locator('.custom-repeat-dialog .step-input input');
      await fillInDialog(page, stepInput, '2');

      // Pick Mon+Wed+Fri. Monday is auto-active when opening fresh against
      // a Monday slot date — toggle Wednesday and Friday on, leave Monday on,
      // turn the rest off (Tuesday/Thursday should already be off, but be
      // defensive in case the modal reseeds them in the future).
      const dayCircles = page.locator('.custom-repeat-dialog .day-circle');
      // Order in the modal is Mon, Tue, Wed, Thu, Fri, Sat, Sun.
      // Ensure each circle's active state matches the desired set.
      const expectedActive = [true, false, true, false, true, false, false];
      for (let i = 0; i < 7; i++) {
        const circle = dayCircles.nth(i);
        const cls = (await circle.getAttribute('class')) ?? '';
        const isActive = cls.split(/\s+/).includes('active');
        if (isActive !== expectedActive[i]) {
          await circle.click();
        }
      }

      // End mode "Efter" + afterCount = 6.
      await page
        .locator('.custom-repeat-dialog .end-option')
        .filter({ has: page.locator('mat-radio-button[value="after"]') })
        .locator('mat-radio-button')
        .click();
      await page.waitForTimeout(200);
      await fillInDialog(page, page.locator('.custom-repeat-dialog .count-input input'), '6');

      // Færdig (Done) — closes the modal, syncs meta back to parent.
      await page.locator('.custom-repeat-dialog .btn-done-gcal').click();
      await page
        .locator('.custom-repeat-dialog')
        .waitFor({ state: 'detached', timeout: 5000 });

      // ----- Step 4: verify dropdown collapsed value -------------------
      // The `customCurrent` option should now render the formatted Danish
      // label "Hver 2. uge: mandag, onsdag og fredag", followed by the
      // "after 6" end condition ", 6 gange" (#1293).
      const dropdownValue = page
        .locator('.gcal-row')
        .filter({ has: page.locator('mat-icon.gcal-icon:has-text("sync")') })
        .locator('.ng-value-label')
        .first();
      await expect(dropdownValue).toHaveText('Hver 2. uge: mandag, onsdag og fredag, 6 gange');

      // ----- Step 5: save -----------------------------------------------
      const createWait = page.waitForResponse(
        r => r.url().includes('/api/backend-configuration-pn/calendar/tasks')
          && !r.url().includes('/tasks/week')
          && !r.url().includes('/tasks/move')
          && !r.url().includes('/tasks/resize')
          && r.request().method() === 'POST',
        { timeout: 30000 }
      );
      await page.locator('#calendarEventSaveBtn').click();
      await createWait;
      await page.waitForTimeout(1500);

      // ----- Step 6: full page reload ----------------------------------
      // Reload the calendar route directly so we exercise the GET-back path
      // (week tasks → mapper → DTO → frontend reconstruction).
      await calendarPage.goToCalendar();
      const folderResponsePromise = page.waitForResponse(
        r => r.url().includes('/api/backend-configuration-pn/properties/get-folder-dtos'),
        { timeout: 60000 }
      );
      await calendarPage.selectProperty(property.name);
      await folderResponsePromise.catch(() => undefined);
      await page.waitForTimeout(1500);
      // The event was created on next-week's Monday. Since #1303 the reload
      // reopens the remembered week (and re-picking the same property keeps
      // it), so the view is already on that week — navigating again would
      // land on the rule's NEXT occurrence two weeks out instead.

      // ----- Step 7: open the seeded event in edit mode ----------------
      const block = page.locator('.task-block').filter({ hasText: eventTitle }).first();
      await block.waitFor({ state: 'visible', timeout: 10000 });
      await block.click();
      await calendarPage.getPreviewEditButton().waitFor({ state: 'visible', timeout: 10000 });
      await calendarPage.getPreviewEditButton().click();
      await page.locator('#calendarEventTitle').waitFor({ state: 'visible', timeout: 10000 });

      // ----- Step 8: assert reconstructed dropdown summary --------------
      const reopenedDropdownValue = page
        .locator('.gcal-row')
        .filter({ has: page.locator('mat-icon.gcal-icon:has-text("sync")') })
        .locator('.ng-value-label')
        .first();
      await expect(reopenedDropdownValue)
        .toHaveText('Hver 2. uge: mandag, onsdag og fredag, 6 gange');

      // ----- Step 9: open Tilpasset… and verify modal pre-population ---
      const repeatRow2 = page
        .locator('.gcal-row')
        .filter({ has: page.locator('mat-icon.gcal-icon:has-text("sync")') });
      await repeatRow2.locator('.ng-select-container').first().click();
      await page.locator('.ng-dropdown-panel').waitFor({ state: 'visible', timeout: 5000 });
      // Pick the actual 'custom' option (Tilpasset…) — last in the list.
      // Its meta is undefined in the option list; the click triggers
      // valueChanges → onRepeatChange → opens the dialog hydrated from
      // customRepeatMeta (which was set by reconstructMetaFromTask in ngOnInit).
      await page.locator('.ng-dropdown-panel .ng-option').last().click();

      await page
        .locator('.custom-repeat-dialog')
        .waitFor({ state: 'visible', timeout: 10000 });

      // Frequency should be 2.
      const stepInput2 = page.locator('.custom-repeat-dialog .step-input input');
      expect(await stepInput2.inputValue()).toBe('2');

      // Unit shows "uge" (Danish for week).
      const unitLabel = page
        .locator('.custom-repeat-dialog .unit-select .ng-value-label')
        .first();
      await expect(unitLabel).toHaveText('uge');

      // Mon (idx 0), Wed (idx 2), Fri (idx 4) active; others inactive.
      const dayCircles2 = page.locator('.custom-repeat-dialog .day-circle');
      const expectedActive2 = [true, false, true, false, true, false, false];
      for (let i = 0; i < 7; i++) {
        const cls = (await dayCircles2.nth(i).getAttribute('class')) ?? '';
        const isActive = cls.split(/\s+/).includes('active');
        expect(isActive, `weekday circle index=${i} expected active=${expectedActive2[i]}, got=${isActive}`)
          .toBe(expectedActive2[i]);
      }

      // End mode "Efter" radio is checked (mat-radio uses .mat-mdc-radio-checked
      // on the matching <mat-radio-button>).
      const afterOption = page
        .locator('.custom-repeat-dialog .end-option')
        .filter({ has: page.locator('mat-radio-button[value="after"]') });
      await expect(afterOption.locator('mat-radio-button.mat-mdc-radio-checked'))
        .toHaveCount(1);

      // afterCount field shows 6.
      const countInput = page.locator('.custom-repeat-dialog .count-input input');
      expect(await countInput.inputValue()).toBe('6');

      // Cancel out so we don't disturb the row on close.
      await page.locator('.custom-repeat-dialog .btn-cancel-gcal').click();
      await page
        .locator('.custom-repeat-dialog')
        .waitFor({ state: 'detached', timeout: 5000 });
      await calendarPage.closeEventModal();
    });
  });

  // -----------------------------------------------------------------------
  // N. Now-line (current-time indicator) stacking — regression lock for
  //    PR #992: the red timeline must render in FRONT of task tiles
  //    ("Tidslinje skal ligge forrest ift. grid"). A clicked/raised tile
  //    gets z-index 999 (calendar-task-block.component.ts click-to-raise);
  //    the now-line sits at z-index 1000 (calendar-week-grid.component.scss
  //    .now-line). Both resolve in the same stacking context
  //    (.day-cell-content), so comparing computed z-indexes is a faithful
  //    proxy for paint order.
  // =======================================================================
  test.describe('Calendar — now-line above task tiles', () => {
    test('N1: now-line is visible today and stacks above raised tiles', async ({ page }) => {
      await page.locator('app-calendar-week-grid').waitFor({ state: 'visible', timeout: 10000 });

      // Exactly one line — rendered only in today's column of the current week.
      const nowLine = page.locator('app-calendar-week-grid .now-line');
      await expect(nowLine).toHaveCount(1);
      await expect(nowLine).toBeVisible();

      const zIndex = await nowLine.evaluate(
        el => parseInt(getComputedStyle(el).zIndex, 10)
      );
      const RAISED_TILE_Z = 999; // calendar-task-block.component.ts raise value
      expect(zIndex).toBeGreaterThan(RAISED_TILE_Z);
    });

    test('N2: now-line disappears when navigating away from the current week', async ({ page }) => {
      await page.locator('app-calendar-week-grid').waitFor({ state: 'visible', timeout: 10000 });
      const calendarPage = new CalendarUiEnhancementsPage(page);

      await calendarPage.navigateToNextWeek();
      await expect(page.locator('app-calendar-week-grid .now-line')).toHaveCount(0);
    });
  });
});
