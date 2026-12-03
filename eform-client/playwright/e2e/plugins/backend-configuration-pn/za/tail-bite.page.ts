import { expect, Locator, Page, Response } from '@playwright/test';
import { API_TIMEOUT, ignoreUnhandledRejections, UI_TIMEOUT, waitForApiResponse } from '../wait-helpers';
import { fillInDialog } from '../dialog-helpers';

const BASE_URL = 'http://localhost:4200';
const API = '/api/backend-configuration-pn/tail-bite';

// A copy of the page paths in TAIL_BITE_TABS (the app's modules/tail-bite/shared/tail-bite-route.ts; Playwright cannot
// import app code), in menu order. Each page is a child of the Halebid menu group `#backend-configuration-pn-tail-bite`
// with the E2EId `backend-configuration-pn-tail-bite-<path>` (EformBackendConfigurationPlugin.GetNavigationMenu).
export const TAIL_BITE_PAGES = ['overview', 'outbreaks', 'registrations', 'locations', 'rules', 'action-types', 'reports'] as const;
export type TailBiteTab = (typeof TAIL_BITE_PAGES)[number];

/** Page object for the tail-bite (halebid) web admin under /plugins/backend-configuration-pn/tail-bite. */
export class TailBitePage {
  constructor(private page: Page) {}

  /** Opens the page `tab` by URL (`tail-bite/<tab>`), picks `propertyName` and waits for its `?propertyId=`. */
  async goto(tab: TailBiteTab, propertyName: string): Promise<void> {
    await this.page.goto(`${BASE_URL}/plugins/backend-configuration-pn/tail-bite/${tab}`);
    await this.page.locator('#tailBitePropertySelect').waitFor({ state: 'visible', timeout: API_TIMEOUT });
    await this.pick('tailBitePropertySelect', propertyName);
    await expect(this.page.locator('#tailBitePropertySelect')).toContainText(propertyName, { timeout: UI_TIMEOUT });
    await this.page.waitForURL(new RegExp(`/tail-bite/${tab}\\?propertyId=\\d+$`), { timeout: API_TIMEOUT });
  }

  /** The Halebid group in the sidebar. */
  menuGroup(): Locator {
    return this.page.locator('#backend-configuration-pn-tail-bite');
  }

  /** The sidebar child that opens `tab`. */
  menuChild(tab: TailBiteTab): Locator {
    return this.page.locator(`#backend-configuration-pn-tail-bite-${tab}`);
  }

  /** Every Halebid child in the sidebar, in DOM (menu) order. */
  menuChildren(): Locator {
    return this.page.locator(TAIL_BITE_PAGES.map((tab) => `#backend-configuration-pn-tail-bite-${tab}`).join(', '));
  }

  /** Expands the plugin dropdown and the Halebid group, each only if the next level is hidden, until the children show. */
  async expandMenu(): Promise<void> {
    const first = this.menuChild('overview');
    if (!(await first.isVisible())) {
      if (!(await this.menuGroup().isVisible())) {
        await this.page.locator('#backend-configuration-pn').click({ timeout: UI_TIMEOUT });
      }
      await this.menuGroup().click({ timeout: UI_TIMEOUT });
    }
    await first.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  }

  /** Opens `tab` through the sidebar: Halebid > the page. */
  async gotoViaMenu(tab: TailBiteTab): Promise<void> {
    await this.expandMenu();
    await this.menuChild(tab).click({ timeout: UI_TIMEOUT });
    await this.page.waitForURL(new RegExp(`/tail-bite/${tab}(\\?|$)`), { timeout: API_TIMEOUT });
  }

  /** Waits for the tail-bite call `method` + `pathPattern` (a regex on the URL path after .../tail-bite/) and asserts success. */
  async expectApi(method: string, pathPattern: RegExp, action: () => Promise<unknown>): Promise<Response> {
    const response = waitForApiResponse(
      this.page,
      `${method} tail-bite ${pathPattern}`,
      (r) => r.request().method() === method && r.url().includes(API) && pathPattern.test(r.url().split(API)[1].split('?')[0]),
      API_TIMEOUT,
    );
    ignoreUnhandledRejections(response);
    await action();
    const res = await response;
    const body = await res.json();
    expect(body.success, `${method} ${res.url()} -> ${body.message}`).toBe(true);
    return res;
  }

  /** Opens an mtx-select by id and picks the option whose text is exactly `text`. No .first(): duplicate option text should fail on strictness. */
  async pick(selectId: string, text: string): Promise<void> {
    await this.page.locator(`#${selectId}`).click({ timeout: UI_TIMEOUT });
    const panel = this.page.locator('.ng-dropdown-panel');
    await panel.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await panel.locator('.ng-option').filter({ hasText: exactText(text) }).click({ timeout: UI_TIMEOUT });
  }

  locationRow(name: string): Locator {
    return this.page.locator('#tailBiteLocationsTable tr[id^="tailBiteLocationRow-"]').filter({
      has: this.page.locator('td.mat-column-name', { hasText: exactText(name) }),
    });
  }

  async selectLocation(name: string): Promise<void> {
    await this.locationRow(name).click();
    await expect(this.page.locator('#tailBiteSelectedName')).toHaveText(name, { timeout: UI_TIMEOUT });
  }

  /** Types into the text dialog (a name or a reason) and saves. */
  async answerTextDialog(text: string): Promise<void> {
    // Text typed before the dialog settles is wiped when ngModel writes its initial value, leaving Save
    // disabled (see dialog-helpers.ts). `.last()`: the previous dialog may still be animating out.
    const dialog = this.page.locator('mat-dialog-container')
      .filter({ has: this.page.locator('#tailBiteTextDialogInput') }).last();
    const input = dialog.locator('#tailBiteTextDialogInput');
    const save = dialog.locator('#tailBiteTextDialogSave');
    await fillInDialog(this.page, input, text);
    await expect(save).toBeEnabled({ timeout: UI_TIMEOUT });
    await save.click();
  }

  /** Confirms the platform delete modal through its confirm button id. */
  async confirm(confirmId: string): Promise<void> {
    await this.page.locator(`#${confirmId}`).click();
  }

  async screenshot(name: string): Promise<void> {
    await this.page.screenshot({ path: `playwright-results/tail-bite/${name}.png`, fullPage: true });
  }
}

export function escapeRegExp(text: string): string {
  return text.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

function exactText(text: string): RegExp {
  return new RegExp(`^\\s*${escapeRegExp(text)}\\s*$`);
}
