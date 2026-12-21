import {MonoTypeOperatorFunction, OperatorFunction, defaultIfEmpty, map, pipe, throwIfEmpty} from 'rxjs';
import {COMPLIANCE_GENERIC_ERROR, complianceErrorMessage} from './compliance-templates.service';

/** The HTTP status of a refused call (an HttpErrorResponse), or undefined for any other failure. */
export function httpStatus(error: unknown): number | undefined {
  const status = (error as {status?: unknown} | null)?.status;
  return typeof status === 'number' ? status : undefined;
}

/** The server's Danish reason for a refused call, or the fallback key (by default "not saved") when it gave none. */
export function complianceErrorText(error: unknown, fallback: string = COMPLIANCE_GENERIC_ERROR): string {
  return complianceErrorMessage(error) ?? fallback;
}

/** The error of a call that completed without an answer: it has no reason, so the caller's generic text is shown. */
const NO_ANSWER = Object.freeze({noAnswer: true});

/**
 * Turns a completion without a value into an error without a reason. The host's HttpErrorInterceptor retries 404,
 * 409 and 5xx and then completes without a value; after this operator `error` handles that like any failure, and
 * `complianceErrorText` (or the caller's fallback) gives the generic text.
 */
export function requireAnswer<T>(): MonoTypeOperatorFunction<T> {
  return throwIfEmpty(() => NO_ANSWER);
}

/**
 * Lets a successful answer through and throws anything else (a refusal, or no answer at all: the host interceptor
 * completes a failed call without a value) so one `error` handler shows `complianceErrorText(e, fallback)`.
 */
export function requireSuccess<T extends {success?: boolean}>(): OperatorFunction<T, T> {
  return pipe(
    defaultIfEmpty(null as T | null),
    map(result => {
      if (!result?.success) {
        throw result;
      }
      return result;
    }),
  );
}
