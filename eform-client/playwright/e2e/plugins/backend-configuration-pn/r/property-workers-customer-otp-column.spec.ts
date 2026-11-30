import { expect, test } from '@playwright/test';
import { LoginPage } from '../../../Page objects/Login.page';
import { BackendConfigurationPropertyWorkersPage } from '../BackendConfigurationPropertyWorkers.page';
import { API_TIMEOUT, ignoreUnhandledRejections, UI_TIMEOUT, waitForApiResponse } from '../wait-helpers';

// "Customer no & OTP" on Medarbejdere is hidden when the SDK setting
// skipCloudDeploy is on, as on core's device-users and units pages
// (eform-angular-frontend #8193). The shown case (setting off) is covered by
// property-worker-table.component.spec.ts.
//
// WHAT THIS PROTECTS: every tenant runs with cloud deploy skipped, and so does
// CI since #1534. The page asks core for the setting and hides the column. The
// test checks that premise from the response itself, so a CI change of the
// setting fails here with a clear message instead of a column appearing.

test.describe('Property-worker customer no & OTP column', () => {
  test.beforeEach(async ({ page }) => {
    await page.goto('http://localhost:4200');
    // login() already waits for #newEFormBtn, so the app is loaded when it returns.
    await new LoginPage(page).login();
  });

  test('is hidden when cloud deploy is skipped (the CI default)', async ({ page }) => {
    const skipCloudDeployResponse = waitForApiResponse(
      page,
      'GET api/device-users/skip-cloud-deploy',
      (r) => r.url().includes('/api/device-users/skip-cloud-deploy') && r.request().method() === 'GET',
      API_TIMEOUT,
    );
    ignoreUnhandledRejections(skipCloudDeployResponse);
    await new BackendConfigurationPropertyWorkersPage(page).goToPropertyWorkers();
    const body = await (await skipCloudDeployResponse).json();
    expect(body.success, 'the skipCloudDeploy setting must be readable').toBe(true);
    expect(body.model, 'CI must run with skipCloudDeploy=true (set in the dotnet-core-*.yml workflows)').toBe(true);

    // Anchor on an always-present column first, or "no such column" passes on an empty page.
    await expect(page.locator('mtx-grid th.mat-column-siteId'), 'the Medarbejdere ID column header').toBeVisible({
      timeout: UI_TIMEOUT,
    });
    await expect(page.locator('mtx-grid th.mat-column-customerOtp'), 'the customer no & OTP column header').toHaveCount(0, {
      timeout: UI_TIMEOUT,
    });
  });
});
