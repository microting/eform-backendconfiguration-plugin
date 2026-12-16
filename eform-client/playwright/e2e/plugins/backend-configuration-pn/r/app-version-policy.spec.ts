import { expect, test } from '@playwright/test';
import { LoginPage } from '../../../Page objects/Login.page';
import { generateRandmString } from '../../../helper-functions';
import {
  BackendConfigurationPropertiesPage,
  PropertyCreateUpdate,
} from '../BackendConfigurationProperties.page';
import {
  BackendConfigurationPropertyWorkersPage,
  PropertyWorker,
} from '../BackendConfigurationPropertyWorkers.page';
import { API_TIMEOUT, SLOW_API_TIMEOUT, UI_TIMEOUT } from '../wait-helpers';

// Minimum Compliance app version (Medarbejdere): the first user saves a minimum that survives a reload,
// a bad value shows the API's error, and a below-minimum install gets the "Under minimum" chip.
// Not covered: non-first user sees no card (no second login in CI; canEdit is covered by the C# tests).
// The chip check rewrites the list response in the browser, so it tests rendering only.

const rand = generateRandmString(5);

const property: PropertyCreateUpdate = {
  name: `MinVer ${rand}`,
  chrNumber: generateRandmString(5),
  address: generateRandmString(5),
  cvrNumber: '1111111',
};

const worker: PropertyWorker = {
  name: `Mnv${rand}`,
  surname: 'Policy',
  language: 'Dansk',
  properties: [property.name],
  workerEmail: `min-version-${rand}@example.com`,
};
const workerFullName = `${worker.name} ${worker.surname}`;

test.describe('Minimum app version', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('http://localhost:4200');
    await new LoginPage(page).login();
  });

  test('first user saves a minimum, sees it after reload, gets the API error for a bad value, and the chip shows', async ({ page }) => {
    // Login (up to 2 min cold), one property + one SDK-provisioned worker, reloads.
    test.setTimeout(420000);

    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);
    const workersPage = new BackendConfigurationPropertyWorkersPage(page);
    await workersPage.goToPropertyWorkers();
    await workersPage.create(worker);

    try {
      const card = page.locator('#appVersionPolicyCard');
      await expect(card, 'the first user sees the card').toBeVisible({ timeout: API_TIMEOUT });

      // Save and persist.
      await page.locator('#minAppVersionAndroid').fill('4.1.28');
      const saved = page.waitForResponse(
        r => r.url().includes('/api/backend-configuration-pn/app-version-policy') && r.request().method() === 'PUT',
        { timeout: API_TIMEOUT },
      );
      await page.locator('#appVersionPolicySaveBtn').click();
      expect((await saved).ok(), 'the PUT is accepted').toBe(true);

      await page.reload();
      await expect(page.locator('#minAppVersionAndroid'), 'the saved value persists').toHaveValue('4.1.28', {
        timeout: SLOW_API_TIMEOUT,
      });

      // An invalid value is refused; the API's message is shown on the card.
      await page.locator('#minAppVersionAndroid').fill('4.x');
      await page.locator('#appVersionPolicySaveBtn').click();
      await expect(page.locator('#appVersionPolicyError'), 'the API error is shown').not.toBeEmpty({
        timeout: API_TIMEOUT,
      });

      // Put the field back to a valid value so the tenant is left with the saved minimum.
      await page.locator('#minAppVersionAndroid').fill('4.1.28');
      await page.locator('#appVersionPolicySaveBtn').click();
      await expect(page.locator('#appVersionPolicyError')).toHaveCount(0, { timeout: API_TIMEOUT });

      // Chip: mark the Compliance install of every returned worker as below minimum.
      await page.route('**/api/backend-configuration-pn/properties/assignment/index-device-user*', async route => {
        const response = await route.fetch();
        const body = await response.json();
        for (const row of body?.model ?? []) {
          row.complianceApp = {
            ...(row.complianceApp ?? { hasAccess: true }),
            version: '4.1.20',
            platform: 'android',
            minimumVersion: '4.1.28',
            belowMinimum: true,
          };
        }
        await route.fulfill({ response, json: body });
      });
      await workersPage.setShowResignedFilter(true);
      await workersPage.setShowResignedFilter(false);

      const row = page.locator('.mat-mdc-row').filter({ hasText: workerFullName });
      const chip = row.locator('[data-app="compliance"] .app-install-below-minimum');
      await expect(chip, 'the under-minimum chip shows').toHaveText('Under minimum', { timeout: API_TIMEOUT });
      await expect(row.locator('[data-app="compliance"] .app-install-update'), 'it replaces "Skal opdateres"').toHaveCount(0, {
        timeout: UI_TIMEOUT,
      });
    } finally {
      // Leave no minimum behind: other specs in this shard expect the plain "needs update" chip.
      const android = page.locator('#minAppVersionAndroid');
      if (await android.isVisible()) {
        await android.fill('');
        await page.locator('#minAppVersionIos').fill('');
        await page.locator('#appVersionPolicySaveBtn').click();
        await expect(page.locator('#appVersionPolicySaveBtn')).toBeEnabled({ timeout: API_TIMEOUT });
      }
    }
  });
});
