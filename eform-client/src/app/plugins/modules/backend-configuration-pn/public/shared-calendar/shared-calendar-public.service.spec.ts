import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {HttpInterceptorFn, provideHttpClient, withInterceptors} from '@angular/common/http';
import {HttpTestingController, provideHttpClientTesting} from '@angular/common/http/testing';
import {SharedCalendarModel} from './shared-calendar.models';
import {
  SHARED_CALENDAR_PUBLIC_URL,
  SharedCalendarPublicResult,
  SharedCalendarPublicService,
} from './shared-calendar-public.service';

const CODE = 'AbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_abcde';

const ANSWER: SharedCalendarModel = {
  property: 'Ejendom A',
  sets: [{key: 1, name: 'Miljøtilsyn'}],
  generatedAt: '2026-12-19T08:14:00Z',
  from: '2026-11-30',
  to: '2027-01-10',
  entries: [],
};

describe('SharedCalendarPublicService', () => {
  let http: HttpTestingController;
  let service: SharedCalendarPublicService;
  let interceptor: ReturnType<typeof vi.fn<(url: string) => void>>;

  beforeEach(() => {
    interceptor = vi.fn<(url: string) => void>();
    const spy: HttpInterceptorFn = (req, next) => {
      interceptor(req.url);
      return next(req);
    };
    TestBed.configureTestingModule({
      providers: [
        SharedCalendarPublicService,
        provideHttpClient(withInterceptors([spy])),
        provideHttpClientTesting(),
      ],
    });
    http = TestBed.inject(HttpTestingController);
    service = TestBed.inject(SharedCalendarPublicService);
  });

  afterEach(() => http.verify());

  it('sends through HttpBackend with the code only in X-Calendar-Code and from/to as the only query parameters', () => {
    expect(CODE).toHaveLength(43);
    const results: SharedCalendarPublicResult[] = [];
    service.get(CODE, '2026-11-30', '2027-01-10').subscribe(r => results.push(r));

    const req = http.expectOne(r => r.url === SHARED_CALENDAR_PUBLIC_URL);
    expect(req.request.method).toBe('GET');
    expect(req.request.headers.get('X-Calendar-Code')).toBe(CODE);
    expect(req.request.headers.has('Authorization')).toBe(false);
    expect(req.request.params.keys().sort()).toEqual(['from', 'to']);
    expect(req.request.params.get('from')).toBe('2026-11-30');
    expect(req.request.params.get('to')).toBe('2027-01-10');
    expect(req.request.urlWithParams).not.toContain(CODE);
    req.flush(ANSWER, {headers: {'Content-Language': 'en-US'}});

    // HttpBackend: no host interceptor (JWT, error toast, login redirect) saw the request.
    expect(interceptor).not.toHaveBeenCalled();
    expect(results).toEqual([{calendar: ANSWER, language: 'en-US'}]);

    service.get(CODE, '2026-11-30', '2027-01-10').subscribe(r => results.push(r));
    http.expectOne(r => r.url === SHARED_CALENDAR_PUBLIC_URL).flush(ANSWER, {headers: {'Content-Language': 'da'}});
    expect(results[1]).toEqual({calendar: ANSWER, language: 'da'});
  });

  it('returns the status on 404, 429 and 500 without throwing', () => {
    for (const status of [404, 429, 500]) {
      const results: SharedCalendarPublicResult[] = [];
      const errors: unknown[] = [];
      service.get(CODE, '2026-11-30', '2027-01-10').subscribe({next: r => results.push(r), error: e => errors.push(e)});
      http.expectOne(r => r.url === SHARED_CALENDAR_PUBLIC_URL).flush('', {status, statusText: 'x'});
      expect(errors).toEqual([]);
      expect(results).toEqual([{status}]);
    }

    const results: SharedCalendarPublicResult[] = [];
    service.get(CODE, '2026-11-30', '2027-01-10').subscribe(r => results.push(r));
    http.expectOne(r => r.url === SHARED_CALENDAR_PUBLIC_URL).error(new ProgressEvent('error'));
    expect(results).toEqual([{status: 0}]);
  });
});
