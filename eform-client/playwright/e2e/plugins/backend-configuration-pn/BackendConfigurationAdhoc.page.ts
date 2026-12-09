import { Page, Locator, Response, expect } from '@playwright/test';
import { generateRandmString, selectValueInNgSelector, selectDateOnNewDatePicker } from '../../helper-functions';
import { LoginPage } from '../../Page objects/Login.page';
import { API_TIMEOUT, UI_TIMEOUT, ignoreUnhandledRejections, waitForApiResponse } from './wait-helpers';
import { fillInDialog } from './dialog-helpers';

/**
 * Page object for the "Adhoc overblik" dashboard
 * (`/plugins/backend-configuration-pn/adhoc-tasks`) - covers the Overblik
 * table + toolbar filters (M5/F5-F6), the "Ny opgave"/"Vis opgave" side
 * drawer (F7), the delete/copy/complete modals (F8) and the Historik tab
 * (F8). DOM reference (source read while writing this suite, M5/T1 -
 * `eform-backendconfiguration-plugin/eform-client/src/app/.../modules/adhoc/`):
 *
 *   - Nav: `#backend-configuration-pn-adhoc` (E2EId seeded by
 *     `EformBackendConfigurationPlugin.cs`, M5/P1).
 *   - Top bar (`adhoc-container.component.html`): Overblik/Historik
 *     `.segmented` radiogroup - the option buttons
 *     `#backend-configuration-pn-adhoc-view-list` / `-view-history` are
 *     `role=radio` and carry `aria-checked`; "Ny opgave" `#backend-configuration-pn-adhoc-new-task`.
 *   - Tabs (M6 Web 1, `adhoc-container.component.html`): `.tabs[role=tablist]`
 *     with `#adhocTab-toDistribute|open|done|archived`; counts in
 *     `.adhoc-tab-count`, the red "Til fordeling" count in `#adhocToDistributeBadge`.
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
 *     rows `tr.adhoc-task-row`, cells `td.col-<field>` (title, folder,
 *     property, assigned, deadline, status). Row `mat-menu` items carry BOTH
 *     an `id="adhoc<Action>Btn-{{i}}"` (row index, not task id) AND a stable
 *     class (`.adhocViewBtn`/`.adhocEditBtn`/`.adhocCopyBtn`/`.adhocDeleteBtn`/
 *     `.adhocCompleteBtn`) - this page object uses the class, since only one
 *     row's menu is open (and thus in the CDK overlay) at a time. "Udfør
 *     opgave" lives in that menu on Ny/I gang rows. NO archive action in the
 *     table - only in Historik.
 *   - Drawer (`adhoc-task-drawer.component.html`): a right-anchored,
 *     full-height `MatDialog` (`.adhoc-drawer` root). Reactive-form fields
 *     have no ids but keep their `formControlName` as a literal
 *     `formcontrolname` DOM attribute (repo convention - see
 *     `n/calendar-default-board.spec.ts`). Three flat, always-visible
 *     sections (calendar-module "gcal" idiom - icon-led rows, NO expansion
 *     panels): `#ny-sektion-ejendommen` (property/area/title/description/
 *     urgent/tags `#ny-sektion-tags`/photos+comments),
 *     `#ny-sektion-tildeling` (assignment - Kun tildelte/Alle
 *     `.adhoc-execution-rule-toggle` mat-button-toggle-group, disabled in
 *     the read-only "view" drawer; NO teams), `#ny-sektion-deadline-paamindelse`
 *     (deadline/reminders). `expandSection()` is retained as a no-op-safe
 *     helper (it only clicks when a `mat-expansion-panel-header` actually
 *     exists) so specs keep passing against either markup.
 *   - Drawer photos (#1099/#1100): thumbnails carry
 *     `data-e2e="adhoc-photo-thumb"` (existing/server-side) /
 *     `"adhoc-photo-thumb-queued"` (create-mode previews), each with a
 *     `data-e2e="adhoc-photo-delete-btn"` delete-X (design-spec thumbnail
 *     Variant C). Clicking the X opens the "Slet billede?" confirm modal
 *     (`#adhocPhotoDeleteConfirmBtn`/`-CancelBtn`) - NOTHING is removed
 *     until confirm; cancel/ESC/scrim-click keeps the photo.
 *   - Modals: delete (`#adhocDeleteConfirmBtn`/`-CancelBtn`), copy
 *     (`#adhocCopyWithCommentsBtn`/`-WithoutCommentsBtn`/`-CancelBtn`),
 *     complete (`#adhocCompletePerformerSelect` - optional, no PIN field per
 *     F8's documented deviation - `#adhocCompleteConfirmBtn`/`-CancelBtn`).
 *   - Historik (`adhoc-history.component.html`, #1095 mockup parity):
 *     `#history-view`, `#history-data-table` - a plain 9-column task table,
 *     one `tr.history-row` per Completed/Archived task (the old per-event
 *     day-grouped timeline is gone). Row menu button ids are plain
 *     `adhocHistoryActionMenu-{taskId}` (same shape for
 *     `adhocHistoryArchiveBtn-`/`-CopyBtn-`/`-DeleteBtn-`) - one row per
 *     task means no per-event discriminators anymore; this page object only
 *     ever matches the stable prefixes via `id^=`. Archive is only offered
 *     while the row's status is "Løst" (completed). This is the ONLY place
 *     Archive lives (the table's row menu never offers it).
 */
