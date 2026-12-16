import { test, expect } from '@playwright/test';
import { generateRandmString } from '../../../helper-functions';
import { BackendConfigurationPropertiesPage } from '../BackendConfigurationProperties.page';
import { BackendConfigurationAdhocPage, makeProperty } from '../BackendConfigurationAdhoc.page';
import { ADMIN_EMAIL, ADMIN_PASSWORD, apiToken, callOk } from '../archive-api-helpers';
import { UI_TIMEOUT } from '../wait-helpers';

/**
 * Adhoc M6 phase 6, follow-ups from inspections: the owner-only POST adhoc/admin/follow-ups makes a task in Til
 * fordeling without a deadline (a repeat with the same sourceRef answers with the same task), the list shows the red
 * "Snarest" chip where the deadline goes, and the side panel shows the chip and the source box "Opfølgning fra kontrol"
 * with the inspection reference and "ikke tilgængelig" in place of a link. Shard zl loads no DB dump: the first test
 * seeds a property through the UI.
 */
const rand = generateRandmString(6).toLowerCase();
const property = makeProperty('adhoc-control', '7373737');
const API = '/api/backend-configuration-pn/adhoc';
const title = `Gelænder løst ${rand}`;
const sourceRef = `inspection-${rand}`;

test.describe.serial('Adhoc M6 — follow-up from an inspection', () => {
  test('seed: a property', async ({ page }) => {
    // One SDK-backed property create.
    test.setTimeout(90000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.login();
    const propertiesPage = new BackendConfigurationPropertiesPage(page);
    await propertiesPage.goToProperties();
    await propertiesPage.createProperty(property);
  });

  test('the endpoint creates one task per sourceRef, shown as Snarest with its source', async ({ page }) => {
    // Two API calls, the list and one panel open.
    test.setTimeout(90000);
    const adhocPage = new BackendConfigurationAdhocPage(page);
    await adhocPage.login();
    const token = await apiToken(page.request, ADMIN_EMAIL, ADMIN_PASSWORD);
    const properties = await callOk(page.request, 'GET', `${API}/properties`, token, 'listing adhoc properties');
    const propertyId = properties.model.find((p: { name: string }) => p.name === property.name)?.id;
    expect(propertyId, `property ${property.name}`).toBeTruthy();

    const body = { sourceRef, propertyId, title, description: 'Fundet ved kontrol' };
    const first = await callOk(page.request, 'POST', `${API}/admin/follow-ups`, token, 'creating the follow-up', { data: body });
    const again = await callOk(page.request, 'POST', `${API}/admin/follow-ups`, token, 'repeating the follow-up', { data: body });
    expect(again.model.id, 'a repeat answers with the same task').toBe(first.model.id);
    expect(first.model.asap).toBe(true);
    expect(first.model.createdByName).toBe('Kontrol i AppM6');

    await adhocPage.goToAdhoc();
    await adhocPage.selectTab('toDistribute');
    await adhocPage.search(rand);
    await expect(adhocPage.row(title)).toHaveCount(1, { timeout: UI_TIMEOUT });
    const chip = adhocPage.row(title).locator('td.col-deadline span');
    await expect(chip).toHaveText('Snarest', { timeout: UI_TIMEOUT });
    await expect(chip).toHaveClass(/badge-error/, { timeout: UI_TIMEOUT });

    await adhocPage.openTask(title);
    const panel = adhocPage.panel();
    await expect(panel.locator('#adhocPanelAsap')).toHaveText('Snarest', { timeout: UI_TIMEOUT });
    const source = panel.locator('#adhocPanelSourceBox');
    await expect(source.locator('.adhoc-panel__heading')).toHaveText('Opfølgning fra kontrol', { timeout: UI_TIMEOUT });
    await expect(source.locator('#adhocPanelSourceRef')).toHaveText(sourceRef, { timeout: UI_TIMEOUT });
    await expect(source.locator('#adhocPanelSourceLink')).toHaveText('ikke tilgængelig', { timeout: UI_TIMEOUT });
  });
});
