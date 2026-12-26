/**
 * A draft kept in the browser tab (N3, E7): `sessionStorage`, so it survives a reload of the tab and is gone in a new
 * tab or session. Shared by the Opsætning matrices (Ejendomme now, Medarbejdere with R12). Every access is wrapped:
 * the storage can be missing, full or blocked, and then the draft simply is not kept.
 */
export function readBrowserDraft(key: string): unknown {
  try {
    const raw = window.sessionStorage.getItem(key);
    return raw == null ? null : JSON.parse(raw);
  } catch {
    clearBrowserDraft(key);
    return null;
  }
}

export function writeBrowserDraft(key: string, value: unknown): void {
  try {
    window.sessionStorage.setItem(key, JSON.stringify(value));
  } catch {
    // Not kept; the draft on the screen still works.
  }
}

export function clearBrowserDraft(key: string): void {
  try {
    window.sessionStorage.removeItem(key);
  } catch {
    // Nothing to clear.
  }
}
