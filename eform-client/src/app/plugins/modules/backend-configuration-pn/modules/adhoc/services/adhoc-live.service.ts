import {inject, Injectable, InjectionToken, OnDestroy} from '@angular/core';
import {Store} from '@ngrx/store';
import {BehaviorSubject, Observable, Subject, Subscription} from 'rxjs';
import * as signalR from '@microsoft/signalr';
import {selectBearerToken} from 'src/app/state/auth/auth.selector';
import {
  CALENDAR_HUB_PATH,
  CALENDAR_LIVE_RESTART_MAX_MS,
  CALENDAR_LIVE_RESTART_MS,
  CALENDAR_LIVE_TOO_MANY_CONNECTIONS_MS,
  CalendarHubConnectionFactory,
} from '../../calendar/services/calendar-live.service';

/** The hub's cap on adhoc property groups per connection (`LiveHubLimits.MaxPropertyGroupsPerConnection`). */
export const ADHOC_LIVE_MAX_PROPERTIES = 200;

/** Builds the hub connection; a spec swaps in a fake. */
export const ADHOC_HUB_CONNECTION_FACTORY =
  new InjectionToken<CalendarHubConnectionFactory>('ADHOC_HUB_CONNECTION_FACTORY');

const defaultHubConnectionFactory: CalendarHubConnectionFactory = (accessTokenFactory) =>
  new signalR.HubConnectionBuilder()
    // A WebSocket carries the token as ?access_token=.
    .withUrl(CALENDAR_HUB_PATH, {accessTokenFactory})
    .withAutomaticReconnect()
    // The adhoc page works without the hub; the library must not fill the console when it is not there.
    .configureLogging(signalR.LogLevel.None)
    .build();

/**
 * Ids only; the page refetches, never reads content from a hint.
 * - `changed` / `removed`: `AdhocChanged` for a followed property (`removed`: the tasks left it).
 * - `joined`: the first ok join of the property since it became followed; the page catches up once.
 * - `resync`: a later ok join (after a reconnect); hints may have been lost meanwhile.
 * `joined` and `resync` carry `taskIds: []`.
 */
export interface AdhocLiveHint {
  propertyId: number;
  taskIds: number[];
  kind: 'changed' | 'removed' | 'joined' | 'resync';
}

/** The join result (`{"v":1,"code":"ok"}` or a refusal) and the `Refused` message share this shape. */
interface LiveCodePayload {
  v?: number;
  code?: string;
}

/** `AdhocChanged` (docs/live-updates-hub-contract.md § Adhoc). All ids are decimal strings. */
interface AdhocChangedPayload {
  v?: number;
  property_id?: string;
  task_ids?: unknown;
  kind?: string;
}

/** The server has no such hub (an older server): HttpError with a 4xx status from the negotiate. */
const isHubMissing = (err: unknown): boolean => {
  const status = (err as {statusCode?: number} | null)?.statusCode;
  return typeof status === 'number' && status >= 400 && status < 500;
};

/** The server has the hub but not the method. */
const isMethodMissing = (err: unknown): boolean =>
  /Method does not exist|Unknown hub method/i.test(String((err as Error | null)?.message ?? err));

/** A decimal id string (or number) to a number; anything else to NaN. */
const toId = (value: unknown): number =>
  (typeof value === 'string' && value.trim() !== '') || typeof value === 'number' ? Number(value) : NaN;

/**
 * Live updates for the web adhoc list. One connection per page (provided by the container, so it ends with it).
 * It follows the properties on screen with `JoinAdhocProperty` and turns `AdhocChanged` into `hints$`.
 *
 * Strictly optional: when the hub or the method is missing, the server refuses, or there is no session, it goes
 * quiet (one `console.debug` line at most) and the page polls as before. `isLive` is stricter than the calendar's:
 * every followed property must be joined on the current, connected connection, so a reconnect gap counts as not
 * live and the page falls back to its 30-s poll.
 *
 * It never refreshes the session: the host's refresh signs the user out when it fails, and the hub must never be
 * the cause of a sign-out. It sends whatever token the store holds; the REST interceptor keeps that fresh.
 */
@Injectable()
export class AdhocLiveService implements OnDestroy {
  private readonly hintsSubject = new Subject<AdhocLiveHint>();
  readonly hints$: Observable<AdhocLiveHint> = this.hintsSubject.asObservable();
  private readonly liveSubject = new BehaviorSubject<boolean>(false);
  /** `isLive` after every state change; distinct, starting `false`. */
  readonly liveChanged$: Observable<boolean> = this.liveSubject.asObservable();

