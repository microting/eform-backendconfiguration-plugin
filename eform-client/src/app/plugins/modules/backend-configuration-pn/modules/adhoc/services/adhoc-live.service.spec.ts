import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import type {Mock, MockInstance} from 'vitest';
import {Injector} from '@angular/core';
import {Store} from '@ngrx/store';
import {BehaviorSubject, Observable, of} from 'rxjs';
import * as signalR from '@microsoft/signalr';
import {AuthStateService} from 'src/app/common/store';
import {
  CALENDAR_LIVE_RESTART_MS,
  CalendarHubConnectionFactory,
} from '../../calendar/services/calendar-live.service';
import {
  ADHOC_HUB_CONNECTION_FACTORY,
  ADHOC_LIVE_MAX_PROPERTIES,
  AdhocLiveHint,
  AdhocLiveService,
} from './adhoc-live.service';

type Handler = (...args: unknown[]) => void;

/** The part of signalR.HubConnection the service uses, scripted by the spec. */
class FakeHubConnection {
  state = signalR.HubConnectionState.Disconnected;
  readonly invocations: {method: string; args: unknown[]}[] = [];
  stopCalls = 0;
  tokenSent: string | null = null;
  startError: unknown = null;
  /** Result per joined property id; a function may reject. */
  joinResult: (propertyId: string) => Promise<unknown> = () => Promise.resolve({v: 1, code: 'ok'});
  private readonly handlers = new Map<string, Handler>();
  private reconnecting?: Handler;
  private reconnected?: Handler;
  private closed?: Handler;

  constructor(readonly accessTokenFactory: () => Promise<string>) {}

  async start(): Promise<void> {
    this.tokenSent = await this.accessTokenFactory();
    if (this.startError) {
      throw this.startError;
    }
    this.state = signalR.HubConnectionState.Connected;
  }

  async stop(): Promise<void> {
    this.stopCalls++;
    this.state = signalR.HubConnectionState.Disconnected;
  }

  invoke(method: string, ...args: unknown[]): Promise<unknown> {
    this.invocations.push({method, args});
    return method === 'JoinAdhocProperty' ? this.joinResult(String(args[0])) : Promise.resolve(undefined);
  }

  on(name: string, handler: Handler): void {
    this.handlers.set(name, handler);
  }

  onreconnecting(cb: Handler): void {
    this.reconnecting = cb;
  }

  onreconnected(cb: Handler): void {
    this.reconnected = cb;
  }

  onclose(cb: Handler): void {
    this.closed = cb;
  }

  // --- driven by the spec -------------------------------------------------
  serverSends(name: string, payload: unknown): void {
    this.handlers.get(name)?.(payload);
  }

  dropAndReconnect(): void {
    this.state = signalR.HubConnectionState.Reconnecting;
    this.reconnecting?.();
    this.state = signalR.HubConnectionState.Connected;
    this.reconnected?.();
  }

  serverCloses(): void {
    this.state = signalR.HubConnectionState.Disconnected;
    this.closed?.();
  }

  joins(): string[] {
    return this.invocations.filter(i => i.method === 'JoinAdhocProperty').map(i => String(i.args[0]));
  }

  leaves(): string[] {
    return this.invocations.filter(i => i.method === 'LeaveAdhocProperty').map(i => String(i.args[0]));
  }
}

/** Lets the service's promise chains (start, invoke) run. */
async function flush(): Promise<void> {
  for (let i = 0; i < 10; i++) {
    await Promise.resolve();
  }
}

