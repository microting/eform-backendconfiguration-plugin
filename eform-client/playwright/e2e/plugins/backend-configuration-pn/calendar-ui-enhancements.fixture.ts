import { test } from '@playwright/test';
import { LoginPage } from '../../Page objects/Login.page';
import { generateRandmString } from '../../helper-functions';
import { CalendarUiEnhancementsPage } from './calendar-ui-enhancements.page';
import {
  BackendConfigurationPropertiesPage,
  PropertyCreateUpdate,
} from './BackendConfigurationProperties.page';
import {
  BackendConfigurationPropertyWorkersPage,
  PropertyWorker,
} from './BackendConfigurationPropertyWorkers.page';

/**
 * Shared setup for the calendar UI enhancement specs, which are split over two
 * shards (ze/, zb/) to keep each shard short. Call it first inside a
 * `test.describe.serial`: it registers the login/open-calendar beforeEach, the
 * non-fatal cleanup afterAll and the seed test, and returns the property the
 * calling spec file seeds (each spec file seeds its own).
 */
export function setUpCalendarUiEnhancementsSuite(): { property: PropertyCreateUpdate } {
  // Shared property/worker — created by the first (seed) test, reused by the
  // rest of the suite via `test.describe.serial` semantics. Matches the
  // `l/calendar.spec.ts` pattern (lines 14–58) intentionally.
  const property: PropertyCreateUpdate = {
    name: generateRandmString(5),
    chrNumber: generateRandmString(5),
    address: generateRandmString(5),
    cvrNumber: '1111111',
  };

  const worker: PropertyWorker = {
    name: generateRandmString(5),
    surname: generateRandmString(5),
    language: 'Dansk',
    properties: [property.name],
    workerEmail: generateRandmString(5) + '@test.com',
  };

  let seeded = false;

  test.beforeEach(async ({ page }) => {
    await page.goto('http://localhost:4200');
    await new LoginPage(page).login();
    await page.waitForTimeout(2000);

    const calendarPage = new CalendarUiEnhancementsPage(page);
    await calendarPage.goToCalendar();

    if (seeded) {
      const folderResponsePromise = page.waitForResponse(
        r => r.url().includes('/api/backend-configuration-pn/properties/get-folder-dtos'),
        { timeout: 60000 }
      );
      await calendarPage.selectProperty(property.name);
      await folderResponsePromise.catch(() => undefined);
      await page.waitForTimeout(1000);
    }
  });

  test.afterAll(async ({ browser }) => {
    // browser.newPage() can itself reject — a browser that crashed or got
    // disconnected during a long run — and an exception thrown here escapes the
    // hook and fails the job, which is exactly what this non-fatal teardown
    // exists to prevent. Record it and give up on cleanup instead.
    const page = await browser.newPage().catch((err: any) => {
      console.log(`afterAll cleanup failed (non-fatal): could not open a cleanup page: ${err?.message ?? err}`);
      return undefined;
    });
    if (!page) {
      return;
    }
    const cleanup = async () => {
      await page.goto('http://localhost:4200');
      await new LoginPage(page).login();

      const workersPage = new BackendConfigurationPropertyWorkersPage(page);
      await workersPage.goToPropertyWorkers();
      await page.waitForTimeout(1000);
      await workersPage.clearTable();

      const propertiesPage = new BackendConfigurationPropertiesPage(page);
      await propertiesPage.goToProperties();
      await page.waitForTimeout(1000);
      await propertiesPage.clearTable();
    };
    try {
      await Promise.race([
        cleanup(),
        new Promise(resolve => setTimeout(resolve, 60000)),
      ]);
    } catch (err: any) {
      console.log(`afterAll cleanup failed (non-fatal): ${err?.message ?? err}`);
    }
    try { await page.close(); } catch {}
  });

  // -----------------------------------------------------------------------
  // Seed test — create property + worker. Runs first thanks to
  // describe.serial. Subsequent beforeEach picks up the seeded property.
  // -----------------------------------------------------------------------
  test('seed: create property + worker', async ({ page }) => {
    test.setTimeout(600000);

    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    const workersPage = new BackendConfigurationPropertyWorkersPage(page);

    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);
    await workersPage.goToPropertyWorkers();
    await workersPage.create(worker);

    seeded = true;
  });

  return { property };
}