const ADHOC_BASE_URL = 'http://localhost:4200';

export type AdhocTab = 'toDistribute' | 'open' | 'done' | 'archived';
export type AdhocColumn = 'title' | 'folder' | 'property' | 'assigned' | 'deadline' | 'status';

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

  viewListBtn(): Locator {
    return this.page.locator('#backend-configuration-pn-adhoc-view-list');
  }

  viewHistoryBtn(): Locator {
    return this.page.locator('#backend-configuration-pn-adhoc-view-history');
  }

  /** The view options are themselves the radio buttons; kept as aliases of the option locators. */
  viewListRadio(): Locator {
    return this.viewListBtn();
  }

  viewHistoryRadio(): Locator {
    return this.viewHistoryBtn();
  }

  newTaskBtn(): Locator {
    return this.page.locator('#backend-configuration-pn-adhoc-new-task');
  }

  async goToOverview(): Promise<void> {
    await this.viewListBtn().click();
    await this.mainListView().waitFor({ state: 'visible', timeout: 15000 });
  }

  async goToHistory(): Promise<void> {
    // Await the `history/index` round-trip the tab fires on navigation
    // (AdhocHistoryComponent.ngOnInit) so callers see a populated table,
    // not a still-loading one - returning on #history-view visibility alone
    // would let a subsequent row lookup race the data fetch.
    const historyResponsePromise = waitForApiResponse(
      this.page,
      'POST /api/backend-configuration-pn/adhoc/history/index (history tab)',
      (r) => r.url().includes('/api/backend-configuration-pn/adhoc/history/index') && r.request().method() === 'POST',
      API_TIMEOUT,
    );
    // The click is awaited first, so this bounded wait can reject before we
    // reach its `await`; the handler keeps that from failing the run early.
    ignoreUnhandledRejections(historyResponsePromise);
    await this.viewHistoryBtn().click();
    await historyResponsePromise;
    await this.historyView().waitFor({ state: 'visible', timeout: 15000 });
  }

  async openNewTask(): Promise<void> {
    await this.newTaskBtn().click();
    await this.drawerRoot().waitFor({ state: 'visible', timeout: 15000 });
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
    await selectValueInNgSelector(this.page, '#ejendom', propertyName);
  }

  async selectAreaFilter(areaName: string): Promise<void> {
    await selectValueInNgSelector(this.page, '#toolbar-omraade', areaName);
  }

  /**
   * Opens the toolbar area filter (`#toolbar-omraade`, an `mtx-select` -
   * itself a thin wrapper around `@ng-select/ng-select`'s `NgSelectComponent`,
   * per `MtxSelect`'s template in `@ng-matero/extensions/fesm2022/mtxSelect.mjs`),
   * scrapes the visible option labels straight from the real ng-select
   * dropdown markup (`ng-dropdown-panel` > `.ng-option` - verified against
   * `@ng-select/ng-select/fesm2022/*.mjs`, and the same tokens sibling specs
   * already assert against, e.g. `k/time-registration-dashboard-visibility.spec.ts`'s
   * `getAvailableSiteNames()` and `y/task-list-modal-validation.spec.ts`), then
   * closes it with Escape (that same sibling helper's close idiom) - leaving
   * the current selection untouched, so callers don't need a `''` "clear"
   * step that has no precedent elsewhere in this suite.
   */
  async areaFilterOptions(): Promise<string[]> {
    const filterSelect = this.page.locator('#toolbar-omraade');
    await filterSelect.click();
    const dropdownPanel = this.page.locator('ng-dropdown-panel');
    await dropdownPanel.waitFor({ state: 'visible', timeout: 10000 });
    const names = await dropdownPanel.locator('.ng-option').allInnerTexts();
    await this.page.keyboard.press('Escape');
    await dropdownPanel.waitFor({ state: 'hidden', timeout: 5000 });
    return names.map((n) => n.trim());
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
    const btnId = await renameBtn.getAttribute('id');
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
    await this.page.locator('#toolbar-tag-ny input').fill(tagName);
    await this.page.locator('#toolbar-tag-ny button').click();
    await this.page.waitForTimeout(800);
  }

  // ----- Tabs (M6 Web 1) ------------------------------------------------------

  tab(name: AdhocTab): Locator {
    return this.page.locator(`#adhocTab-${name}`);
  }

  /** Clicks a tab and waits for the list's `POST .../adhoc/index` it fires. */
  async selectTab(name: AdhocTab): Promise<void> {
    if ((await this.tab(name).getAttribute('aria-selected')) === 'true') {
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
      selectValueInNgSelector(this.page, '#adhocAssigneeFilter', name),
    ]);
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

  /** "Udfør opgave" from the row menu (Ny/I gang rows only); opens the complete modal. */
  async completeTask(taskTitle: string): Promise<void> {
    await this.openRowMenu(taskTitle);
    await this.page.locator('.cdk-overlay-container [id^="adhocCompleteBtn-"]').click();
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
    if ((await main.getAttribute('aria-current')) === 'true') {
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
   * Fills an inline input in the folder pane (new folder, rename). These live in the page, not in a
   * MatDialog, so `fillInDialog`'s dialog-settle wait does not apply; the value check still does.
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
      selectValueInNgSelector(this.page, '#adhocBulkMoveSelect', folderLabel),
    ]);
  }

  async openRowMenu(taskTitle: string): Promise<void> {
    await this.row(taskTitle).locator('button[id^="adhocActionMenu-"]').click();
    await this.page.locator('.mat-mdc-menu-panel').waitFor({ state: 'visible', timeout: 5000 });
  }

  viewMenuItem(): Locator {
    return this.page.locator('.adhocViewBtn');
  }

  editMenuItem(): Locator {
    return this.page.locator('.adhocEditBtn');
  }

  copyMenuItem(): Locator {
    return this.page.locator('.adhocCopyBtn');
  }

  deleteMenuItem(): Locator {
    return this.page.locator('.adhocDeleteBtn');
  }

  completeMenuItem(): Locator {
    return this.page.locator('.adhocCompleteBtn');
  }

  // ----- Drawer ----------------------------------------------------------------

  drawerRoot(): Locator {
    return this.page.locator('.adhoc-drawer');
  }

  async closeDrawer(): Promise<void> {
    await this.page.locator('#adhoc-drawer-close').click();
    await this.drawerRoot().waitFor({ state: 'detached', timeout: 10000 });
  }

  drawerCompleteBtn(): Locator {
    return this.page.locator('#adhoc-drawer-complete');
  }

  /**
   * Ensures one of the drawer's three `ny-sektion-*` sections is interactable.
   * Since the drawer's calendar-idiom restyle the sections are flat
   * always-visible blocks (no `mat-expansion-panel`), so this is a no-op
   * unless a collapsible header actually exists inside the section - kept
   * expand-capable so specs calling it stay valid against either markup.
   */
  async expandSection(sectionId: string): Promise<void> {
    const panel = this.page.locator(`#${sectionId}`);
    const header = panel.locator('mat-expansion-panel-header');
    if ((await header.count()) === 0) {
      return; // flat section - always visible, nothing to expand
    }
    const classAttr = (await panel.getAttribute('class')) ?? '';
    if (!classAttr.includes('mat-expanded')) {
      await header.click();
      await this.page.waitForTimeout(400);
    }
  }

  async selectDrawerProperty(propertyName: string): Promise<void> {
    await selectValueInNgSelector(this.page, '.adhoc-drawer mtx-select[formcontrolname="propertyId"]', propertyName);
  }

  async selectDrawerArea(areaName: string): Promise<void> {
    await selectValueInNgSelector(this.page, '.adhoc-drawer mtx-select[formcontrolname="areaId"]', areaName);
  }

  drawerTitleInput(): Locator {
    return this.page.locator('.adhoc-drawer input[formcontrolname="title"]');
  }

  drawerDescriptionTextarea(): Locator {
    return this.page.locator('.adhoc-drawer textarea[formcontrolname="description"]');
  }

  drawerUrgentCheckbox(): Locator {
    return this.page.locator('.adhoc-drawer mat-checkbox[formcontrolname="urgent"]');
  }

  drawerSelectedTagChips(): Locator {
    return this.page.locator('#ny-tags-valgt-wrap mat-chip');
  }

  drawerTagCheckbox(tagName: string): Locator {
    return this.page.locator('#ny-sektion-tags mat-checkbox').filter({ hasText: tagName });
  }

  async selectDrawerTag(tagName: string): Promise<void> {
    await this.drawerTagCheckbox(tagName).click();
  }

  async createDrawerTag(tagName: string): Promise<void> {
    await fillInDialog(this.page, this.page.locator('#ny-sektion-tags input'), tagName);
    await this.page.locator('#ny-sektion-tags button', { hasText: 'Opret tag' }).click();
    await this.page.waitForTimeout(800);
  }

  /** The inner radio `<button>` of the Kun tildelte/Alle toggle - it carries `aria-checked`. */
  executionRuleRadio(rule: 'assignedOnly' | 'everyone'): Locator {
    const label = rule === 'assignedOnly' ? 'Kun tildelte' : 'Alle';
    return this.page
      .locator('#ny-sektion-tildeling .adhoc-execution-rule-toggle mat-button-toggle', { hasText: label })
      .locator('button');
  }

  async setExecutionRule(rule: 'assignedOnly' | 'everyone'): Promise<void> {
    await this.expandSection('ny-sektion-tildeling');
    await this.executionRuleRadio(rule).click({ timeout: UI_TIMEOUT });
  }

  drawerWorkerCheckbox(workerName: string): Locator {
    return this.page.locator('#ny-sektion-tildeling mat-checkbox').filter({ hasText: workerName });
  }

  async assignDrawerWorker(workerName: string): Promise<void> {
    await this.expandSection('ny-sektion-tildeling');
    await this.drawerWorkerCheckbox(workerName).click();
  }

  deadlineInput(): Locator {
    return this.page.locator('.adhoc-drawer input[formcontrolname="deadline"]');
  }

  async pickDrawerDeadline(year: number, month: number, day: number): Promise<void> {
    await this.expandSection('ny-sektion-deadline-paamindelse');
    await this.page
      .locator('.adhoc-drawer mat-form-field:has(input[formcontrolname="deadline"]) mat-datepicker-toggle')
      .click();
    await this.page.locator('.mat-datepicker-content').waitFor({ state: 'visible', timeout: 5000 });
    await selectDateOnNewDatePicker(this.page, year, month, day);
  }

  // ----- Drawer photos (#1099/#1100) -----------------------------------------

  /**
   * The drawer's hidden photo picker - the `<input type="file">` inside
   * `label.photo-upload-btn` (`adhoc-task-drawer.component.html`).
   * `setInputFiles` works on a hidden input; same idiom as
   * `w/calendar-attachments.spec.ts` with `#calendarEventAttachInput`.
   * In EDIT mode the selection uploads immediately
   * (`onFilesSelected` -> `POST .../adhoc/{id}/photos`), so the round-trip
   * can be awaited; in CREATE mode it only queues a preview
   * (`queuedPhotoThumbs()`).
   */
  photoUploadInput(): Locator {
    return this.page.locator('.adhoc-drawer .photo-upload-btn input[type="file"]');
  }

  /** Existing (server-side) photo thumbnails in the open drawer. */
  photoThumbs(): Locator {
    return this.page.locator('.adhoc-drawer [data-e2e="adhoc-photo-thumb"]');
  }

  /** Queued (create-mode, not yet uploaded) photo preview thumbnails. */
  queuedPhotoThumbs(): Locator {
    return this.page.locator('.adhoc-drawer [data-e2e="adhoc-photo-thumb-queued"]');
  }

  /** The always-visible delete-X on the `index`-th existing photo thumbnail. */
  photoDeleteBtn(index = 0): Locator {
    return this.photoThumbs().nth(index).locator('[data-e2e="adhoc-photo-delete-btn"]');
  }

  /** The delete-X on the `index`-th queued (create-mode) preview thumbnail. */
  queuedPhotoDeleteBtn(index = 0): Locator {
    return this.queuedPhotoThumbs().nth(index).locator('[data-e2e="adhoc-photo-delete-btn"]');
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
   * Clicks the delete-X on a photo thumbnail and confirms the "Slet
   * billede?" modal. Existing-photo removal is only STAGED here - it is
   * applied server-side when the drawer is saved (`saveDrawer()`); queued
   * previews disappear immediately.
   */
  async deletePhoto(index = 0, kind: 'existing' | 'queued' = 'existing'): Promise<void> {
    const deleteBtn = kind === 'queued' ? this.queuedPhotoDeleteBtn(index) : this.photoDeleteBtn(index);
    await deleteBtn.click();
    await this.photoDeleteConfirmBtn().waitFor({ state: 'visible', timeout: 5000 });
    await this.photoDeleteConfirmBtn().click();
    await this.photoDeleteConfirmBtn().waitFor({ state: 'detached', timeout: 5000 });
  }

  /** Clicks the delete-X but cancels the confirm modal - the photo must survive. */
  async cancelPhotoDelete(index = 0, kind: 'existing' | 'queued' = 'existing'): Promise<void> {
    const deleteBtn = kind === 'queued' ? this.queuedPhotoDeleteBtn(index) : this.photoDeleteBtn(index);
    await deleteBtn.click();
    await this.photoDeleteCancelBtn().waitFor({ state: 'visible', timeout: 5000 });
    await this.photoDeleteCancelBtn().click();
    await this.photoDeleteCancelBtn().waitFor({ state: 'detached', timeout: 5000 });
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

  // ----- Drawer comments (#1565) ---------------------------------------------

  /** The drawer's comment section - rendered in view and edit mode only, never in create mode. */
  commentSection(): Locator {
    return this.page.locator('.adhoc-drawer .adhoc-drawer__comments');
  }

  /**
   * The drawer's comment list (`.comment-row`). The add-comment box
   * `#ny-komm-ny` is edit-mode only, and posting a comment is immediate: it
   * does not wait for "Gem ændringer".
   */
  commentRows(): Locator {
    return this.commentSection().locator('.comment-row');
  }

  commentTexts(): Locator {
    return this.commentRows().locator('.comment-row__text');
  }

  commentComposer(): Locator {
    return this.commentSection().locator('#ny-komm-ny');
  }

  /** Types `text` into the edit-mode comment box and posts it, awaiting `POST .../adhoc/{id}/comments`. */
  async addComment(text: string): Promise<void> {
    await fillInDialog(this.page, this.commentComposer().locator('textarea'), text);
    await this.clickAndWaitForApi('add comment', 'POST', '\\d+/comments', this.commentComposer().locator('button'));
  }

  /**
   * Opens `taskTitle`'s drawer from its row menu. Both actions re-fetch the
   * task by id (`GET .../adhoc/{id}`) before the drawer opens, so the
   * drawer always shows server state.
   */
  async openTaskFromRowMenu(taskTitle: string, mode: 'view' | 'edit'): Promise<void> {
    await this.openRowMenu(taskTitle);
    await (mode === 'view' ? this.viewMenuItem() : this.editMenuItem()).click();
    await this.drawerRoot().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  }

  /**
   * Copies `taskTitle` from its row menu and confirms the copy modal. The
   * copy exists server-side as soon as `POST .../adhoc/{id}/copy` returns;
   * the edit drawer then opens on the copy (which still has the source's
   * title).
   */
  async copyTask(taskTitle: string, withComments: boolean): Promise<void> {
    await this.openRowMenu(taskTitle);
    await this.copyMenuItem().click();
    const confirmBtn = withComments ? this.copyWithCommentsBtn() : this.copyWithoutCommentsBtn();
    await confirmBtn.waitFor({ state: 'visible', timeout: UI_TIMEOUT });
    await this.clickAndWaitForApi('copy adhoc task', 'POST', '\\d+/copy', confirmBtn);
    await this.drawerRoot().waitFor({ state: 'visible', timeout: UI_TIMEOUT });
  }

  /** Creates a task on `propertyName` from the "Ny opgave" drawer, ticking each of `tags` (which must already exist). */
  async createTaskWithTags(propertyName: string, title: string, tags: string[]): Promise<void> {
    await this.openNewTask();
    await this.selectDrawerProperty(propertyName);
    await fillInDialog(this.page, this.drawerTitleInput(), title);
    for (const tag of tags) {
      await this.selectDrawerTag(tag);
      await expect(this.drawerSelectedTagChips().filter({ hasText: tag })).toBeVisible({ timeout: UI_TIMEOUT });
    }
    await this.saveDrawer(true);
    await expect(this.row(title)).toBeVisible({ timeout: UI_TIMEOUT });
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

  drawerSaveBtn(): Locator {
    return this.page.locator('#adhocDrawerSaveBtn');
  }

  /** Saves an existing task from the edit drawer, awaiting `PUT .../adhoc/{id}`. */
  async saveEditedDrawer(): Promise<void> {
    await this.clickAndWaitForApi('update adhoc task', 'PUT', '\\d+', this.drawerSaveBtn());
    await this.drawerRoot().waitFor({ state: 'detached', timeout: UI_TIMEOUT });
  }

  /** Saves the drawer; `waitForCreate` awaits the `POST .../adhoc/` create round-trip (create mode only). */
  async saveDrawer(waitForCreate = false): Promise<void> {
    if (waitForCreate) {
      await Promise.all([
        waitForApiResponse(
          this.page,
          'POST /api/backend-configuration-pn/adhoc/ (save adhoc task)',
          (r) => r.url().endsWith('/api/backend-configuration-pn/adhoc/') && r.request().method() === 'POST',
          API_TIMEOUT,
        ),
        this.drawerSaveBtn().click(),
      ]);
    } else {
      await this.drawerSaveBtn().click();
    }
    await this.drawerRoot().waitFor({ state: 'detached', timeout: 15000 });
  }

  // ----- Modals: delete / copy / complete ---------------------------------------

  deleteConfirmBtn(): Locator {
    return this.page.locator('#adhocDeleteConfirmBtn');
  }

  deleteCancelBtn(): Locator {
    return this.page.locator('#adhocDeleteCancelBtn');
  }

  async confirmDelete(): Promise<void> {
    await Promise.all([
      waitForApiResponse(
        this.page,
        'DELETE /api/backend-configuration-pn/adhoc/ (delete adhoc task)',
        (r) => r.url().includes('/api/backend-configuration-pn/adhoc/') && r.request().method() === 'DELETE',
        API_TIMEOUT,
      ),
      this.deleteConfirmBtn().click(),
    ]);
  }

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
    await selectValueInNgSelector(this.page, '#adhocCompletePerformerSelect', workerName);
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

  // ----- Historik ----------------------------------------------------------------

  historyView(): Locator {
    return this.page.locator('#history-view');
  }

  /**
   * One `tr.history-row` per task (#1095 - `AdhocTaskHistoryRowModel` is
   * per-task, so a title matches at most one row per page). `.first()` is
   * kept purely as strict-mode belt-and-braces against titles that are
   * substrings of one another.
   */
  historyRow(taskTitle: string): Locator {
    return this.page.locator('#history-data-table tr.history-row').filter({ hasText: taskTitle }).first();
  }

  async openHistoryRowMenu(taskTitle: string): Promise<void> {
    await this.historyRow(taskTitle).locator('button[id^="adhocHistoryActionMenu-"]').click();
    await this.page.locator('.mat-mdc-menu-panel').waitFor({ state: 'visible', timeout: 5000 });
  }

  historyArchiveMenuItem(): Locator {
    return this.page.locator('[id^="adhocHistoryArchiveBtn-"]');
  }

  historyCopyMenuItem(): Locator {
    return this.page.locator('[id^="adhocHistoryCopyBtn-"]');
  }

  historyDeleteMenuItem(): Locator {
    return this.page.locator('[id^="adhocHistoryDeleteBtn-"]');
  }

  async archiveFromHistory(taskTitle: string): Promise<void> {
    await this.openHistoryRowMenu(taskTitle);
    await Promise.all([
      waitForApiResponse(
        this.page,
        'POST .../archive (archive adhoc task)',
        (r) => r.url().includes('/archive') && r.request().method() === 'POST',
        API_TIMEOUT,
      ),
      this.historyArchiveMenuItem().click(),
    ]);
  }
}
