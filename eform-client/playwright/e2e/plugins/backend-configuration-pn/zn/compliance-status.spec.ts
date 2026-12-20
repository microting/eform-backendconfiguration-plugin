import { test, expect } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, loginAs } from '../archive-api-helpers';
import { dialogReady, fillInDialog } from '../dialog-helpers';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT } from '../wait-helpers';
import { MILJOETILSYN, propertyIdByName, seedPropertiesAndWorkers, today, workerGroupByName } from './compliance-control-sets.helpers';
import { VANDSYSTEM, isApi, setComplianceModule, waitForSidebar } from './compliance-module.helpers';
import {
  ADHOC_API,
  ADHOC_URL,
  EARLIEST_FROM,
  OfficeForm,
  OfficeResult,
  STATUS_TEXT,
  StatusRounds,
  StatusSeed,
  StatusSet,
  armApiCall,
  controlRow,
  drillDownToRounds,
  expectApiCall,
  expectDoneRound,
  expectNumbers,
  expectOpenRound,
  initialsOf,
  isStatusList,
  isStatusRounds,
  isStatusSet,
  officeRegistrationApi,
  openStatusPage,
  periodOf,
  pickRounds,
  propertyRow,
  registerRoundViaApi,
  roundRow,
  seedRunningControl,
  setRow,
  setRows,
  shownDate,
  statusRoundsViaApi,
} from './compliance-status.helpers';

/**
 * Part 4 of the Compliance module switched ON (shard zn): the "Status" tab and "Udfør fra kontoret".
 *
 * Setup turns the switch on through the API as the first user, seeds a property with a worker group and a worker, rolls
 * Microting's locked set "Miljøtilsyn" out to it, starts its control "Vandsystem", moves the control's task two months
 * back (the task list's backfill makes one round per past month, all due and "Ikke udført") and registers the oldest
 * due round from the office through the API: that round is the done one, the newest due round the missed one. Teardown
 * turns the switch off again. The tests build on each other (the last registers the round the others leave open), so
 * they run serially.
 *
 * compliance-status-off.spec.ts sorts just before this file and sets the switch off itself, so neither depends on
 * another spec's teardown.
 */

// Each budget is the sum of the worst bounds of what the hook or test does (sign-in up to a minute; API_TIMEOUT 30 s;
// SLOW_API_TIMEOUT 60 s for SDK-backed calls), so a hang is named by its own wait long before the budget ends.
const BUDGET = {
  // Sign-in 1 min; a property, a group and a worker through the pages 8 min (the budget part 3's setup gives the same
  // seed); about fourteen API calls, most SDK-backed (switch, rollout, run x2, start, task list, preview, backdate x2,
  // rounds, office form, registration x2): 15 min.
  SETUP: 1440000,
  // Token 30 s, the switch (SLOW_API_TIMEOUT) and its read-back (API_TIMEOUT): 3 min.
  TEARDOWN: 180000,
  // Sign-in, the page's list call, and one more list call for another period: 5 min.
  SET_TABLE: 300000,
  // Sign-in 1 min, the page (goto and list), the custom period's list, the set and the rounds, each up to
  // SLOW_API_TIMEOUT: 7 min.
  DRILL_DOWN: 420000,
  // The drill-down (5 min), the dialog's form, the registration (two SLOW_API_TIMEOUT), the page's reloads (parallel),
  // the Adhoc task and the final rounds read: 12 min.
  REGISTER: 720000,
} as const;

const rand = generateRandmString(6);
const property = {
  name: `KS Status ${rand}`, chrNumber: generateRandmString(5), address: generateRandmString(5), cvrNumber: '1111111',
};
const group = `KS-status-${rand}`;
const worker = {
  name: `KSs${rand}`, surname: 'Medarbejder', language: 'Dansk', workerEmail: `ks-s-${rand.toLowerCase()}@example.com`,
};
const INITIALS = initialsOf(worker.name, worker.surname);
const DEVIATION_FIELD = VANDSYSTEM.fieldLabels[0];
const NUMBER_FIELD = VANDSYSTEM.fieldLabels[1];
const DEVIATION_NOTE = `Drikkenipler lækker ${rand}`;

let token = '';
let seed: StatusSeed | null = null;
/** The round registered through the API in the setup, the one the last test registers, and the rounds that were due. */
let doneRoundId = 0;
let missedRoundId = 0;
let dueTotal = 0;

function seeded(): StatusSeed {
  expect(seed, 'the setup seeded the control').not.toBeNull();
  return seed!;
}

