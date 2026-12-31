import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {HttpBackend, HttpErrorResponse, HttpHeaders, HttpRequest, HttpResponse} from '@angular/common/http';
import {Store} from '@ngrx/store';
import {firstValueFrom, of, throwError} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {CONTROL_REPORT_ALL_CONTENT, ControlReportSpecModel} from '../models/compliance-reports.models';
import {ComplianceReportsService} from './compliance-reports.service';

const SPEC: ControlReportSpecModel = {
  setId: 1, propertyIds: null, controlFolderId: null, excludedTemplateIds: [], periodKind: 1, periodYear: null,
  periodFrom: null, periodTo: null, dateFormat: 1, tableLayout: 1, orientation: 2, content: CONTROL_REPORT_ALL_CONTENT,
};

describe('ComplianceReportsService', () => {
  const root = 'api/backend-configuration-pn/compliance-module';
  let service: ComplianceReportsService;
  let api: Record<string, ReturnType<typeof vi.fn>>;
  let backend: {handle: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    api = {
      get: vi.fn().mockReturnValue(of({success: true})),
      post: vi.fn().mockReturnValue(of({success: true})),
      put: vi.fn().mockReturnValue(of({success: true})),
      delete: vi.fn().mockReturnValue(of({success: true})),
    };
    backend = {handle: vi.fn()};
    TestBed.configureTestingModule({
      providers: [
        // The render's own HttpClient sits on HttpBackend: no interceptor runs.
        {provide: HttpBackend, useValue: backend},
        {provide: ApiBaseService, useValue: api},
        {provide: Store, useValue: {select: () => of('token-1')}},
      ],
    });
    service = TestBed.inject(ComplianceReportsService);
  });

  afterEach(() => vi.restoreAllMocks());

  const lastRequest = (): HttpRequest<unknown> => backend.handle.mock.lastCall![0];

  it('uses the routes of ComplianceReportsController', () => {
    service.getForm().subscribe();
    service.getForm(4).subscribe();
    service.getSaved().subscribe();
    service.save({...SPEC, name: 'R', archiveFolderId: 7, autoUpdate: true}).subscribe();
    service.setAutoUpdate(9, false).subscribe();
    service.delete(9).subscribe();

    expect(api.get.mock.calls).toEqual([
      [`${root}/reports/form`],
      [`${root}/reports/form`, {setId: 4}],
      [`${root}/reports/saved`],
    ]);
    expect(api.post).toHaveBeenCalledWith(`${root}/reports/saved`, {...SPEC, name: 'R', archiveFolderId: 7, autoUpdate: true});
    expect(api.put).toHaveBeenCalledWith(`${root}/reports/saved/9/auto-update`, {on: false});
    expect(api.delete).toHaveBeenCalledWith(`${root}/reports/saved/9`);
  });

  it('posts the preview with the same spec as the render', async () => {
    api.post.mockReturnValue(of({success: true, message: '', model: {documents: []}}));

    await firstValueFrom(service.preview(SPEC));

    expect(api.post).toHaveBeenCalledWith(`${root}/reports/preview`, SPEC);
  });

  it('posts a render with the bearer token and answers the blob under the RFC 5987 name', async () => {
    const blob = new Blob(['%PDF']);
    backend.handle.mockReturnValue(of(new HttpResponse({status: 200, body: blob, headers: new HttpHeaders({
      'Content-Disposition':
        `attachment; filename="Kontrolrapport Milj_tilsyn.pdf"; filename*=UTF-8''${encodeURIComponent('Kontrolrapport Miljøtilsyn.pdf')}`,
    })})));

    const file = await firstValueFrom(service.render(SPEC));

    expect(lastRequest().method).toBe('POST');
    expect(lastRequest().url).toBe(`${root}/reports/render`);
    expect(lastRequest().body).toEqual(SPEC);
    expect(lastRequest().responseType).toBe('blob');
    expect(lastRequest().headers.get('Authorization')).toBe('Bearer token-1');
    expect(file).toEqual({blob, fileName: 'Kontrolrapport Miljøtilsyn.pdf'});
  });

  it.each([
    ['plain text', 'Ejendommen er ikke med i kontrolsættet'],
    ['a JSON string', '"Ejendommen er ikke med i kontrolsættet"'],
  ])('fails a refused render (404) with the server text, sent as %s', async (_kind, body) => {
    backend.handle.mockReturnValue(throwError(() => new HttpErrorResponse({status: 404, error: new Blob([body])})));
    await expect(firstValueFrom(service.render(SPEC)))
      .rejects.toEqual({status: 404, message: 'Ejendommen er ikke med i kontrolsættet'});
    expect(backend.handle).toHaveBeenCalledTimes(1);
  });

  it('fails a 5xx render without a message: the page shows its own text', async () => {
    backend.handle.mockReturnValue(throwError(() => new HttpErrorResponse({status: 500, error: new Blob(['<html>'])})));
    await expect(firstValueFrom(service.render(SPEC))).rejects.toEqual({status: 500, message: null});
  });
});
