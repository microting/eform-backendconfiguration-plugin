export const ADHOC_LIVE_DEBOUNCE_MS = 500;
export const ADHOC_SAFETY_POLL_MS = 300_000;
export const ADHOC_FALLBACK_POLL_MS = 30_000;

export interface AdhocPanelChange {
  taskIds: ReadonlySet<number>;
  removedIds: ReadonlySet<number>;
}

export interface AdhocLiveRefreshOptions {
  reloadList(): void;
  refreshPanel(change: AdhocPanelChange): void;
  isBusy(): boolean;
  isLive(): boolean;
  /** Defaults to `document.hidden`. */
  isHidden?(): boolean;
}

/**
 * Decides when the adhoc page reloads: one debounce window for hints, a hold
 * while the page is busy or hidden, and a single poll timer (5 min while live,
 * 30 s otherwise) that is never armed while the tab is hidden.
 */
export class AdhocLiveRefresh {
  private debounceTimer: ReturnType<typeof setTimeout> | null = null;
  private pollTimer: ReturnType<typeof setTimeout> | null = null;
  private owesList = false;
  private readonly panelIds = new Set<number>();
  private readonly removedIds = new Set<number>();
  private disposed = false;

  constructor(private readonly options: AdhocLiveRefreshOptions) {
    this.armPoll();
  }

  hint(taskIds: readonly number[], kind: 'changed' | 'removed'): void {
    if (this.disposed) {
      return;
    }
    this.owesList = true;
    for (const id of taskIds) {
      this.panelIds.add(id);
      if (kind === 'removed') {
        this.removedIds.add(id);
      }
    }
    this.armDebounce();
  }

  requestReload(): void {
    if (this.disposed) {
      return;
    }
    this.owesList = true;
    this.armDebounce();
  }

  settle(): void {
    if (this.disposed) {
      return;
    }
    if (this.owesList || this.panelIds.size > 0) {
      this.armDebounce();
    }
  }

  loadStarted(): void {
    if (this.disposed) {
      return;
    }
    this.owesList = false;
    this.armPoll();
  }

  liveChanged(): void {
    if (this.disposed) {
      return;
    }
    this.armPoll();
  }

  visibilityChanged(): void {
    if (this.disposed) {
      return;
    }
    if (this.hidden()) {
      this.clearPoll();
    } else {
      this.requestReload();
    }
  }

  dispose(): void {
    this.disposed = true;
    this.clearPoll();
    if (this.debounceTimer !== null) {
      clearTimeout(this.debounceTimer);
      this.debounceTimer = null;
    }
    this.owesList = false;
    this.panelIds.clear();
    this.removedIds.clear();
  }

  private hidden(): boolean {
    return this.options.isHidden ? this.options.isHidden() : document.hidden;
  }

  private armDebounce(): void {
    if (this.debounceTimer !== null) {
      return;
    }
    this.debounceTimer = setTimeout(() => this.fire(), ADHOC_LIVE_DEBOUNCE_MS);
  }

  private fire(): void {
    this.debounceTimer = null;
    if (this.disposed || this.hidden() || this.options.isBusy()) {
      return; // stays owed until settle() or visibilityChanged()
    }
    const owesList = this.owesList;
    const change: AdhocPanelChange | null = this.panelIds.size > 0
      ? {taskIds: new Set(this.panelIds), removedIds: new Set(this.removedIds)}
      : null;
    this.owesList = false;
    this.panelIds.clear();
    this.removedIds.clear();
    if (owesList) {
      this.options.reloadList();
    }
    if (change) {
      this.options.refreshPanel(change);
    }
    this.armPoll();
  }

  private armPoll(): void {
    this.clearPoll();
    if (this.disposed || this.hidden()) {
      return;
    }
    const interval = this.options.isLive() ? ADHOC_SAFETY_POLL_MS : ADHOC_FALLBACK_POLL_MS;
    this.pollTimer = setTimeout(() => {
      this.pollTimer = null;
      this.requestReload();
    }, interval);
  }

  private clearPoll(): void {
    if (this.pollTimer !== null) {
      clearTimeout(this.pollTimer);
      this.pollTimer = null;
    }
  }
}