describe('AdhocLiveService', () => {
  let token$: BehaviorSubject<string>;
  let connections: FakeHubConnection[];
  let configure: (c: FakeHubConnection) => void;
  let authState: {refreshToken: Mock<() => Observable<null>>};
  let service: AdhocLiveService;
  let hints: AdhocLiveHint[];
  let live: boolean[];
  let debug: MockInstance<typeof console.debug>;

  const last = () => connections[connections.length - 1];
  /** `kind:propertyId` of every hint so far, in order. */
  const kinds = () => hints.map(h => `${h.kind}:${h.propertyId}`);

  function create(): AdhocLiveService {
    const factory: CalendarHubConnectionFactory = accessTokenFactory => {
      const connection = new FakeHubConnection(accessTokenFactory);
      configure(connection);
      connections.push(connection);
      return connection as unknown as signalR.HubConnection;
    };
    const injector = Injector.create({providers: [
      {provide: Store, useValue: {select: () => token$}},
      {provide: AuthStateService, useValue: authState},
      {provide: ADHOC_HUB_CONNECTION_FACTORY, useValue: factory},
      {provide: AdhocLiveService, useClass: AdhocLiveService, deps: []},
    ]});
    const created = injector.get(AdhocLiveService);
    created.hints$.subscribe(hint => hints.push(hint));
    created.liveChanged$.subscribe(value => live.push(value));
    return created;
  }

  beforeEach(() => {
    vi.useFakeTimers();
    token$ = new BehaviorSubject<string>('token-1');
    connections = [];
    configure = () => undefined;
    hints = [];
    live = [];
    authState = {refreshToken: vi.fn<() => Observable<null>>(() => of(null))};
    debug = vi.spyOn(console, 'debug').mockImplementation(() => undefined);
    vi.spyOn(console, 'warn').mockImplementation(() => undefined);
    vi.spyOn(console, 'error').mockImplementation(() => undefined);
    service = create();
  });

  afterEach(() => {
    // The hub must never be the cause of a sign-out: it never asks the host to refresh the session.
    expect(authState.refreshToken).not.toHaveBeenCalled();
    service.ngOnDestroy();
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  it('does_not_connect_while_following_nothing', async () => {
    await flush();
    service.follow([]);
    await flush();
    expect(connections.length).toBe(0);
    expect(service.isLive).toBe(false);
    expect(live).toEqual([false]);
  });

  it('joins_every_followed_property_and_is_live_once_all_answered_ok', async () => {
    service.follow([5, 7]);
    await flush();
    expect(connections.length).toBe(1);
    expect(last().joins()).toEqual(['5', '7']);
    expect(service.isLive).toBe(true);
    expect(kinds()).toEqual(['joined:5', 'joined:7']);
    expect(hints.every(h => h.taskIds.length === 0)).toBe(true);
    expect(live).toEqual([false, true]);
  });

  it('is_not_live_while_one_join_is_still_unanswered', async () => {
    let answer7!: (value: unknown) => void;
    configure = c => (c.joinResult = id => id === '7'
      ? new Promise(resolve => (answer7 = resolve))
      : Promise.resolve({v: 1, code: 'ok'}));
    service.follow([5, 7]);
    await flush();
    expect(service.isLive).toBe(false);
    answer7({v: 1, code: 'ok'});
    await flush();
    expect(service.isLive).toBe(true);
  });

  it('dedupes_ids_and_ignores_an_unchanged_set', async () => {
    service.follow([5, 5, 7]);
    await flush();
    service.follow([7, 5]);
    await flush();
    expect(last().joins()).toEqual(['5', '7']);
  });

  it('follow_change_leaves_dropped_and_joins_added_on_the_same_connection', async () => {
    service.follow([5, 7]);
    await flush();
    service.follow([7, 9]);
    await flush();
    expect(connections.length).toBe(1);
    expect(last().leaves()).toEqual(['5']);
    expect(last().joins()).toEqual(['5', '7', '9']);
    expect(service.isLive).toBe(true);
  });

  it('leaves_a_property_whose_join_answered_after_it_was_dropped', async () => {
    const answers = new Map<string, (value: unknown) => void>();
    configure = c => (c.joinResult = id => new Promise(resolve => answers.set(id, resolve)));
    service.follow([5]);
    await flush();
    service.follow([7]); // while the join of 5 is under way
    await flush();
    answers.get('5')!({v: 1, code: 'ok'});
    answers.get('7')!({v: 1, code: 'ok'});
    await flush();
    expect(last().leaves()).toEqual(['5']);
    expect(kinds()).toEqual(['joined:7']);
    expect(service.isLive).toBe(true);
  });

  it('follow_empty_stops_the_connection', async () => {
    service.follow([5]);
    await flush();
    service.follow([]);
    await flush();
    expect(last().leaves()).toEqual(['5']);
    expect(last().stopCalls).toBe(1);
    expect(service.isLive).toBe(false);
    expect(live).toEqual([false, true, false]);
  });

  it('more_than_200_properties_joins_nothing_and_is_not_live', async () => {
    const many = Array.from({length: ADHOC_LIVE_MAX_PROPERTIES + 1}, (_, i) => i + 1);
    service.follow(many);
    await flush();
    expect(connections.length).toBe(0);
    expect(service.isLive).toBe(false);
    service.follow([5]);
    await flush();
    expect(connections.length).toBe(1);
    expect(last().joins()).toEqual(['5']);
    expect(service.isLive).toBe(true);
  });

  it('AdhocChanged_emits_ids_and_kind_for_followed_properties', async () => {
    service.follow([7]);
    await flush();
    hints = [];
    last().serverSends('AdhocChanged', {v: 1, property_id: '7', task_ids: ['101', 'x', '102'], kind: 'removed'});
    last().serverSends('AdhocChanged', {v: 1, property_id: '7', task_ids: ['103'], kind: 'other'});
    last().serverSends('AdhocChanged', {v: 1, property_id: '8', task_ids: ['104'], kind: 'changed'});
    expect(hints).toEqual([
      {propertyId: 7, taskIds: [101, 102], kind: 'removed'},
      {propertyId: 7, taskIds: [103], kind: 'changed'},
    ]);
  });

  it('a_refused_property_is_not_live_and_not_asked_again', async () => {
    configure = c => (c.joinResult = id => Promise.resolve({v: 1, code: id === '7' ? 'property_not_available' : 'ok'}));
    service.follow([5, 7]);
    await flush();
    expect(service.isLive).toBe(false);
    expect(last().stopCalls).toBe(0);
    service.follow([5]);
    await flush();
    expect(service.isLive).toBe(true);
    service.follow([5, 7]);
    await flush();
    expect(last().joins().filter(id => id === '7')).toEqual(['7']);
    expect(service.isLive).toBe(false);
  });

  it('too_many_properties_refusal_is_not_live', async () => {
    configure = c => (c.joinResult = id => Promise.resolve({v: 1, code: id === '7' ? 'too_many_properties' : 'ok'}));
    service.follow([5, 7]);
    await flush();
    expect(service.isLive).toBe(false);
    expect(last().stopCalls).toBe(0);
    await vi.advanceTimersByTimeAsync(10 * CALENDAR_LIVE_RESTART_MS);
    expect(last().joins()).toEqual(['5', '7']);
  });

  it('a_reconnect_is_not_live_until_rejoined_with_resync', async () => {
    service.follow([5]);
    await flush();
    last().dropAndReconnect();
    await flush();
    expect(live.slice(-2)).toEqual([false, true]);
    expect(live).toEqual([false, true, false, true]);
    expect(kinds()).toContain('resync:5');
    expect(last().joins()).toEqual(['5', '5']);
    expect(service.isLive).toBe(true);
  });

  it('hub_missing_goes_quiet', async () => {
    configure = c => (c.startError = Object.assign(new Error('Not Found'), {statusCode: 404}));
    service.follow([5]);
    await flush();
    await vi.advanceTimersByTimeAsync(CALENDAR_LIVE_RESTART_MS);
    expect(connections.length).toBe(1);
    expect(debug).toHaveBeenCalledTimes(1);
    expect(String(debug.mock.calls[0][0])).toContain('Adhoc live updates off:');
    service.follow([7]);
    await flush();
    expect(connections.length).toBe(1);
    expect(service.isLive).toBe(false);
  });

  it('method_missing_goes_quiet', async () => {
    configure = c => (c.joinResult = () => Promise.reject(new Error('Method does not exist')));
    service.follow([5]);
    await flush();
    expect(last().stopCalls).toBe(1);
    expect(service.isLive).toBe(false);
    await vi.advanceTimersByTimeAsync(10 * CALENDAR_LIVE_RESTART_MS);
    expect(connections.length).toBe(1);
  });

  it('start_failure_retries_after_5_seconds', async () => {
    configure = c => (c.startError = new Error('Failed to fetch'));
    service.follow([5]);
    await flush();
    expect(connections.length).toBe(1);
    await vi.advanceTimersByTimeAsync(CALENDAR_LIVE_RESTART_MS - 1);
    expect(connections.length).toBe(1);
    await vi.advanceTimersByTimeAsync(1);
    expect(connections.length).toBe(2);
    expect(service.isLive).toBe(false);
  });

  it('signed_out_stops_and_signed_in_reconnects', async () => {
    service.follow([5]);
    await flush();
    token$.next('');
    expect(last().stopCalls).toBe(1);
    expect(service.isLive).toBe(false);
    token$.next('token-2');
    await flush();
    expect(connections.length).toBe(2);
    expect(last().tokenSent).toBe('token-2');
    expect(service.isLive).toBe(true);
  });

  it('ngOnDestroy_stops_and_completes_hints', async () => {
    service.follow([5]);
    await flush();
    const completed = vi.fn();
    service.hints$.subscribe({complete: completed});
    service.ngOnDestroy();
    expect(last().stopCalls).toBe(1);
    expect(completed).toHaveBeenCalled();
    expect(service.isLive).toBe(false);
    expect(vi.getTimerCount()).toBe(0);
    service.follow([7]);
    await vi.advanceTimersByTimeAsync(10 * CALENDAR_LIVE_RESTART_MS);
    expect(connections.length).toBe(1);
  });

  it('leaves_no_timer_after_destroy_while_a_restart_is_pending', async () => {
    configure = c => (c.startError = new Error('Failed to fetch'));
    service.follow([5]);
    await flush();
    expect(vi.getTimerCount()).toBe(1);
    service.ngOnDestroy();
    expect(vi.getTimerCount()).toBe(0);
  });
});
