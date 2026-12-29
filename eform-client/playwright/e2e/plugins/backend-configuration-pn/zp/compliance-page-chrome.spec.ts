import { test, expect } from '@playwright/test';
import { ADMIN_EMAIL, ADMIN_PASSWORD, BASE_URL, apiToken, loginAs } from '../archive-api-helpers';
import { API_TIMEOUT, UI_TIMEOUT } from '../wait-helpers';
import { expectRedirectedToStartPage } from '../zn/compliance-control-sets.helpers';
import { setComplianceModule, waitForSidebar } from '../zn/compliance-module.helpers';
import { captureNewPage } from './compliance-ejendomme.helpers';

/**
 * Correction plan step P1 (shard zp): the page chrome of Compliance (ny) as in Skallen. Every page has an h1 with its
 * page icon in its sub-header, a lead text, and no "Compliance (ny) ›" breadcrumb. Only the five Egenkontrol pages
 * have tabs (underlined, with icons); Tjeklister, Medarbejdere, Ejendomme and their sub-pages have none. The Kalender
 * lead is the one it had before P1. With the switch off, none of these pages renders: each address goes to the start
 * page, and no page title of the module shows.
 *
 * Each page is also written with captureNewPage into playwright-results/compliance-ejendomme/ (p1-<page>.png), the
 * folder the PR workflow uploads, for the before/after page against the plan's AFTER mock.
 */

const MODULE_URL = '/plugins/backend-configuration-pn/compliance-module';

// Each test: sign-in (up to a minute and a half on a cold app), the switch (60 s) and twelve pages or twelve guard
// redirects (each up to about a minute): 15 minutes.
const PAGES_TIMEOUT = 900000;
// The token (SDK-backed, 60 s): 2 minutes.
const SETUP_TIMEOUT = 120000;

const EGENKONTROL_TABS = ['Program', 'Planlægning', 'Kalender', 'Status', 'Rapporter'];
const EGENKONTROL_ICONS = ['tune', 'event_note', 'calendar_month', 'account_tree', 'description'];

interface ChromePage {
  name: string;
  path: string;
  titleId: string;
  title: string;
  icon: string;
  /** The tab marked as the current one; null on a page without the Egenkontrol tabs. */
  tab: string | null;
  leadId: string;
  /** The start of the lead text (enough to tell it is the page's own); absent when only its presence is checked. */
  lead?: string;
}

const PAGES: ChromePage[] = [
  {
    name: 'program', path: 'program', titleId: 'complianceProgramTitle', title: 'Egenkontrol', icon: 'verified',
    tab: 'Program', leadId: 'complianceProgramLead',
    lead: 'Her fastlægger du, hvilke kontroller hver ejendom skal have, og hvilke tjeklister fra Tjeklister de bruger.',
  },
  {
    name: 'planlaegning', path: 'planning', titleId: 'compliancePlanningTitle', title: 'Egenkontrol', icon: 'verified',
    tab: 'Planlægning', leadId: 'compliancePlanningLead', lead: 'Her bliver programmet til opgaver.',
  },
  {
    name: 'kalender', path: 'calendar', titleId: 'complianceSharedCalendarsTitle', title: 'Egenkontrol',
    icon: 'verified', tab: 'Kalender', leadId: 'complianceSharedCalendarsLead',
    lead: 'Hver ejendom har én fælles kalender over frister for de opgaver, der kører.',
  },
  {
    name: 'status', path: 'status', titleId: 'complianceStatusTitle', title: 'Egenkontrol', icon: 'verified',
    tab: 'Status', leadId: 'complianceStatusLead', lead: 'Her følger du op.',
  },
  {
    name: 'rapporter', path: 'reports', titleId: 'complianceReportsTitle', title: 'Egenkontrol', icon: 'verified',
    tab: 'Rapporter', leadId: 'complianceReportsLead',
    lead: 'Her laver du rapporter til myndigheder, revision og rådgivere.',
  },
  {
    name: 'tjeklister', path: 'templates', titleId: 'complianceTemplatesTitle', title: 'Tjeklister',
    icon: 'library_books',
    tab: null, leadId: 'complianceTemplatesLead', lead: 'Her bygger du alle tjeklister. Hver tjekliste har én type:',
  },
  {
    name: 'medarbejdere', path: 'workers/overview', titleId: 'complianceWorkersTitle', title: 'Medarbejdere',
    icon: 'group', tab: null, leadId: 'complianceWorkersLead',
    lead: 'Her ser du alle medarbejdere med rolle, grupper, ejendomme og sprog.',
  },
  {
    name: 'medarbejdere-opsaetning', path: 'workers/setup', titleId: 'complianceWorkerFunctionsTitle',
    title: 'Opsætning medarbejdere', icon: 'manage_accounts', tab: null, leadId: 'complianceWorkerFunctionsLead',
    lead: 'Giv medarbejderne adgang til funktionerne på én gang.',
  },
  {
    name: 'grupper', path: 'worker-groups', titleId: 'complianceWorkerGroupsTitle', title: 'Grupper',
    icon: 'groups', tab: null, leadId: 'complianceWorkerGroupsLead', lead: 'En gruppe modtager opgaver i Adhoc og Kontroller.',
  },
  {
    name: 'ejendomme', path: 'properties/overview', titleId: 'compliancePropertiesTitle', title: 'Ejendomme',
    icon: 'home_work', tab: null, leadId: 'compliancePropertiesLead',
    lead: 'Klik på en ejendom for at se alt om ejendommen ét sted:',
  },
  {
    name: 'ejendomme-opsaetning', path: 'properties/setup', titleId: 'complianceAreaMatrixTitle',
    title: 'Opsætning ejendomme', icon: 'grid_on', tab: null, leadId: 'complianceAreaMatrixLead',
  },
  {
    name: 'omraader', path: 'areas', titleId: 'complianceAreasTitle', title: 'Områder', icon: 'location_on', tab: null,
    leadId: 'complianceAreasLead', lead: 'Jeres liste over stalde, rum og udendørs områder.',
  },
];

