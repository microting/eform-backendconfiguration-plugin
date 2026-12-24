import { Page, Locator, Response, expect } from '@playwright/test';
import { generateRandmString } from '../../helper-functions';
import { LoginPage } from '../../Page objects/Login.page';
import { API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from './wait-helpers';
import { fillInDialog } from './dialog-helpers';

/**
 * Page object for the "Adhoc overblik" dashboard
 * (`/plugins/backend-configuration-pn/adhoc-tasks`) - covers the Overblik
 * table + toolbar filters (M5/F5-F6), the side panel (M6 WS-O: task,
 * "Ny opgave", Udsend), the copy/complete modals, the Regler tab and the
 * Udførte/Arkiverede period row (M6 WS-P). DOM reference (source read while writing this suite, M5/T1 -
 * `eform-backendconfiguration-plugin/eform-client/src/app/.../modules/adhoc/`):
 *
 *   - Nav: `#backend-configuration-pn-adhoc` (E2EId seeded by
 *     `EformBackendConfigurationPlugin.cs`, M5/P1).
 *   - Top bar (`adhoc-container.component.html`): "Ny opgave" `#backend-configuration-pn-adhoc-new-task`.
 *   - Tabs (M6 Web 1, `adhoc-container.component.html`): `.tabs[role=tablist]`
 *     with `#adhocTab-toDistribute|open|done|archived`; counts in
 *     `.adhoc-tab-count`, the red "Til fordeling" count in `#adhocToDistributeBadge`.
 *     Leaders and owners also get `#adhocTab-rules` (Regler, the child route `…/adhoc-tasks/rules`).
 *   - Regler (`adhoc-rules.component.html`): `#adhocRules`, the rule card `#adhocRuleSubmitOnly` with the
 *     `mat-slide-toggle#adhocRuleSubmitOnlyToggle`, the scope chips `#adhocRuleScope` (`#adhocRuleEveryone`,
 *     `#adhocRuleGroup-{id}`), `#adhocRuleMeaning`, the disabled `#adhocNewRuleBtn`; the R-2 confirm
 *     `#adhocRuleEnableConfirmBtn`/`-CancelBtn`.
 *   - Period row (Udførte/Arkiverede, `adhoc-period-filter.component.html`): `#adhocPeriodFilter`, chips
 *     `#adhocPeriod-30|60|90|6m|12m|custom`, `#adhocPeriodFrom`/`#adhocPeriodTo`, `#adhocPeriodActive`.
 *   - Toolbar filters (`adhoc-filters.component.html`, rendered inline in
 *     the sub-header card via the plugin's `.filters-inline` convention -
 *     NOT inside `#main-list-view`): `#search` ("Søg opgave", 500ms
 *     debounce), `#ejendom` (property mtx-select), `#toolbar-omraade` (area,
 *     dependent on property), `#adhocAssigneeFilter` (Tildelt), tag popup
 *     `#tag-filter-btn`/`#tag-filter-panel` (OG/ELLER `.tag-logic-toggle`
 *     mat-button-toggle-group + inline create/delete, `#toolbar-tag-ny`).
 *   - Folder pane (`app-adhoc-folder-tree`): `#adhocFolderTree`, rows
 *     `[data-folder-name]`, `#adhocFolderAll`, `#adhocFolderNone`, rename/
 *     delete `#adhocFolderRename-{id}`/`#adhocFolderDelete-{id}`, new folder
 *     `#adhocNewFolderBtn` + `#adhocNewFolderInput`, inline errors
 *     `.alert--error`. Bulk bar `#adhocBulkBar` with `#adhocBulkMoveSelect`.
 *   - Table (`adhoc-table.component.html`): a plain `table#adhocTaskTable`,
 *     rows `tr.adhoc-task-row[data-task-id]`, cells `td.col-<field>` (title,
 *     folder, property, assigned, deadline, status). No row menu (M6 WS-O):
 *     a row click opens the side panel; the open row is `.adhoc-task-row--active`.
 *   - Side panel (`adhoc-task-panel.component.html`, M6 Web 2-4): an inline
 *     `aside#adhocPanel[data-mode=create|edit][data-task-id]` beside the
 *     list. Fields `#adhocPanelTitle`, `#adhocPanelProperty`/`#adhocPanelArea`
 *     (mtx-select), deadline chips `#adhocDeadlineToday|Tomorrow|Week|Pick|Clear`
 *     + month `#adhocDeadlineCalendar` (`button[data-date]`, `#adhocCalPrev`/
 *     `#adhocCalNext`), `#adhocPanelUrgent`, tag chips `#adhocPanelTag-{id}`
 *     (`aria-pressed`) + `#adhocPanelNewTag`/`#adhocPanelNewTagBtn`,
 *     `#adhocPanelDescription`, photos `#adhocPanelPhoto-{id}` /
 *     `#adhocPanelQueuedPhoto-{i}` (remove `.adhoc-photo__remove`, then the
 *     "Slet billede?" modal), `#adhocPanelPhotoInput`. Draft bar `#adhocDraftBar`
 *     (`#adhocDraftUndo`/`#adhocDraftSave`, PUT), Mappe `#adhocPanelFolder`
 *     (applies at once), Tildelt `#adhocAssigneeBox` (`#adhocAssigneeAdd`,
 *     `#adhocAssigneeSearch`, `#adhocAssigneeWorker-{id}`, `#adhocAssigneeGroup-{id}`,
 *     `#adhocPendingSummary`), comments `#adhocPanelCommentInput` (Enter sends),
 *     Udsend `#adhocDispatchBtn`, Historik `#adhocPanelHistory [data-type]`,
 *     footer `#adhocPanelComplete|Archive|Restore|Delete` (+ inline
 *     `#adhocPanelDeleteConfirm`), "…" `#adhocPanelMore` > `#adhocPanelCopy`.
 *     Create mode: `#adhocPanelCreate`. Leaving with unsaved work shows
 *     `#adhocPanelBlocked` ("Kassér ændringer?") with `#adhocPanelDiscardConfirm`.
 *     Photos and comments apply at once - there is no staged delete any more.
 *   - KPI tiles (M6 WS-U, `adhoc-kpi-tiles.component.html`, leaders only): `section#adhocKpis`, tiles
 *     `#adhocKpi-open|overdue|urgent|done7|onTime` (`.kpi-card__label`, `.kpi-card__value`, `.kpi-card__hint`), the
 *     module status chip `#adhocKpiStatus` inside `#adhocKpi-open`, the error line `#adhocKpisUnavailable` and the
 *     neutral line `#adhocKpisNoScope`.
 *   - Modals: copy
 *     (`#adhocCopyWithCommentsBtn`/`-WithoutCommentsBtn`/`-CancelBtn`),
 *     complete (`#adhocCompletePerformerSelect` - optional, no PIN field per
 *     F8's documented deviation - `#adhocCompleteConfirmBtn`/`-CancelBtn`).
 *
 * Every mtx-select pick goes through `pickOption`: it starts and ends with no `ng-dropdown-panel` in the DOM, so a
 * dropdown left open (the toolbar "Tildelt" in WS-O) can neither catch the next pick nor cover a row. It opens and
 * closes with the select's own arrow, never Escape: the panel listens for Escape and asks "Kassér ændringer?".
 */
const ADHOC_BASE_URL = 'http://localhost:4200';

export type AdhocTab = 'toDistribute' | 'open' | 'done' | 'archived';
export type AdhocColumn = 'title' | 'folder' | 'property' | 'assigned' | 'deadline' | 'status';
export type AdhocKpiKey = 'open' | 'overdue' | 'urgent' | 'done7' | 'onTime';

/**
 * Seed data for one property, as `BackendConfigurationPropertiesPage.createProperty`
 * takes it: a random name with a readable prefix, random CHR number and
 * address, and the given CVR number (#1565).
 */
export function makeProperty(prefix: string, cvrNumber: string) {
  return {
    name: `${prefix}-${generateRandmString(8).toLowerCase()}`,
    chrNumber: generateRandmString(5),
    address: generateRandmString(5),
    cvrNumber,
  };
}

export class BackendConfigurationAdhocPage {
  constructor(private page: Page) {}

  // ----- Navigation --------------------------------------------------------

  backendConfigurationPnButton(): Locator {
    return this.page.locator('#backend-configuration-pn');
  }

  backendConfigurationPnAdhocButton(): Locator {
    return this.page.locator('#backend-configuration-pn-adhoc');
  }

  async goToAdhoc(): Promise<void> {
    const adhocBtn = this.backendConfigurationPnAdhocButton();
    const isVisible = await adhocBtn.isVisible();
    if (!isVisible) {
      await this.backendConfigurationPnButton().click();
    }
    await adhocBtn.click();
    await this.mainListView().waitFor({ state: 'visible', timeout: 30000 });
  }

  mainListView(): Locator {
    return this.page.locator('#main-list-view');
  }

  newTaskBtn(): Locator {
    return this.page.locator('#backend-configuration-pn-adhoc-new-task');
  }

  /** "Ny opgave": the side panel in create mode. */
  async openNewTask(): Promise<void> {
    await this.newTaskBtn().click();
    await this.page.locator('#adhocPanel[data-mode="create"]').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  }

  // ----- Toolbar filters -----------------------------------------------------

  searchInput(): Locator {
    // Scoped under app-adhoc-filters (which now renders inside the
    // sub-header card, OUTSIDE #main-list-view): the app shell's own
    // left-nav also has an unrelated `<a id="search">` (entity-search link)
    // sharing this literal id, so an unscoped `#search` locator is a
    // Playwright strict-mode violation (resolves to 2 elements) the moment
    // the nav is rendered.
    return this.page.locator('app-adhoc-filters #search');
  }

  async search(text: string): Promise<void> {
    await this.searchInput().fill(text);
    // adhoc-filters.component.ts debounces search 500ms before dispatching.
    await this.page.waitForTimeout(800);
  }

  async selectPropertyFilter(propertyName: string): Promise<void> {
    await this.pickOption('ejendom', propertyName);
  }

  async selectAreaFilter(areaName: string): Promise<void> {
    await this.pickOption('toolbar-omraade', areaName);
  }

  /** The toolbar area filter's option labels; opens and closes the dropdown, leaving the selection as it was. */
  async areaFilterOptions(): Promise<string[]> {
    await this.openDropdown('toolbar-omraade');
    const names = await this.page.locator('ng-dropdown-panel .ng-option').allInnerTexts();
    await this.closeOpenDropdown();
    return names.map((n) => n.trim());
  }

  /** No dropdown open: closes an open one with its select's own arrow (never Escape - see the header). */
  private async closeOpenDropdown(): Promise<void> {
    const dropdowns = this.page.locator('ng-dropdown-panel');
    if ((await dropdowns.count()) > 0) {
      await this.page.locator('.ng-select.ng-select-opened .ng-arrow-wrapper').click({ timeout: UI_TIMEOUT });
    }
    await expect(dropdowns).toHaveCount(0, { timeout: UI_TIMEOUT });
  }

  /** Opens the mtx-select `#selectId` from "no dropdown open"; the one dropdown then in the DOM is its own. */
  private async openDropdown(selectId: string): Promise<void> {
    await this.closeOpenDropdown();
    await this.page.locator(`#${selectId} .ng-arrow-wrapper`).click({ timeout: UI_TIMEOUT });
    await expect(this.page.locator('ng-dropdown-panel')).toHaveCount(1, { timeout: UI_TIMEOUT });
  }

  /**
   * Picks the option containing `value` in the mtx-select `#selectId` (typed into its search first) and ends with
   * no dropdown open. A single select closes itself on the pick (and may leave the DOM, like the bulk bar's); a
   * multi-select stays open, so its arrow closes it.
   */
  private async pickOption(selectId: string, value: string): Promise<void> {
    const multiple = (await this.page.locator(`#${selectId} .ng-select-multiple`).count()) > 0;
    await this.openDropdown(selectId);
    await this.page.locator(`#${selectId} input`).fill(value, { timeout: UI_TIMEOUT });
    const dropdown = this.page.locator('ng-dropdown-panel');
    await dropdown.locator('.ng-option').filter({ hasText: value }).first().click({ timeout: UI_TIMEOUT });
    if (multiple) {
      await this.page.locator(`#${selectId} .ng-arrow-wrapper`).click({ timeout: UI_TIMEOUT });
    }
    await expect(dropdown).toHaveCount(0, { timeout: UI_TIMEOUT });
  }

  async openAreaCreateModal(): Promise<void> {
    await this.page.locator('#adhocToolbarAreaCreateBtn').click();
    await this.page.locator('#adhocAreaCreateTextarea').waitFor({state: 'visible'});
  }

  async createAreas(names: string[]): Promise<void> {
    await this.openAreaCreateModal();
    await fillInDialog(this.page, this.page.locator('#adhocAreaCreateTextarea'), names.join('\n'));
    await expect(this.page.locator('#adhocAreaCreateSaveBtn')).toBeEnabled({ timeout: UI_TIMEOUT });
    await this.page.locator('#adhocAreaCreateSaveBtn').click();
    await this.page.locator('#adhocAreaCreateTextarea').waitFor({state: 'hidden'});
  }

  async openAreaAdminModal(): Promise<void> {
    await this.page.locator('#adhocToolbarAreaManageBtn').click();
    await this.page.locator('#adhocAreaAdminCloseBtn').waitFor({state: 'visible'});
  }

  /** The admin-modal `.area-row` currently displaying `areaName`. */
  private areaRowInAdminModal(areaName: string): Locator {
    return this.page.locator('.area-row', {hasText: areaName});
  }

  /**
   * Renames the area currently shown as `areaName` to `newName`.
   *
   * The row's rename button and its `adhocAreaRenameInput-{id}`/
   * `adhocAreaRenameSaveBtn-{id}` counterparts all key off the SAME
   * `area.id` (component template - frozen), so the id is read straight off
   * this row's own button `id` attribute immediately before clicking it,
   * rather than trusting a value resolved earlier in the test and
   * re-interpolated into a fresh locator afterwards. The id is resolved
   * ONCE, up front, while the name is still plain text, because once the
   * click swaps the row's `<span class="area-name">` for the input,
   * `hasText: areaName` (an ngModel VALUE, not text content) no longer
   * matches that row.
   *
   * History: the CI runs that got stuck waiting on `#adhocAreaRenameInput-2`
   * were ultimately caused by the component template binding `[attr.id]` on
   * the matInput - MatInput's own host binding (`'[id]': 'id'`, defaulting
   * to `mat-input-N`) overwrote it, so the id never existed in the DOM. The
   * template now binds `[id]` (MatInput's @Input) instead.
   */
  async renameAreaInAdminModal(areaName: string, newName: string): Promise<void> {
    const renameBtn = this.areaRowInAdminModal(areaName).locator('button[id^="adhocAreaRenameBtn-"]');
    const btnId = await renameBtn.getAttribute('id', { timeout: UI_TIMEOUT });
    const areaId = btnId!.replace('adhocAreaRenameBtn-', '');
    await renameBtn.click();
    const input = this.page.locator(`#adhocAreaRenameInput-${areaId}`);
    await fillInDialog(this.page, input, newName);
    await this.page.locator(`#adhocAreaRenameSaveBtn-${areaId}`).click();
  }

  /**
   * Deletes the area currently shown as `areaName`. Unlike rename, delete
   * never needs the row's numeric id at all - `adhocAreaDeleteBtn-{id}` is
   * clicked directly off this row (scoped by the row locator, not
   * reconstructed from a separately-resolved id), and the confirm button is
   * a single global id shared by whichever area is pending deletion.
   */
  async deleteAreaInAdminModal(areaName: string): Promise<void> {
    await this.areaRowInAdminModal(areaName).locator('button[id^="adhocAreaDeleteBtn-"]').click();
    await this.page.locator('#adhocAreaDeleteConfirmBtn').click();
  }

  async closeAreaAdminModal(): Promise<void> {
    await this.page.locator('#adhocAreaAdminCloseBtn').click();
  }

  tagFilterBtn(): Locator {
    return this.page.locator('#tag-filter-btn');
  }

  tagFilterPanel(): Locator {
    return this.page.locator('#tag-filter-panel');
  }

  async openTagFilterPanel(): Promise<void> {
    if (!(await this.tagFilterPanel().isVisible())) {
      await this.tagFilterBtn().click();
    }
    await this.tagFilterPanel().waitFor({ state: 'visible', timeout: 5000 });
  }

  tagFilterCheckbox(tagName: string): Locator {
    return this.page.locator('#tag-filter-rows .tag-filter-row').filter({ hasText: tagName }).locator('mat-checkbox');
  }

  async toggleTagFilter(tagName: string): Promise<void> {
    await this.openTagFilterPanel();
    await this.tagFilterCheckbox(tagName).click();
    await this.page.waitForTimeout(500);
  }

  /** The inner radio `<button>` of the OG/ELLER toggle - it carries `aria-checked`. */
  tagLogicRadio(logic: 'and' | 'or'): Locator {
    const label = logic === 'and' ? 'OG' : 'ELLER';
    return this.tagFilterPanel()
      .locator('.tag-logic-toggle mat-button-toggle', { hasText: label })
      .locator('button');
  }

  async setTagLogic(logic: 'and' | 'or'): Promise<void> {
    await this.openTagFilterPanel();
    await this.tagLogicRadio(logic).click({ timeout: UI_TIMEOUT });
  }

  async createTagInFilter(tagName: string): Promise<void> {
    await this.openTagFilterPanel();
    const input = this.page.locator('#toolbar-tag-ny input');
    // Point at the input first: after the previous create, the new tag row's
    // delete button can slide under the pointer, and its "Delete tag" tooltip
    // then covers the Create button for as long as the pointer stays there.
    await input.hover({ timeout: UI_TIMEOUT });
    await input.fill(tagName);
    await this.page.locator('#toolbar-tag-ny button').click();
    await this.page.waitForTimeout(800);
  }

  // ----- Tabs (M6 Web 1) ------------------------------------------------------

  tab(name: AdhocTab): Locator {
    return this.page.locator(`#adhocTab-${name}`);
  }

  /** Clicks a tab and waits for the list's `POST .../adhoc/index` it fires. */
  async selectTab(name: AdhocTab): Promise<void> {
    if ((await this.tab(name).getAttribute('aria-selected', { timeout: UI_TIMEOUT })) === 'true') {
      return;
    }
    await Promise.all([this.waitForAdhocApi(`select tab ${name}`, 'POST', 'index'), this.tab(name).click()]);
  }

  /** The tab's count: "(n)" on Åbne/Udførte/Arkiverede, the badge (absent = 0) on Til fordeling. */
  async tabCount(name: AdhocTab): Promise<number> {
    const counter = name === 'toDistribute'
      ? this.page.locator('#adhocToDistributeBadge')
      : this.tab(name).locator('.adhoc-tab-count');
    if ((await counter.count()) === 0) {
      return 0;
    }
    return Number((await counter.innerText()).trim());
  }

  async selectAssigneeFilter(name: string): Promise<void> {
    await Promise.all([
      this.waitForAdhocApi(`assignee filter ${name}`, 'POST', 'index'),
      this.pickOption('adhocAssigneeFilter', name),
    ]);
  }

  // ----- Regler + period (M6 WS-P) --------------------------------------------

  rulesTab(): Locator {
    return this.page.locator('#adhocTab-rules');
  }

  rulesView(): Locator {
    return this.page.locator('#adhocRules');
  }

  /** Clicks Regler and waits for `GET .../adhoc/rules` and the rule card. */
  async openRules(): Promise<void> {
    await Promise.all([this.waitForAdhocApi('open Regler', 'GET', 'rules'), this.rulesTab().click()]);
    await this.ruleCard().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  }

  ruleCard(): Locator {
    return this.page.locator('#adhocRuleSubmitOnly');
  }

  /** The switch's own button (role=switch, aria-checked). */
  ruleToggle(): Locator {
    return this.page.locator('#adhocRuleSubmitOnlyToggle button[role="switch"]');
  }

  async isRuleEnabled(): Promise<boolean> {
    return (await this.ruleToggle().getAttribute('aria-checked', { timeout: UI_TIMEOUT })) === 'true';
  }

  /** Switches the rule when it differs, waiting for `PUT .../rules/submit_only` (no old installs: no dialog). */
  async setRuleEnabled(on: boolean): Promise<void> {
    if ((await this.isRuleEnabled()) === on) {
      return;
    }
    await Promise.all([this.waitForAdhocApi(`rule ${on ? 'on' : 'off'}`, 'PUT', 'rules/submit_only'), this.ruleToggle().click()]);
    await expect(this.ruleToggle()).toHaveAttribute('aria-checked', String(on), { timeout: UI_TIMEOUT });
  }

  /** "Alle medarbejdere" (`'everyone'`) or a group chip by its name. */
  scopeChip(name: 'everyone' | string): Locator {
    return name === 'everyone'
      ? this.page.locator('#adhocRuleEveryone')
      : this.page.locator('#adhocRuleScope button.chip').filter({ hasText: name });
  }

  async clickScope(name: 'everyone' | string): Promise<void> {
    await Promise.all([this.waitForAdhocApi(`scope ${name}`, 'PUT', 'rules/submit_only'), this.scopeChip(name).click()]);
  }

  ruleConfirmDialog(): Locator {
    return this.page.locator('mat-dialog-container').filter({ has: this.page.locator('#adhocRuleEnableTitle') });
  }

  periodRow(): Locator {
    return this.page.locator('#adhocPeriodFilter');
  }

  periodChip(p: '30' | '60' | '90' | '6m' | '12m' | 'custom'): Locator {
    return this.page.locator(`#adhocPeriod-${p}`);
  }

  /** Picks a period chip, waiting for the list's `POST .../adhoc/index`; returns that response. */
  async selectPeriod(p: '30' | '60' | '90' | '6m' | '12m' | 'custom'): Promise<Response> {
    const [res] = await Promise.all([this.waitForAdhocApi(`period ${p}`, 'POST', 'index'), this.periodChip(p).click()]);
    return res;
  }

  periodActiveLine(): Locator {
    return this.page.locator('#adhocPeriodActive');
  }

  // ----- Table ---------------------------------------------------------------

  grid(): Locator {
    return this.page.locator('#adhocTaskTable');
  }

  row(taskTitle: string): Locator {
    return this.grid().locator('tr.adhoc-task-row').filter({ hasText: taskTitle });
  }

  async rowCount(): Promise<number> {
    return this.grid().locator('tr.adhoc-task-row').count();
  }

  /** A row's cell; fields `title|folder|property|assigned|deadline|status`. */
  columnCell(taskTitle: string, field: AdhocColumn): Locator {
    return this.row(taskTitle).locator(`td.col-${field}`);
  }

  statusChip(taskTitle: string): Locator {
    return this.columnCell(taskTitle, 'status').locator('.status-chip');
  }

  /** "Markér udført" in the panel (Ny/I gang only); opens the complete modal. */
  async completeTask(taskTitle: string): Promise<void> {
    await this.openTask(taskTitle);
    await this.page.locator('#adhocPanelComplete').click();
    await this.completeConfirmBtn().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  }

  /** Ticks a row's checkbox (managers only). */
  async checkRow(taskTitle: string): Promise<void> {
    await this.row(taskTitle).locator('td.col-select mat-checkbox').click();
  }

  // ----- Folder pane (M6 Web 7) ----------------------------------------------

  folderTree(): Locator {
    return this.page.locator('#adhocFolderTree');
  }

  folderRow(name: string): Locator {
    return this.folderTree().locator(`[data-folder-name="${name}"]`);
  }

  private folderTarget(name: string | 'all' | 'none'): Locator {
    if (name === 'all') {
      return this.page.locator('#adhocFolderAll');
    }
    if (name === 'none') {
      return this.page.locator('#adhocFolderNone');
    }
    return this.folderRow(name);
  }

  /** The open count shown on a tree row. */
  async folderCount(name: string | 'all' | 'none'): Promise<number> {
    return Number((await this.folderTarget(name).locator('.archive-folder-row__count').innerText()).trim());
  }

  folderError(): Locator {
    return this.page.locator('#adhocFolderTree .alert--error');
  }

  /** Selects a folder, "Alle opgaver" ('all') or "Uden mappe" ('none'); waits for the list reload. */
  async selectFolder(name: string | 'all' | 'none'): Promise<void> {
    const main = this.folderTarget(name).locator('.archive-folder-row__main');
    if ((await main.getAttribute('aria-current', { timeout: UI_TIMEOUT })) === 'true') {
      return;
    }
    await Promise.all([this.waitForAdhocApi(`select folder ${name}`, 'POST', 'index'), main.click()]);
  }

  /** Creates a folder at the top level, or inside `under` (selected first). */
  async createFolder(name: string, under?: string): Promise<void> {
    await this.selectFolder(under ?? 'all');
    await this.page.locator('#adhocNewFolderBtn').click();
    await this.fillInline(this.page.locator('#adhocNewFolderInput'), name);
    await this.clickAndWaitForApi('create folder', 'POST', 'folders', this.page.locator('#adhocNewFolderCreateBtn'));
    await expect(this.folderRow(name)).toBeVisible({ timeout: UI_TIMEOUT });
  }

  /**
   * Fills an inline input in the page: the folder pane (new folder, rename) and the side panel (an `aside`, not a
   * MatDialog - `fillInDialog` refuses fields outside a mat-dialog-container). The value check still applies.
   */
  private async fillInline(input: Locator, value: string): Promise<void> {
    await input.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await input.fill(value);
    await expect(input).toHaveValue(value, { timeout: UI_TIMEOUT });
  }

  /** Inline rename, saved with Enter. */
  async renameFolder(name: string, newName: string): Promise<void> {
    const row = this.folderRow(name);
    await row.hover();
    await row.locator('[id^="adhocFolderRename-"]').click();
    const input = row.locator('[id^="adhocFolderRenameInput-"]');
    await this.fillInline(input, newName);
    await Promise.all([this.waitForAdhocApi('rename folder', 'PUT', 'folders/\\d+'), input.press('Enter')]);
    await expect(this.folderRow(newName)).toBeVisible({ timeout: UI_TIMEOUT });
  }

  /** Deletes a folder: returns the confirm dialog's text, then confirms and waits for the real delete. */
  async deleteFolder(name: string): Promise<string> {
    const row = this.folderRow(name);
    await row.hover();
    await Promise.all([
      this.waitForAdhocApi('delete folder (dry run)', 'DELETE', 'folders/\\d+\\?dryRun=true'),
      row.locator('[id^="adhocFolderDelete-"]').click(),
    ]);
    const text = this.page.locator('#adhocFolderDeleteText');
    await text.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    const confirmText = (await text.innerText()).trim();
    await this.clickAndWaitForApi('delete folder', 'DELETE', 'folders/\\d+(\\?dryRun=false)?', this.page.locator('#adhocFolderDeleteConfirmBtn'));
    return confirmText;
  }

  /** Drags a task row onto a folder (or "Uden mappe") and waits for `POST .../adhoc/tasks/move`. */
  async dragTaskToFolder(taskTitle: string, folder: string | 'none'): Promise<void> {
    await Promise.all([
      this.waitForAdhocApi('drag task to folder', 'POST', 'tasks/move'),
      this.row(taskTitle).dragTo(this.folderTarget(folder)),
    ]);
  }

  /** Drags a folder before (upper 15 %), inside (middle) or after (lower 85 %) a target row, or onto "Alle opgaver". */
  async dragFolder(name: string, target: string | 'all', zone: 'before' | 'inside' | 'after'): Promise<void> {
    const targetRow = this.folderTarget(target);
    const box = await targetRow.boundingBox();
    if (!box) {
      throw new Error(`folder row "${target}" has no box to drop on`);
    }
    const ratio = zone === 'before' ? 0.15 : zone === 'after' ? 0.85 : 0.5;
    await this.folderRow(name).dragTo(targetRow, { targetPosition: { x: box.width / 2, y: box.height * ratio } });
  }

  /**
   * "Flyt mappe" without dragging: opens the row's picker, chooses the option whose visible text is `optionLabel`
   * (e.g. "Øverste niveau", "Før Drift", "Inde i Drift"), confirms and waits for `POST .../folders/{id}/move`.
   */
  async moveFolderViaMenu(name: string, optionLabel: string): Promise<void> {
    const row = this.folderRow(name);
    await row.hover();
    await row.locator('[id^="adhocFolderMove-"]').click();
    const select = this.folderTree().locator('select[id^="adhocFolderMoveSelect-"]');
    await select.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await select.selectOption({ label: optionLabel });
    await this.clickAndWaitForApi(
      'move folder (menu)',
      'POST',
      'folders/\\d+/move',
      this.folderTree().locator('[id^="adhocFolderMoveConfirm-"]'),
    );
  }

  /** The bulk "Flyt til mappe …" select: `folderLabel` is the folder's full path or "Uden mappe". */
  async bulkMoveTo(folderLabel: string): Promise<void> {
    await Promise.all([
      this.waitForAdhocApi('bulk move', 'POST', 'tasks/move'),
      this.pickOption('adhocBulkMoveSelect', folderLabel),
    ]);
  }

  // ----- Side panel (M6 Web 2-4) ---------------------------------------------

  panel(): Locator {
    return this.page.locator('#adhocPanel');
  }

  /** Opens `taskTitle` in the panel by a row click and waits for `GET .../adhoc/{id}`. */
  async openTask(taskTitle: string): Promise<void> {
    const row = this.row(taskTitle);
    const taskId = await row.getAttribute('data-task-id', { timeout: UI_TIMEOUT });
    // Only when the panel is there: a bare getAttribute waits (without a timeout) for an element that may never come.
    const openId = (await this.panel().count()) > 0
      ? await this.panel().getAttribute('data-task-id', { timeout: UI_TIMEOUT })
      : null;
    if (openId === taskId) {
      return;
    }
    await Promise.all([
      this.waitForAdhocApi(`open ${taskTitle}`, 'GET', '\\d+'),
      row.locator('td.col-title').click(),
    ]);
    await expect(this.panel()).toHaveAttribute('data-task-id', taskId as string, { timeout: UI_TIMEOUT });
  }

  async closePanel(): Promise<void> {
    await this.page.locator('#adhocPanelClose').click();
    await this.panel().waitFor({ state: 'detached', timeout: UI_TIMEOUT });
  }

  /** The "Kassér ændringer?" prompt shown when leaving with unsaved work. */
  blockedMessage(): Locator {
    return this.page.locator('#adhocPanelBlocked');
  }

  async discardChanges(): Promise<void> {
    await this.page.locator('#adhocPanelDiscardConfirm').click();
  }

  async selectPanelProperty(propertyName: string): Promise<void> {
    await this.pickOption('adhocPanelProperty', propertyName);
  }

  async selectPanelArea(areaName: string): Promise<void> {
    await this.pickOption('adhocPanelArea', areaName);
  }

  panelTitleInput(): Locator {
    return this.page.locator('#adhocPanelTitle');
  }

  async fillTitle(title: string): Promise<void> {
    await this.fillInline(this.panelTitleInput(), title);
  }

  panelDescriptionTextarea(): Locator {
    return this.page.locator('#adhocPanelDescription');
  }

  async fillDescription(text: string): Promise<void> {
    await this.fillInline(this.panelDescriptionTextarea(), text);
  }

  panelUrgentCheckbox(): Locator {
    return this.page.locator('#adhocPanelUrgent');
  }

  /**
   * Haster on/off through the checkbox's own input: the mat-checkbox host fills the panel's width, so a click on
   * its centre lands beside the box and label and toggles nothing.
   */
  async setUrgent(on: boolean): Promise<void> {
    const input = this.panelUrgentCheckbox().locator('input[type="checkbox"]');
    await input.setChecked(on, { timeout: UI_TIMEOUT });
    await expect(input).toBeChecked({ checked: on, timeout: UI_TIMEOUT });
  }

  panelTagChip(tagName: string): Locator {
    return this.panel().locator('[id^="adhocPanelTag-"]').filter({ hasText: tagName });
  }

  /** The tag chips that are on in the draft. */
  panelSelectedTagChips(): Locator {
    return this.panel().locator('[id^="adhocPanelTag-"][aria-pressed="true"]');
  }

  async selectPanelTag(tagName: string): Promise<void> {
    await this.panelTagChip(tagName).click();
  }

  /** "Ny etiket" + "Tilføj": creates a global tag and selects it in the draft. */
  async createPanelTag(tagName: string): Promise<void> {
    await this.fillInline(this.page.locator('#adhocPanelNewTag'), tagName);
    await this.clickAndWaitForApi('create tag', 'POST', 'tags', this.page.locator('#adhocPanelNewTagBtn'));
    await expect(this.panelSelectedTagChips().filter({ hasText: tagName })).toBeVisible({ timeout: UI_TIMEOUT });
  }

  /** Tildelt > Tilføj: opens the person/group picker unless it is open already. */
  async openAssigneePicker(): Promise<void> {
    if (!(await this.page.locator('#adhocAssigneePicker').isVisible())) {
      await this.page.locator('#adhocAssigneeAdd').click();
      await this.page.locator('#adhocAssigneePicker').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    }
  }

  /** Tildelt > Tilføj > search the person and toggle the chip (pending until Udsend / create). */
  async assignPanelWorker(workerName: string): Promise<void> {
    await this.openAssigneePicker();
    await this.fillInline(this.page.locator('#adhocAssigneeSearch'), workerName);
    await this.page.locator('#adhocAssigneePicker [id^="adhocAssigneeWorker-"]').filter({ hasText: workerName }).click();
    await expect(this.page.locator('#adhocAssigneeBox .adhoc-assignee').filter({ hasText: workerName })).toBeVisible({ timeout: UI_TIMEOUT });
  }

  /** A group chip in the open Tildelt picker. */
  assigneeGroupChip(groupName: string): Locator {
    return this.page.locator('#adhocAssigneePicker [id^="adhocAssigneeGroup-"]').filter({ hasText: groupName });
  }

  async assignGroup(groupName: string): Promise<void> {
    await this.openAssigneePicker();
    await this.assigneeGroupChip(groupName).click();
  }

  /** The newest green toast's message. */
  successToast(): Locator {
    return this.page.locator('.toast-success .toast-message').first();
  }

  pendingSummary(): Locator {
    return this.page.locator('#adhocPendingSummary');
  }

  async quickDeadline(which: 'today' | 'tomorrow' | 'week'): Promise<void> {
    const id = { today: '#adhocDeadlineToday', tomorrow: '#adhocDeadlineTomorrow', week: '#adhocDeadlineWeek' }[which];
    await this.page.locator(id).click();
    await expect(this.page.locator(id)).toHaveAttribute('aria-pressed', 'true', { timeout: UI_TIMEOUT });
  }

  /** "Sæt dato" and the month grid: `month` is 1-12; moves month by month to the date, then picks it. */
  async pickPanelDeadline(year: number, month: number, day: number): Promise<void> {
    const pad = (n: number) => String(n).padStart(2, '0');
    const target = `${year}-${pad(month)}-${pad(day)}`;
    await this.page.locator('#adhocDeadlinePick').click({ timeout: UI_TIMEOUT });
    const calendar = this.page.locator('#adhocDeadlineCalendar');
    await calendar.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    // The third week row always lies inside the shown month.
    const monthDay = calendar.locator('tbody tr').nth(2).locator('button[data-date]').first();
    for (let i = 0; i < 24; i++) {
      const shownDate = (await monthDay.getAttribute('data-date', { timeout: UI_TIMEOUT })) ?? '';
      const shown = shownDate.slice(0, 7);
      if (shown === target.slice(0, 7)) {
        break;
      }
      await calendar.locator(shown < target.slice(0, 7) ? '#adhocCalNext' : '#adhocCalPrev').click({ timeout: UI_TIMEOUT });
      // The host coalesces change detection into the next frame, so the old month is still in the DOM when click()
      // returns. Reading it again would step a month too far.
      await expect(monthDay).not.toHaveAttribute('data-date', shownDate, { timeout: UI_TIMEOUT });
    }
    await calendar.locator(`button[data-date="${target}"]`).click({ timeout: UI_TIMEOUT });
    await calendar.waitFor({ state: 'detached', timeout: UI_TIMEOUT });
  }

  /** Mappe applies at once: `POST .../adhoc/tasks/move`. */
  async moveTaskToFolderInPanel(folderLabel: string): Promise<void> {
    await Promise.all([
      this.waitForAdhocApi('move in panel', 'POST', 'tasks/move'),
      this.pickOption('adhocPanelFolder', folderLabel),
    ]);
  }

  /** Udsend: `POST .../adhoc/{id}/dispatch`; the panel closes on success. */
  async dispatch(): Promise<void> {
    await this.clickAndWaitForApi('dispatch', 'POST', '\\d+/dispatch', this.page.locator('#adhocDispatchBtn'));
    await this.panel().waitFor({ state: 'detached', timeout: UI_TIMEOUT });
  }

  historyRows(): Locator {
    return this.page.locator('#adhocPanelHistory [data-type]');
  }

  async archiveTask(taskTitle: string): Promise<void> {
    await this.openTask(taskTitle);
    await this.clickAndWaitForApi('archive', 'POST', '\\d+/archive', this.page.locator('#adhocPanelArchive'));
  }

  async restoreTask(taskTitle: string): Promise<void> {
    await this.openTask(taskTitle);
    await this.clickAndWaitForApi('restore', 'POST', '\\d+/restore', this.page.locator('#adhocPanelRestore'));
  }

  /** Slet in the footer, the inline C8 bar, then `DELETE .../adhoc/{id}`; the panel closes. */
  async deleteTask(taskTitle: string): Promise<void> {
    await this.openTask(taskTitle);
    await this.deleteOpenTask();
  }

  /** Deletes the task the panel shows (e.g. a copy that shares its source's title). */
  async deleteOpenTask(): Promise<void> {
    await this.page.locator('#adhocPanelDelete').click();
    await this.page.locator('#adhocPanelDeleteBar').waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await this.clickAndWaitForApi('delete', 'DELETE', '\\d+', this.page.locator('#adhocPanelDeleteConfirm'));
    await this.panel().waitFor({ state: 'detached', timeout: UI_TIMEOUT });
  }

  // ----- Panel photos (#1099/#1100; explicit add/remove, §10.3) ---------------

  /** The panel's hidden photo picker; edit mode uploads at once, create mode queues a preview. */
  photoUploadInput(): Locator {
    return this.page.locator('#adhocPanelPhotoInput');
  }

  /** Existing (server-side) photo thumbnails in the open panel. */
  photoThumbs(): Locator {
    return this.panel().locator('span.adhoc-photo[id^="adhocPanelPhoto-"]');
  }

  /** Queued (create-mode, not yet uploaded) photo previews. */
  queuedPhotoThumbs(): Locator {
    return this.panel().locator('span.adhoc-photo[id^="adhocPanelQueuedPhoto-"]');
  }

  photoDeleteBtn(index = 0): Locator {
    return this.photoThumbs().nth(index).locator('.adhoc-photo__remove');
  }

  queuedPhotoDeleteBtn(index = 0): Locator {
    return this.queuedPhotoThumbs().nth(index).locator('.adhoc-photo__remove');
  }

  /** "Slet" in the "Slet billede?" confirm modal. */
  photoDeleteConfirmBtn(): Locator {
    return this.page.locator('#adhocPhotoDeleteConfirmBtn');
  }

  /** "Annuller" in the "Slet billede?" confirm modal. */
  photoDeleteCancelBtn(): Locator {
    return this.page.locator('#adhocPhotoDeleteCancelBtn');
  }

  /**
   * The remove-X, then "Slet" in "Slet billede?". An existing photo is deleted at once
   * (`DELETE .../adhoc/{id}/photos/{photoId}`); a queued preview just goes.
   */
  async deletePhoto(index = 0, kind: 'existing' | 'queued' = 'existing'): Promise<void> {
    const deleteBtn = kind === 'queued' ? this.queuedPhotoDeleteBtn(index) : this.photoDeleteBtn(index);
    await deleteBtn.click();
    await this.photoDeleteConfirmBtn().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    if (kind === 'existing') {
      await this.clickAndWaitForApi('remove photo', 'DELETE', '\\d+/photos/\\d+', this.photoDeleteConfirmBtn());
    } else {
      await this.photoDeleteConfirmBtn().click();
    }
    await this.photoDeleteConfirmBtn().waitFor({ state: 'detached', timeout: UI_TIMEOUT });
  }

  /** The remove-X, but "Annuller" in the confirm modal - the photo stays. */
  async cancelPhotoDelete(index = 0, kind: 'existing' | 'queued' = 'existing'): Promise<void> {
    const deleteBtn = kind === 'queued' ? this.queuedPhotoDeleteBtn(index) : this.photoDeleteBtn(index);
    await deleteBtn.click();
    await this.photoDeleteCancelBtn().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await this.photoDeleteCancelBtn().click();
    await this.photoDeleteCancelBtn().waitFor({ state: 'detached', timeout: UI_TIMEOUT });
  }

  // ----- #1565 helpers: login, adhoc API waits -------------------------------

  /** Logs in as the default admin from the app root. Seed tests use this before visiting other pages. */
  async login(): Promise<void> {
    await this.page.goto(ADHOC_BASE_URL);
    await new LoginPage(this.page).login();
  }

  /** Logs in and opens the Overblik page - the preamble of every non-seed #1565 test. */
  async loginAndOpenAdhoc(): Promise<void> {
    await this.login();
    await this.goToAdhoc();
  }

  /**
   * Live sync: resolves when this page's WebSocket to `/hub/backend-configuration` has received one `"code":"ok"`
   * frame (a `JoinAdhocProperty` answer) per followed property - `propertyIds.length` of the page's own `GET adhoc/me`.
   * The page joins them in parallel, so the first ok proves only one join. Call it BEFORE the navigation that opens
   * the socket, keep the promise, and await it afterwards. A join answering ok is not proof the gate is on - only
   * `adhoc/me` says that.
   */
  async liveHubJoined(): Promise<void> {
    const me = waitForApiResponse(
      this.page,
      'GET adhoc/me (followed properties)',
      (r) => /\/adhoc\/me(\?|$)/.test(r.url()) && r.request().method() === 'GET',
      UI_TIMEOUT,
    );
    ignoreUnhandledRejections(me);
    const ws = await this.page.waitForEvent('websocket', {
      predicate: (w) => w.url().includes('/hub/backend-configuration'),
      timeout: UI_TIMEOUT,
    });
    let okFrames = 0;
    ws.on('framereceived', (f) => {
      if (String(f.payload).includes('"code":"ok"')) {
        okFrames++;
      }
    });
    const followed: unknown[] = (await (await me).json())?.model?.propertyIds ?? [];
    await expect.poll(() => okFrames, { timeout: UI_TIMEOUT }).toBeGreaterThanOrEqual(followed.length);
  }

  /**
   * Arms a bounded wait for `METHOD /api/backend-configuration-pn/adhoc/<path>`
   * where `<path>` matches `pathRegex`, e.g. `'\\d+/photos'` (end-anchored, so
   * `'\\d+'` never matches a `.../{id}/photos` call). Arm it before the action
   * that fires the call.
   */
  waitForAdhocApi(label: string, method: string, pathRegex: string): Promise<Response> {
    const urlRegex = new RegExp(`/api/backend-configuration-pn/adhoc/${pathRegex}$`);
    return waitForApiResponse(
      this.page,
      `${method} .../adhoc/${pathRegex} (${label})`,
      (r) => urlRegex.test(r.url()) && r.request().method() === method,
      API_TIMEOUT,
    );
  }

  private async clickAndWaitForApi(label: string, method: string, pathRegex: string, target: Locator): Promise<void> {
    await Promise.all([this.waitForAdhocApi(label, method, pathRegex), target.click()]);
  }

  // ----- Panel comments (C10) --------------------------------------------------

  /** Kommentarer - edit mode only, never in create mode. */
  commentSection(): Locator {
    return this.page.locator('#adhocPanelCommentsBox');
  }

  commentRows(): Locator {
    return this.commentSection().locator('.adhoc-comment');
  }

  commentTexts(): Locator {
    return this.commentRows().locator('.adhoc-comment__text');
  }

  commentComposer(): Locator {
    return this.page.locator('#adhocPanelCommentInput');
  }

  /** Types `text` and presses Enter (posts at once, no Gem), awaiting `POST .../adhoc/{id}/comments`. */
  async addComment(text: string): Promise<void> {
    await this.fillInline(this.commentComposer(), text);
    await Promise.all([this.waitForAdhocApi('add comment', 'POST', '\\d+/comments'), this.commentComposer().press('Enter')]);
  }

  /**
   * "…" > "Kopiér opgave" in the panel, then the copy modal. The copy exists as soon as
   * `POST .../adhoc/{id}/copy` returns; the panel then opens on the copy (same title).
   */
  async copyTask(taskTitle: string, withComments: boolean): Promise<void> {
    await this.openTask(taskTitle);
    const sourceId = await this.panel().getAttribute('data-task-id', { timeout: UI_TIMEOUT });
    await this.page.locator('#adhocPanelMore').click();
    await this.page.locator('.cdk-overlay-container #adhocPanelCopy').click();
    const confirmBtn = withComments ? this.copyWithCommentsBtn() : this.copyWithoutCommentsBtn();
    await confirmBtn.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await this.clickAndWaitForApi('copy adhoc task', 'POST', '\\d+/copy', confirmBtn);
    await expect(this.panel()).not.toHaveAttribute('data-task-id', sourceId as string, { timeout: UI_TIMEOUT });
    await expect(this.panelTitleInput()).toHaveValue(taskTitle, { timeout: UI_TIMEOUT });
  }

  /** Creates a task on `propertyName` from "Ny opgave", ticking each of `tags` (which must already exist). */
  async createTaskWithTags(propertyName: string, title: string, tags: string[]): Promise<void> {
    await this.openNewTask();
    await this.selectPanelProperty(propertyName);
    await this.fillTitle(title);
    for (const tag of tags) {
      await this.selectPanelTag(tag);
      await expect(this.panelSelectedTagChips().filter({ hasText: tag })).toBeVisible({ timeout: UI_TIMEOUT });
    }
    await this.savePanel(true);
  }

  // ----- Tag delete in the filter popup (#1565) --------------------------------

  tagFilterRow(tagName: string): Locator {
    return this.page.locator('#tag-filter-rows .tag-filter-row').filter({ hasText: tagName });
  }

  /** The tag-count badge on `#tag-filter-btn` - only rendered while at least one tag filter is active. */
  tagFilterCountBadge(): Locator {
    return this.tagFilterBtn().locator('.tag-count-badge');
  }

  /** Clicks the row's delete icon (`#toolbar-tag-admin-{id}`; no confirm modal) and awaits `DELETE .../adhoc/tags/{id}`. */
  async deleteTagInFilter(tagName: string): Promise<void> {
    await this.openTagFilterPanel();
    await this.clickAndWaitForApi(
      'delete tag',
      'DELETE',
      'tags/\\d+',
      this.tagFilterRow(tagName).locator('button[id^="toolbar-tag-admin-"]'),
    );
  }

  /** Gem in the draft bar (edit mode). */
  panelSaveBtn(): Locator {
    return this.page.locator('#adhocDraftSave');
  }

  /** Gem: `PUT .../adhoc/{id}`; the panel stays open and the draft bar goes. */
  async saveEditedPanel(): Promise<void> {
    await this.clickAndWaitForApi('update adhoc task', 'PUT', '\\d+', this.panelSaveBtn());
    await this.page.locator('#adhocDraftBar').waitFor({ state: 'detached', timeout: UI_TIMEOUT });
  }

  /**
   * Create mode: "Opret opgave" / "Opret og udsend" (`POST .../adhoc/`), then the panel closes. Edit mode: Gem.
   * Without recipients a new web task lands in Til fordeling (WS-O O7).
   */
  async savePanel(waitForCreate = false): Promise<void> {
    if ((await this.panel().getAttribute('data-mode', { timeout: UI_TIMEOUT })) !== 'create') {
      await this.saveEditedPanel();
      return;
    }
    const create = this.page.locator('#adhocPanelCreate');
    if (waitForCreate) {
      await Promise.all([
        waitForApiResponse(
          this.page,
          'POST /api/backend-configuration-pn/adhoc/ (create adhoc task)',
          (r) => r.url().endsWith('/api/backend-configuration-pn/adhoc/') && r.request().method() === 'POST',
          API_TIMEOUT,
        ),
        create.click(),
      ]);
    } else {
      await create.click();
    }
    await this.panel().waitFor({ state: 'detached', timeout: UI_TIMEOUT });
  }

  // ----- Modals: copy / complete ----------------------------------------------------

  copyWithCommentsBtn(): Locator {
    return this.page.locator('#adhocCopyWithCommentsBtn');
  }

  copyWithoutCommentsBtn(): Locator {
    return this.page.locator('#adhocCopyWithoutCommentsBtn');
  }

  copyCancelBtn(): Locator {
    return this.page.locator('#adhocCopyCancelBtn');
  }

  async selectCompletePerformer(workerName: string): Promise<void> {
    await this.pickOption('adhocCompletePerformerSelect', workerName);
  }

  completeConfirmBtn(): Locator {
    return this.page.locator('#adhocCompleteConfirmBtn');
  }

  completeCancelBtn(): Locator {
    return this.page.locator('#adhocCompleteCancelBtn');
  }

  async confirmComplete(): Promise<void> {
    await Promise.all([
      waitForApiResponse(
        this.page,
        'POST .../completed (complete adhoc task)',
        (r) => r.url().includes('/completed') && r.request().method() === 'POST',
        API_TIMEOUT,
      ),
      this.completeConfirmBtn().click(),
    ]);
  }

  // ---- KPI tiles (WS-U) ------------------------------------------------------

  kpis(): Locator {
    return this.page.locator('#adhocKpis');
  }

  kpiTile(key: AdhocKpiKey): Locator {
    return this.page.locator(`#adhocKpi-${key}`);
  }

  kpiValue(key: AdhocKpiKey): Locator {
    return this.kpiTile(key).locator('.kpi-card__value');
  }

  kpiStatus(): Locator {
    return this.page.locator('#adhocKpiStatus');
  }

  /**
   * Answers `GET adhoc/kpis` without the server: `{success: true, model}`, `{success: false}` when `model` is null, or
   * an empty reply with `status` when it is not 200. Install it before the page loads. The returned array collects
   * every request URL, so a test can read the query the page sent.
   */
  async mockKpis(model: object | null, status = 200): Promise<string[]> {
    const urls: string[] = [];
    await this.page.route('**/api/backend-configuration-pn/adhoc/kpis**', async (route) => {
      urls.push(route.request().url());
      if (status !== 200) {
        await route.fulfill({ status, contentType: 'application/json', body: '{}' });
        return;
      }
      const body = model ? { success: true, message: '', model } : { success: false, message: 'x' };
      await route.fulfill({ status: 200, contentType: 'application/json', body: JSON.stringify(body) });
    });
    return urls;
  }
}
