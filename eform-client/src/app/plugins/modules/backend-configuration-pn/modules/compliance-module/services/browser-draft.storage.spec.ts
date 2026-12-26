import {afterEach, describe, expect, it, vi} from 'vitest';
import {clearBrowserDraft, readBrowserDraft, writeBrowserDraft} from './browser-draft.storage';

describe('browser-draft.storage', () => {
  afterEach(() => {
    vi.restoreAllMocks();
    window.sessionStorage.clear();
  });

  it('writes, reads and clears a draft in sessionStorage', () => {
    writeBrowserDraft('k', {a: 1});
    expect(window.sessionStorage.getItem('k')).toBe('{"a":1}');
    expect(readBrowserDraft('k')).toEqual({a: 1});
    clearBrowserDraft('k');
    expect(readBrowserDraft('k')).toBeNull();
  });

  it('drops a draft that does not parse', () => {
    window.sessionStorage.setItem('k', '{nope');
    expect(readBrowserDraft('k')).toBeNull();
    expect(window.sessionStorage.getItem('k')).toBeNull();
  });

  it('never throws when the storage is blocked', () => {
    vi.spyOn(window, 'sessionStorage', 'get').mockImplementation(() => {
      throw new Error('blocked');
    });
    expect(() => writeBrowserDraft('k', {})).not.toThrow();
    expect(readBrowserDraft('k')).toBeNull();
    expect(() => clearBrowserDraft('k')).not.toThrow();
  });
});
