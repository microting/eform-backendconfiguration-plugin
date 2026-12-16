import {EMPTY, Observable, Subject, Subscription} from 'rxjs';
import {catchError, finalize, switchMap} from 'rxjs/operators';
import {OperationDataResult} from 'src/app/common/models';

/**
 * One read of the notification dashboard, wired once: each `trigger$` emission calls `call`, a newer emission cancels
 * the older request (switchMap: a stale answer never overwrites a newer one), a refused answer keeps what the view had
 * and is logged, and an HTTP error is logged without ending the stream. The toast comes from ApiBaseService (refused)
 * or the host's interceptor (HTTP error, also reported to Sentry); the console line is ours.
 */
export function bindLoad<T>(
  subs: Subscription,
  label: string,
  trigger$: Subject<void>,
  call: () => Observable<OperationDataResult<T>>,
  apply: (model: T) => void,
  busy: (busy: boolean) => void = () => undefined,
): void {
  subs.add(trigger$.pipe(
    switchMap(() => {
      busy(true);
      return call().pipe(
        catchError((e) => {
          console.error(`Notification log: ${label} failed`, e);
          return EMPTY;
        }),
        finalize(() => busy(false)),
      );
    }),
  ).subscribe((res) => {
    if (res.success) {
      apply(res.model);
    } else {
      console.error(`Notification log: ${label} was refused`, res.message);
    }
  }));
}