test.describe('The Status tab and "Udfør fra kontoret", switched on', () => {
  test.describe.configure({ mode: 'serial' });

  test.beforeAll(async ({ browser }) => {
    test.setTimeout(BUDGET.SETUP);
    const page = await browser.newPage();
    try {
      token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
      await setComplianceModule(page.request, token, true);
      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);
      await seedPropertiesAndWorkers(page, [property], [{ property: property.name, group, worker }]);
      const propertyId = await propertyIdByName(page.request, token, property.name);
      const groupId = (await workerGroupByName(page.request, token, group, propertyId)).id;
      seed = await seedRunningControl(page.request, token,
        { propertyId, propertyName: property.name, groupId, rolloutName: `KS Status ${rand}` });
      dueTotal = seed.dueRounds.length;

      // By date: the oldest due round is the done one, the newest the missed one.
      const picked = pickRounds(seed.dueRounds);
      doneRoundId = picked.done.complianceId;
      missedRoundId = picked.missed.complianceId;
      expect(doneRoundId, 'two different rounds').not.toBe(missedRoundId);
      await registerRoundViaApi(page.request, token, doneRoundId);
    } finally {
      await page.close();
    }
  });

  test.afterAll(async ({ request }) => {
    test.setTimeout(BUDGET.TEARDOWN);
    await setComplianceModule(request, token, false);
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  test('the set table shows Miljøtilsyn first with its lock, and a period change reloads through control-status',
    async ({ page }) => {
      test.setTimeout(BUDGET.SET_TABLE);
      const year = new Date().getFullYear();
      const opened = await openStatusPage(page);
      expect({ from: opened.from, to: opened.to }, '"År til dato" is 1 January to today')
        .toEqual({ from: `${year}-01-01`, to: today() });
      expect(opened.sets[0], 'the server lists the locked set first').toMatchObject({ name: MILJOETILSYN, isLocked: true });

      const first = setRows(page).nth(0);
      await expect(first.locator('b'), 'the first row is Miljøtilsyn').toHaveText(MILJOETILSYN, { timeout: UI_TIMEOUT });
      await expect(first.locator('mat-icon.status-lock'), 'with its lock').toHaveCount(1, { timeout: UI_TIMEOUT });
      await expect(page.locator('#complianceStatusTable mat-icon.status-lock'), 'a lock on each locked set only')
        .toHaveCount(opened.sets.filter(s => s.isLocked).length, { timeout: UI_TIMEOUT });
      await expect(first.locator('td').nth(1), 'Ejendomme').toHaveText(String(opened.sets[0].propertyCount),
        { timeout: UI_TIMEOUT });
      await expectNumbers(first, opened.sets[0].numbers, 'Miljøtilsyn, år til dato');

      // "Kalenderår <sidste år>": the table reads the set list again for that year.
      const { model: reloaded } = await expectApiCall<typeof opened.sets>(page, 'GET control-status for last calendar year',
        r => isStatusList(r) && periodOf(r).from === `${year - 1}-01-01` && periodOf(r).to === `${year - 1}-12-31`,
        () => page.locator('#complianceStatusPeriod').selectOption('lastYear', { timeout: UI_TIMEOUT }));
      await expect(setRows(page), 'the table shows the sets of the new period').toHaveCount(reloaded.length,
        { timeout: UI_TIMEOUT });
      await expectNumbers(setRow(page, reloaded[0].setId), reloaded[0].numbers, 'Miljøtilsyn, last year');
      await expect(setRow(page, seeded().setId).locator('b'), 'the set is still there').toHaveText(MILJOETILSYN,
        { timeout: UI_TIMEOUT });
    });

  test('drill down to a control and its rounds: a done round with initials, a missed one as Ikke udført',
    async ({ page }) => {
      test.setTimeout(BUDGET.DRILL_DOWN);
      const s = seeded();
      await openStatusPage(page);
      const rounds = await drillDownToRounds(page, s, property.name);

      const done = rounds.rounds.find(r => r.complianceId === doneRoundId);
      const missed = rounds.rounds.find(r => r.complianceId === missedRoundId);
      expect(done, 'the registered round is in the panel').toMatchObject({ done: true });
      expect(missed, 'the open round is in the panel').toMatchObject({ done: false, due: true, canRegister: true });
      expect(rounds.rounds.filter(r => r.due && !r.done).length, 'the due rounds not done').toBe(dueTotal - 1);

      const panel = page.locator('#complianceStatusRoundsPanel');
      await expect(panel.locator('.status-panel__title')).toHaveText(VANDSYSTEM.name, { timeout: UI_TIMEOUT });
      await expect(panel.locator('.status-panel__property')).toHaveText(property.name, { timeout: UI_TIMEOUT });
      await expect(panel.locator('#complianceStatusSubControls .tag'), 'the template\'s fields are the sub-controls')
        .toHaveText(rounds.subControls.map(c => c.label), { timeout: UI_TIMEOUT });
      expect(rounds.subControls.map(c => c.label).sort(), 'the sub-controls are the template\'s fields')
        .toEqual([...VANDSYSTEM.fieldLabels].sort());

      // Every round is shown, newest first, as the server sent them.
      const shown = panel.locator('.status-round');
      await expect(shown).toHaveCount(rounds.rounds.length, { timeout: UI_TIMEOUT });
      expect(await shown.evaluateAll(els => els.map(el => Number(el.getAttribute('data-compliance-id')))),
        'the rounds in the panel, in order').toEqual(rounds.rounds.map(r => r.complianceId));

      // The setup registered the done round from the office; the missed one nobody did.
      await expectDoneRound(page, done!, INITIALS, true);
      await expectOpenRound(page, missed!);

      // The control's row carries the numbers of the same period: one done of the due ones.
      const control = controlRow(page, s.linkId);
      await expect(control.locator('td').nth(0)).toContainText(VANDSYSTEM.name, { timeout: UI_TIMEOUT });
      await expect(control.locator('td').nth(3), 'Udført of the control').toContainText(`1/${dueTotal}`,
        { timeout: UI_TIMEOUT });
      await expect(control.locator('td').nth(5), 'Ikke udført of the control')
        .toContainText(new RegExp(`^\\s*${dueTotal - 1}\\b`), { timeout: UI_TIMEOUT });
    });

  test('register the missed round from the office with one deviation', async ({ page }) => {
    test.setTimeout(BUDGET.REGISTER);
    const s = seeded();
    const dialog = page.locator('mat-dialog-container');
    let before!: StatusRounds;
    let form!: OfficeForm;

    await test.step('open the dialog from the red chip', async () => {
      await openStatusPage(page);
      before = await drillDownToRounds(page, s, property.name);
      const missed = before.rounds.find(r => r.complianceId === missedRoundId);
      expect(missed, 'the round is still open').toMatchObject({ done: false, canRegister: true });

      ({ model: form } = await expectApiCall<OfficeForm>(page, `GET office-registration of round ${missedRoundId}`,
        r => isApi(r, 'GET', officeRegistrationApi(missedRoundId)),
        () => page.locator(`#complianceStatusRegister-${missedRoundId}`).click({ timeout: UI_TIMEOUT })));
      expect(form.alreadyRegistered, 'the round is open').toBe(false);
      await expect(dialog.locator('#complianceOfficeTitle')).toHaveText(STATUS_TEXT.officeTitle, { timeout: UI_TIMEOUT });
      await expect(dialog.locator('#complianceOfficeProperty')).toHaveText(property.name, { timeout: UI_TIMEOUT });
      await expect(dialog.locator('#complianceOfficeControl')).toHaveText(VANDSYSTEM.name, { timeout: UI_TIMEOUT });
      await expect(dialog.locator('#complianceOfficePlanned')).toHaveText(shownDate(missed!.date), { timeout: UI_TIMEOUT });
    });

    const numberField = () => form.fields.find(f => f.label === NUMBER_FIELD)!;
    const deviationField = () => form.fields.find(f => f.label === DEVIATION_FIELD)!;
    const registerBtn = dialog.locator('#complianceOfficeRegisterBtn');

    await test.step('fill in the required number and one deviation with its note', async () => {
      expect(numberField(), `the form has "${NUMBER_FIELD}"`).toBeTruthy();
      expect(deviationField(), `the form has "${DEVIATION_FIELD}"`).toBeTruthy();
      const number = dialog.locator(`#complianceOfficeValue-${numberField().fieldId}`);
      const deviationId = `#complianceOfficeDeviation-${deviationField().fieldId}`;
      const deviation = dialog.locator(deviationId);
      // The checkbox itself is hidden; the visible control is the label.switch around it.
      const deviationSwitch = dialog.locator('label.switch', { has: page.locator(deviationId) });
      const note = dialog.locator(`#complianceOfficeDeviationNote-${deviationField().fieldId}`);
      await expect(registerBtn, 'Registrer waits for the required number').toBeDisabled({ timeout: UI_TIMEOUT });
      await fillInDialog(page, number, '12');
      await expect(registerBtn, 'the number is enough').toBeEnabled({ timeout: UI_TIMEOUT });

      await dialogReady(page, deviationSwitch);
      await deviationSwitch.click({ timeout: UI_TIMEOUT });
      await expect(deviation).toBeChecked({ timeout: UI_TIMEOUT });
      await expect(registerBtn, 'a deviation needs its note').toBeDisabled({ timeout: UI_TIMEOUT });
      await fillInDialog(page, note, DEVIATION_NOTE);
      await expect(registerBtn).toBeEnabled({ timeout: UI_TIMEOUT });
    });

    let result!: OfficeResult;
    let after!: StatusSet;
    let rounds!: StatusRounds;
    await test.step('register: one follow-up, and the page reads the numbers and the panel again', async () => {
      // One POST (the follow-up in Adhoc is made through the SDK), then the table, the open set and the panel.
      const post = armApiCall<OfficeResult>(page, `POST office-registration of round ${missedRoundId}`,
        r => isApi(r, 'POST', officeRegistrationApi(missedRoundId)), SLOW_API_TIMEOUT * 2);
      const list = armApiCall(page, 'GET control-status after the registration', isStatusList);
      const set = armApiCall<StatusSet>(page, 'GET control-status/sets/{id} after the registration',
        r => isStatusSet(r, s.setId));
      const roundsCall = armApiCall<StatusRounds>(page, 'GET the rounds after the registration',
        r => isStatusRounds(r, s.linkId));
      await registerBtn.click({ timeout: UI_TIMEOUT });
      result = (await post()).model;
      expect(result.alreadyRegistered, 'registered now, not before').toBe(false);
      expect(result.warnings, 'nothing went wrong after the registration').toEqual([]);
      expect(result.followUpTaskIds, 'one deviation, one follow-up').toHaveLength(1);
      await expect(dialog, 'the dialog closes').toHaveCount(0, { timeout: UI_TIMEOUT });
      await list();
      after = (await set()).model;
      rounds = (await roundsCall()).model;
    });

    const taskId = () => result.followUpTaskIds[0];
    await test.step('the panel and the numbers show the registration', async () => {
      const done = rounds.rounds.find(r => r.complianceId === missedRoundId)!;
      expect(done).toMatchObject({
        done: true, registeredByOffice: true,
        deviations: [{ fieldId: deviationField().fieldId, text: DEVIATION_NOTE, adhocTaskId: taskId() }],
      });
      await expectDoneRound(page, done, INITIALS, true);
      const deviation = roundRow(page, missedRoundId).locator('.status-round__deviation');
      await expect(deviation).toHaveCount(1, { timeout: UI_TIMEOUT });
      await expect(deviation).toContainText(`${STATUS_TEXT.deviation}: ${DEVIATION_FIELD}`, { timeout: UI_TIMEOUT });
      await expect(deviation).toContainText(DEVIATION_NOTE, { timeout: UI_TIMEOUT });
      await expect(deviation).toContainText(`#${taskId()}`, { timeout: UI_TIMEOUT });
      // The registration's own alert above the panel names the follow-up too.
      await expect(page.locator('#complianceStatusRegistered')).toContainText(`#${taskId()}`, { timeout: UI_TIMEOUT });
      await expect(page.locator(`#complianceStatusRegisteredAdhoc-${taskId()}`)).toHaveText(STATUS_TEXT.openInAdhoc,
        { timeout: UI_TIMEOUT });

      // Two done of the due ones, for the property and the control; the follow-up is open now (not per period).
      const mine = after.properties.find(p => p.id === s.propertyId);
      expect(mine?.numbers, 'the property after the registration').toMatchObject({ done: 2, due: dueTotal, openFollowUps: 1 });
      await expectNumbers(propertyRow(page, s.propertyId), mine!.numbers, `${property.name} after the registration`);
      await expect(controlRow(page, s.linkId).locator('td').nth(3)).toContainText(`2/${dueTotal}`, { timeout: UI_TIMEOUT });
    });

    await test.step('the Adhoc id opens the task', async () => {
      await expectApiCall(page, `GET adhoc/${taskId()}`, r => isApi(r, 'GET', `${ADHOC_API}/${taskId()}`),
        () => page.locator(`#complianceStatusAdhoc-${taskId()}`).click({ timeout: UI_TIMEOUT }));
      await expect(page, 'the link goes to Adhoc with the task').toHaveURL(`${BASE_URL}${ADHOC_URL}?task=${taskId()}`,
        { timeout: UI_TIMEOUT });
      await expect(page.locator('#adhocPanel')).toHaveAttribute('data-task-id', String(taskId()), { timeout: API_TIMEOUT });

      // The API agrees on which rounds are done.
      const final = await statusRoundsViaApi(page.request, token, s.linkId, EARLIEST_FROM, today());
      expect(final.rounds.filter(r => r.done).map(r => r.complianceId).sort(), 'two done rounds')
        .toEqual([doneRoundId, missedRoundId].sort());
    });
  });
});