  private readonly store = inject(Store);
  private readonly factory = inject(ADHOC_HUB_CONNECTION_FACTORY, {optional: true}) ?? defaultHubConnectionFactory;
  private readonly tokenSubscription: Subscription;
  private token = '';
  private connection: signalR.HubConnection | null = null;
  /** The properties on screen. */
  private wanted = new Set<number>();
  /** Joined on the current connection. Cleared on reconnecting, close and stop. */
  private readonly joined = new Set<number>();
  /** Joined on some connection since the property became wanted: a later join is a resync. */
  private readonly joinedOnce = new Set<number>();
  /** Refused by the server (`property_not_available`, `too_many_properties`): not asked again. */
  private readonly refused = new Set<number>();
  /** The `Refused` code the current connection received before its close. */
  private refusal: string | null = null;
  private restartTimer: ReturnType<typeof setTimeout> | null = null;
  private restartAttempt = 0;
  /** `revoked` and `not_authenticated` reconnect once (with the store's token at that time). Reset by a join. */
  private refusalReconnectUsed = false;
  /** Given up for the life of this page. */
  private quiet = false;
  private destroyed = false;
  private logged = false;

  constructor() {
    // In the constructor, after every field above is set: the store emits the current token synchronously.
    this.tokenSubscription = this.store.select(selectBearerToken).subscribe(token => this.onToken(token));
  }

  /** True only while every followed property is joined on the current, connected connection. */
  get isLive(): boolean {
    return !this.quiet && !this.destroyed
      && this.connection?.state === signalR.HubConnectionState.Connected
      && this.followable()
      && [...this.wanted].every(id => this.joined.has(id));
  }

  /** Follow exactly `propertyIds`: leaves the dropped ones, joins the added ones. An unchanged set is a no-op. */
  follow(propertyIds: readonly number[]): void {
    if (this.destroyed) {
      return;
    }
    const next = new Set(propertyIds);
    if (next.size === this.wanted.size && [...next].every(id => this.wanted.has(id))) {
      return;
    }
    const previous = this.wanted;
    const connection = this.connection;
    if (next.size === 0 || next.size > ADHOC_LIVE_MAX_PROPERTIES) {
      // Nothing to follow, or more than the hub allows: join nothing; the page polls.
      for (const id of this.joined) {
        this.leave(connection, id);
      }
      this.wanted = next;
      this.joinedOnce.clear();
      this.stop();
      return;
    }
    this.wanted = next;
    for (const id of [...this.joined]) {
      if (!next.has(id)) {
        this.joined.delete(id);
        this.leave(connection, id);
      }
    }
    for (const id of [...this.joinedOnce]) {
      if (!next.has(id)) {
        this.joinedOnce.delete(id);
      }
    }
    this.pushLive();
    if (this.quiet) {
      return;
    }
    if (connection?.state === signalR.HubConnectionState.Connected) {
      for (const id of next) {
        if (!previous.has(id) && !this.refused.has(id) && !this.joined.has(id)) {
          void this.joinOne(connection, id);
        }
      }
    } else if (this.restartTimer === null) {
      // Connecting or reconnecting: that connection joins the wanted properties once it is up. A pending restart
      // keeps its back-off and joins them too.
      void this.start();
    }
  }

  ngOnDestroy(): void {
    this.destroyed = true;
    this.tokenSubscription.unsubscribe();
    this.stop();
    this.hintsSubject.complete();
    this.liveSubject.complete();
  }

  private followable(): boolean {
    return this.wanted.size > 0 && this.wanted.size <= ADHOC_LIVE_MAX_PROPERTIES;
  }

  private joinable(): number[] {
    return [...this.wanted].filter(id => !this.refused.has(id));
  }

  private pushLive(): void {
    const live = this.isLive;
    if (live !== this.liveSubject.value) {
      this.liveSubject.next(live);
    }
  }

  private leave(connection: signalR.HubConnection | null, id: number): void {
    void connection?.invoke('LeaveAdhocProperty', String(id)).catch(() => undefined);
  }

  private onToken(token: string | null | undefined): void {
    this.token = typeof token === 'string' ? token : '';
    // Signed out: no session, no connection. A new sign-in reconnects when properties are still wanted.
    if (!this.token) {
      this.stop();
    } else if (!this.connection && this.restartTimer === null) {
      void this.start();
    }
  }

  private async start(): Promise<void> {
    if (this.destroyed || this.quiet || this.connection || !this.token || !this.followable()
        || this.joinable().length === 0) {
      return;
    }
    // Read on every (re)connect, so a token the REST side refreshed meanwhile is the one sent.
    const connection = this.factory(() => Promise.resolve(this.token));
    this.connection = connection;
    this.refusal = null;
    connection.on('AdhocChanged', (payload: AdhocChangedPayload) => this.onAdhocChanged(connection, payload));
    connection.on('Refused', (payload: LiveCodePayload) => {
      if (connection === this.connection) {
        this.refusal = payload?.code ?? 'unknown';
      }
    });
    connection.onreconnecting(() => {
      if (connection === this.connection) {
        this.joined.clear();
        this.pushLive();
      }
    });
    connection.onreconnected(() => {
      // A reconnect is a new connection id: the memberships are gone, and so is whatever happened meanwhile.
      if (connection === this.connection) {
        void this.joinAll(connection);
      }
    });
    connection.onclose(() => this.onClosed(connection));
    try {
      await connection.start();
    } catch (err) {
      if (connection !== this.connection) { // a stop we asked for
        return;
      }
      this.connection = null;
      if (isHubMissing(err)) {
        this.goQuiet('the server has no live hub');
        return;
      }
      this.debugOnce('cannot reach the live hub, retrying with back-off');
      this.scheduleRestart();
      return;
    }
    if (connection !== this.connection) {
      void connection.stop().catch(() => undefined);
      return;
    }
    await this.joinAll(connection);
  }