let token = '';

test.describe.serial('Page chrome of Compliance (ny) (P1)', () => {
  test.describe.configure({ timeout: PAGES_TIMEOUT });

  test.beforeAll(async ({ request }) => {
    test.setTimeout(SETUP_TIMEOUT);
    token = await apiToken(request, ADMIN_EMAIL, ADMIN_PASSWORD);
  });

  test('switched off, no page of the module renders, nor its page title', async ({ page, request }) => {
    await setComplianceModule(request, token, false);
    await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
    await waitForSidebar(page);
    for (const p of PAGES) {
      await expectRedirectedToStartPage(page, `${MODULE_URL}/${p.path}`);
      await expect(page.locator('h1.compliance-page-title'), `${p.name}: no page title of the module while off`)
        .toHaveCount(0, { timeout: UI_TIMEOUT });
    }
  });

  test('every page has its h1 with the page icon and its lead; only Egenkontrol has (underlined) tabs',
    async ({ page, request }) => {
      await setComplianceModule(request, token, true);
      await loginAs(page, ADMIN_EMAIL, ADMIN_PASSWORD);
      await waitForSidebar(page);

      for (const p of PAGES) {
        await page.goto(`${BASE_URL}${MODULE_URL}/${p.path}`, { timeout: API_TIMEOUT });
        const title = page.locator(`#${p.titleId}`);
        await expect(title, `${p.name}: the title`).toHaveText(p.title, { timeout: API_TIMEOUT });
        const header = page.locator('.eform-sub-header').filter({ has: title });
        const h1 = header.locator('h1.compliance-page-title').filter({ has: title });
        await expect(h1, `${p.name}: the title is the h1 of the sub-header`).toHaveCount(1, { timeout: UI_TIMEOUT });
        await expect(h1.locator('mat-icon'), `${p.name}: the page icon`).toHaveText(p.icon, { timeout: UI_TIMEOUT });
        await expect(header, `${p.name}: no "Compliance (ny) ›" breadcrumb`)
          .not.toContainText('Compliance (ny)', { timeout: UI_TIMEOUT });

        const lead = page.locator(`#${p.leadId}`);
        await expect(lead, `${p.name}: the lead`).toBeVisible({ timeout: UI_TIMEOUT });
        if (p.lead) {
          await expect(lead, `${p.name}: the lead text`).toContainText(p.lead, { timeout: UI_TIMEOUT });
        }

        const tabBar = page.locator('#complianceModuleTabs');
        if (p.tab === null) {
          await expect(tabBar, `${p.name}: no Egenkontrol tabs`).toHaveCount(0, { timeout: UI_TIMEOUT });
        } else {
          const tabs = tabBar.locator('a');
          await expect(tabs.locator('.compliance-module-tab__label'), `${p.name}: the five Egenkontrol tabs`)
            .toHaveText(EGENKONTROL_TABS, { timeout: UI_TIMEOUT });
          await expect(tabs.locator('mat-icon'), `${p.name}: each tab has its icon`)
            .toHaveText(EGENKONTROL_ICONS, { timeout: UI_TIMEOUT });
          const current = tabBar.locator('a[aria-selected="true"]');
          await expect(current, `${p.name}: the current tab`).toContainText(p.tab, { timeout: UI_TIMEOUT });
          // Underlined, not a filled chip: the current tab has no background of its own.
          await expect(current, `${p.name}: no filled chip`).toHaveCSS('background-color', 'rgba(0, 0, 0, 0)',
            { timeout: UI_TIMEOUT });
        }
        await captureNewPage(page, `p1-${p.name}`);
      }
    });
});
