import { expect, Page, test } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, loginAs } from '../archive-api-helpers';
import { API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiRequest, waitForApiResponse } from '../wait-helpers';
import { MODULE_API, isApi, okBody, setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { openProgram } from '../zn/compliance-control-sets.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';

/**
 * The "Ny version N af Miljøtilsyn" banner on Egenkontrol › Program (plan step E5, shard zp).
 *
 * The real answer first: the plugin ships version 2 of miljoetilsyn.json (S3), and earlier zp specs
 * (compliance-miljoetilsyn-steps) have run Miljøtilsyn on the CI tenant without ticking a version-2 row, so the
 * server shows "Ny version 2 af Miljøtilsyn" and names the 15 checklists version 2 adds. Vandsystem came with
 * version 1, so it is not among them. "No run, no banner" and the other rules are pinned by
 * MiljoetilsynVersionServiceTests (NoRunYet_HidesTheBanner and the rest). The second
 * test answers GET miljoetilsyn/version itself to show the banner, writes the CI screenshot
 * program-miljoetilsyn-banner with captureNewPage (playwright-results/compliance-ejendomme/, which the PR workflow
 * uploads) and checks that "Ikke relevant for os" posts the dismissal and hides it. The dismissal is answered too, so
 * the tenant keeps no setting from this spec.
 */

const VERSION_API = `${MODULE_API}/miljoetilsyn/version`;
const DISMISS_API = `${VERSION_API}/dismiss`;

/** The Danish names of the checklists Miljøtilsyn version 2 adds (Resources/ComplianceTemplates), sorted for the comparison. */
const NEW_IN_VERSION_2 = ['Fodersystem', 'Forsuring', 'Åben alarm', 'Åben', 'Lukket alarm', 'Lukket', 'Gyllekøling',
  'Gyllepumper', 'Gylleudslusning', 'Luftrensning', 'Siloer og rørføring', 'Staldinventar', 'Tørfodersystem',
  'Vådfodersystem', 'Ventilationssystem'].sort();

// Sign-in (up to a minute and a half on a cold app) and Program's calls (API_TIMEOUT each): 4 minutes.
const LOGIN_AND_PAGE_TIMEOUT = 240000;

test.describe('Miljøtilsyn version banner on Program', () => {
  test.describe.configure({ timeout: LOGIN_AND_PAGE_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    const token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
    await setComplianceModule(request, token, true);
  });

  test.beforeEach(async ({ page }) => {
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
  });

  /** Program (the shared helper), once its banner has read GET miljoetilsyn/version; returns that answer. */
  async function openProgramWithVersion(page: Page): Promise<any> {
    const version = waitForApiResponse(page, 'GET compliance-module/miljoetilsyn/version on Program',
      r => isApi(r, 'GET', VERSION_API), API_TIMEOUT);
    ignoreUnhandledRejections(version);
    await openProgram(page);
    return (await okBody(await version, 'the Miljøtilsyn version')).model;
  }

  test('Miljøtilsyn has run and version 2 ships: the server shows the banner with the 15 new checklists', async ({ page }) => {
    const model = await openProgramWithVersion(page);

    expect({ show: model?.show, version: model?.version },
      'Miljøtilsyn has run on the CI tenant and version 2 ships').toEqual({ show: true, version: 2 });
    expect([...(model?.newTemplateNames ?? [])].sort(), 'the 15 checklists version 2 adds; Vandsystem came with 1')
      .toEqual(NEW_IN_VERSION_2);
    await expect(page.locator('#complianceProgramWorkspace')).toBeVisible({ timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceMiljoetilsynVersionTitle'))
      .toHaveText('Ny version 2 af Miljøtilsyn', { timeout: UI_TIMEOUT });
  });

  test('a new version: the banner, its screenshot, and "Ikke relevant for os"', async ({ page }) => {
    await page.route(`**${VERSION_API}`, route => route.fulfill({
      json: { success: true, message: '', model: { show: true, version: 2, newTemplateNames: [] } },
    }));
    await page.route(`**${DISMISS_API}`, route => route.fulfill({ json: { success: true, message: '' } }));

    await openProgramWithVersion(page);
    const banner = page.locator('#complianceMiljoetilsynVersionBanner');
    await expect(page.locator('#complianceMiljoetilsynVersionTitle'))
      .toHaveText('Ny version 2 af Miljøtilsyn', { timeout: UI_TIMEOUT });
    await expect(banner).toContainText(
      'Microting har opdateret Miljøtilsyns tjeklister. Kør Miljøtilsyn igen for at få ændringerne ud på ejendommene.',
      { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceMiljoetilsynVersionRunBtn')).toHaveText('Kør Miljøtilsyn', { timeout: UI_TIMEOUT });
    await expect(page.locator('#complianceProgramWorkspace')).toBeVisible({ timeout: UI_TIMEOUT });
    await captureNewPage(page, 'program-miljoetilsyn-banner');

    const dismiss = page.locator('#complianceMiljoetilsynVersionDismissBtn');
    await expect(dismiss).toHaveText('Ikke relevant for os', { timeout: UI_TIMEOUT });
    const posted = waitForApiRequest(page, 'POST compliance-module/miljoetilsyn/version/dismiss',
      r => r.method() === 'POST' && new URL(r.url()).pathname === DISMISS_API, API_TIMEOUT);
    ignoreUnhandledRejections(posted);
    await dismiss.click({ timeout: UI_TIMEOUT });
    await posted;
    await expect(banner).toHaveCount(0, { timeout: UI_TIMEOUT });
  });
});
