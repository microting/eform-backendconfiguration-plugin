import {Injectable, inject} from '@angular/core';
import {HttpBackend, HttpClient, HttpErrorResponse, HttpHeaders, HttpResponse} from '@angular/common/http';
import {Observable, catchError, map, of} from 'rxjs';
import {SharedCalendarModel} from './shared-calendar.models';

/** The anonymous route of PublicSharedCalendarController.cs. */
export const SHARED_CALENDAR_PUBLIC_URL = 'api/backend-configuration-pn/public/shared-calendar';

/** The header that carries the code (PublicSharedCalendarController.CodeHeader). */
const CODE_HEADER = 'X-Calendar-Code';

/** The language of the link, from the answer's Content-Language. */
export type SharedCalendarPublicLanguage = 'da' | 'en-US';

/** A 200 answer, or the status of any other outcome (0 when no answer came). */
export type SharedCalendarPublicResult =
  | {calendar: SharedCalendarModel; language: SharedCalendarPublicLanguage}
  | {status: number};

/**
 * The calendar behind a share code. The code goes only in the X-Calendar-Code header, never in the URL, and the
 * call bypasses the host's Angular interceptors on purpose (HttpBackend, as kanban's public pages): no JWT, no login
 * redirect, no error toast or replay. Browser telemetry outside Angular (Sentry's XHR breadcrumbs) still sees the
 * request, but only its URL and status, which hold no code. Every outcome comes back as a value; it never throws.
 */
@Injectable()
export class SharedCalendarPublicService {
  private http = new HttpClient(inject(HttpBackend));

  get(code: string, from: string, to: string): Observable<SharedCalendarPublicResult> {
    return this.http.get<SharedCalendarModel>(SHARED_CALENDAR_PUBLIC_URL, {
      headers: new HttpHeaders({[CODE_HEADER]: code}),
      params: {from, to},
      observe: 'response',
    }).pipe(
      map(toResult),
      catchError((error: unknown) => of({status: error instanceof HttpErrorResponse ? error.status : 0})),
    );
  }
}

/** The link's language: the server answers "da" or "en-US"; anything else is Danish. */
function languageOf(response: HttpResponse<unknown>): SharedCalendarPublicLanguage {
  return response.headers.get('Content-Language') === 'en-US' ? 'en-US' : 'da';
}

function toResult(response: HttpResponse<SharedCalendarModel>): SharedCalendarPublicResult {
  return response.body ? {calendar: response.body, language: languageOf(response)} : {status: response.status};
}
