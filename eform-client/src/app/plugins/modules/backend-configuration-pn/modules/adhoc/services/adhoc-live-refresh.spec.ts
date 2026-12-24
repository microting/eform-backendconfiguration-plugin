import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import type {Mock} from 'vitest';
import {AdhocLiveRefresh, AdhocPanelChange} from './adhoc-live-refresh';

describe('AdhocLiveRefresh', () => {
  let busy: boolean;
  let live: boolean;
  let hidden: boolean;
  let reloadList: Mock<() => void>;
  let refreshPanel: Mock<(change: AdhocPanelChange) => void>;
  let refresh: AdhocLiveRefresh;

  beforeEach(() => {
    vi.useFakeTimers();
    busy = false;
    live = true;
    hidden = false;
    reloadList = vi.fn<() => void>();
    refreshPanel = vi.fn<(change: AdhocPanelChange) => void>();
    refresh = new AdhocLiveRefresh({
      reloadList,
      refreshPanel,
      isBusy: () => busy,
      isLive: () => live,
      isHidden: () => hidden,
    });
  });

  afterEach(() => {
    refresh.dispose();
    vi.useRealTimers();
  });

  it('hints_within_500ms_cost_one_reload', () => {
    refresh.hint([1], 'changed');
    vi.advanceTimersByTime(200);
    refresh.hint([2], 'changed');
    vi.advanceTimersByTime(200);
    refresh.hint([3], 'changed');
    vi.advanceTimersByTime(99);
    expect(reloadList).toHaveBeenCalledTimes(0);
    vi.advanceTimersByTime(1);
    expect(reloadList).toHaveBeenCalledTimes(1);
  });

  it('panel_ids_accumulate_with_removed', () => {
    refresh.hint([1], 'changed');
    refresh.hint([2], 'removed');
    vi.advanceTimersByTime(500);
    expect(refreshPanel).toHaveBeenCalledTimes(1);
    const change = refreshPanel.mock.calls[0][0];
    expect([...change.taskIds].sort()).toEqual([1, 2]);
    expect([...change.removedIds]).toEqual([2]);
  });

  it('busy_holds_until_settle', () => {
    busy = true;
    refresh.hint([1], 'changed');
    vi.advanceTimersByTime(500);
    expect(reloadList).toHaveBeenCalledTimes(0);
    expect(refreshPanel).toHaveBeenCalledTimes(0);
    busy = false;
    refresh.settle();
    vi.advanceTimersByTime(500);
    expect(reloadList).toHaveBeenCalledTimes(1);
    expect(refreshPanel).toHaveBeenCalledTimes(1);
  });

  it('loadStarted_drops_the_list_reload_but_keeps_panel_ids', () => {
    refresh.hint([3], 'changed');
    refresh.loadStarted();
    vi.advanceTimersByTime(500);
    expect(reloadList).toHaveBeenCalledTimes(0);
    expect(refreshPanel).toHaveBeenCalledTimes(1);
  });

  it('safety_poll_every_5_minutes_while_live', () => {
    vi.advanceTimersByTime(299_999);
    expect(reloadList).toHaveBeenCalledTimes(0);
    vi.advanceTimersByTime(501);
    expect(reloadList).toHaveBeenCalledTimes(1);
  });

  it('fallback_poll_every_30_seconds_when_not_live', () => {
    live = false;
    refresh.liveChanged();
    vi.advanceTimersByTime(30_500);
    expect(reloadList).toHaveBeenCalledTimes(1);
    vi.advanceTimersByTime(30_500);
    expect(reloadList).toHaveBeenCalledTimes(2);
  });

  it('liveChanged_rearms_with_the_new_interval', () => {
    live = false;
    refresh.liveChanged();
    vi.advanceTimersByTime(30_500);
    expect(reloadList).toHaveBeenCalledTimes(1);
  });

  it('nothing_runs_while_hidden', () => {
    hidden = true;
    refresh.visibilityChanged();
    vi.advanceTimersByTime(600_000);
    refresh.hint([1], 'changed');
    vi.advanceTimersByTime(1_000);
    expect(reloadList).toHaveBeenCalledTimes(0);
    expect(refreshPanel).toHaveBeenCalledTimes(0);
    hidden = false;
    refresh.visibilityChanged();
    vi.advanceTimersByTime(500);
    expect(reloadList).toHaveBeenCalledTimes(1);
    expect(refreshPanel).toHaveBeenCalledTimes(1);
  });

  it('dispose_stops_every_timer', () => {
    refresh.hint([1], 'changed');
    refresh.dispose();
    expect(vi.getTimerCount()).toBe(0);
    refresh.hint([2], 'changed');
    refresh.requestReload();
    refresh.settle();
    refresh.loadStarted();
    refresh.liveChanged();
    refresh.visibilityChanged();
    expect(vi.getTimerCount()).toBe(0);
    vi.advanceTimersByTime(600_000);
    expect(reloadList).toHaveBeenCalledTimes(0);
  });
});