  private async joinAll(connection: signalR.HubConnection): Promise<void> {
    await Promise.all(this.joinable().map(id => this.joinOne(connection, id)));
  }

  private async joinOne(connection: signalR.HubConnection, propertyId: number): Promise<void> {
    const firstJoin = !this.joinedOnce.has(propertyId);
    let result: LiveCodePayload | null;
    try {
      result = await connection.invoke<LiveCodePayload | null>('JoinAdhocProperty', String(propertyId));
    } catch (err) {
      if (connection !== this.connection) {
        return;
      }
      if (isMethodMissing(err)) {
        this.goQuiet('the server has no JoinAdhocProperty');
        return;
      }
      // An unexpected server fault: no retry loop; the next reconnect joins again.
      this.debugOnce('JoinAdhocProperty failed');
      return;
    }
    if (connection !== this.connection || this.destroyed) {
      return;
    }
    const code = result?.code;
    if (!this.wanted.has(propertyId)) {
      // The property was dropped while this join was under way.
      if (code === 'ok') {
        this.leave(connection, propertyId);
      }
      return;
    }
    if (code === 'ok') {
      this.joined.add(propertyId);
      this.joinedOnce.add(propertyId);
      this.restartAttempt = 0;
      this.refusalReconnectUsed = false;
      this.hintsSubject.next({propertyId, taskIds: [], kind: firstJoin ? 'joined' : 'resync'});
      this.pushLive();
      return;
    }
    if (code === 'property_not_available' || code === 'too_many_properties') {
      this.refused.add(propertyId);
      this.debugOnce(`property refused (${code})`);
      return;
    }
    // account_disabled, not_authenticated or a code this client does not know. For the first two the server ends
    // the connection itself (Refused, then close); onClosed acts on that.
    if (code !== 'account_disabled' && code !== 'not_authenticated') {
      this.goQuiet(`join refused (${code})`);
    }
  }

  private onAdhocChanged(connection: signalR.HubConnection, payload: AdhocChangedPayload): void {
    if (connection !== this.connection) {
      return;
    }
    const propertyId = toId(payload?.property_id);
    if (!this.wanted.has(propertyId)) {
      return;
    }
    const taskIds = Array.isArray(payload.task_ids)
      ? payload.task_ids.map(toId).filter(Number.isFinite)
      : [];
    this.hintsSubject.next({propertyId, taskIds, kind: payload.kind === 'removed' ? 'removed' : 'changed'});
  }

  private onClosed(connection: signalR.HubConnection): void {
    if (connection !== this.connection) { // a stop we asked for
      return;
    }
    this.connection = null;
    this.joined.clear();
    this.pushLive();
    const code = this.refusal;
    this.refusal = null;
    if (code === null) {
      // An ordinary drop (the automatic reconnect gave up, or a close without Refused).
      this.scheduleRestart();
      return;
    }
    if (code === 'too_many_connections') {
      this.debugOnce('too many live connections, retrying later');
      this.scheduleRestart(CALENDAR_LIVE_TOO_MANY_CONNECTIONS_MS);
      return;
    }
    if ((code === 'revoked' || code === 'not_authenticated') && !this.refusalReconnectUsed) {
      this.refusalReconnectUsed = true;
      this.scheduleRestart();
      return;
    }
    this.goQuiet(`refused (${code})`);
  }

  private scheduleRestart(minimumMs = 0): void {
    if (this.destroyed || this.quiet || this.restartTimer !== null || !this.followable()) {
      return;
    }
    const delay = Math.max(minimumMs,
      Math.min(CALENDAR_LIVE_RESTART_MAX_MS, CALENDAR_LIVE_RESTART_MS * 2 ** this.restartAttempt));
    this.restartAttempt++;
    this.restartTimer = setTimeout(() => {
      this.restartTimer = null;
      void this.start();
    }, delay);
  }

  private clearRestart(): void {
    if (this.restartTimer !== null) {
      clearTimeout(this.restartTimer);
    }
    this.restartTimer = null;
  }

  private goQuiet(reason: string): void {
    this.quiet = true;
    this.debugOnce(reason);
    this.stop();
  }

  private stop(): void {
    this.clearRestart();
    this.joined.clear();
    const connection = this.connection;
    this.connection = null; // so its onclose is not taken for a drop
    void connection?.stop().catch(() => undefined);
    this.pushLive();
  }

  private debugOnce(reason: string): void {
    if (this.logged) {
      return;
    }
    this.logged = true;
    console.debug(`Adhoc live updates off: ${reason}`);
  }
}
