import {Injectable, inject} from '@angular/core';
import {HttpBackend, HttpClient, HttpErrorResponse, HttpResponse} from '@angular/common/http';
import {Store} from '@ngrx/store';
import {Observable, catchError, from, map, of, switchMap, take, throwError} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {selectBearerToken} from 'src/app/state/auth/auth.selector';
import {parseContentDispositionFileName} from '../../../services/backend-configuration-pn-compliance-report.service';
import {
  ControlReportFile,
  ControlReportFormModel,
  ControlReportPreviewModel,
  ControlReportSpecModel,
  SaveControlReportModel,
  SavedControlReportAutoUpdateModel,
  SavedControlReportModel,
} from '../models/compliance-reports.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of ComplianceReportsController.cs (not compliance-report, which is the standalone Compliance page). */
export const ComplianceReportsMethods = {
  Form: `${COMPLIANCE_API_ROOT}/reports/form`,
  Render: `${COMPLIANCE_API_ROOT}/reports/render`,
  Preview: `${COMPLIANCE_API_ROOT}/reports/preview`,
  Saved: `${COMPLIANCE_API_ROOT}/reports/saved`,
};

/** Shown when the form or the saved list does not arrive, without a reason of its own. */
export const REPORTS_LOAD_ERROR = 'Compliance module: Reports could not be loaded';
/** Shown when a render fails without a reason of its own. */
export const REPORT_RENDER_ERROR = 'Compliance module: The report could not be made';

/** The name a render is saved under when no Content-Disposition arrived (a proxy that strips it). */
export const CONTROL_REPORT_FALLBACK_FILE_NAME = 'Kontrolrapport.pdf';

/**
 * The "Rapporter" tab (admin only; 404 while the module is off). A refusal answers 400, 404 or 409 with a Danish
 * message; callers show it with complianceErrorText.
 */
@Injectable({providedIn: 'root'})
export class ComplianceReportsService {
  private apiBaseService = inject(ApiBaseService);
  /**
   * The render bypasses the interceptors, as the Compliance page's export does (BackendConfigurationPnComplianceReport
   * Service.export): ApiBaseService hides the Content-Disposition header with the server's file name, and the host's
   * error interceptor retries a refused blob request and then completes without a value, so its reason is lost.
   */
  private rawHttp = new HttpClient(inject(HttpBackend));
  private store = inject(Store);

  /** The live sets; with `setId` also that set's properties, folders and templates. */
  getForm(setId?: number | null): Observable<OperationDataResult<ControlReportFormModel>> {
    return setId == null
      ? this.apiBaseService.get(ComplianceReportsMethods.Form)
      : this.apiBaseService.get(ComplianceReportsMethods.Form, {setId});
  }

  /**
   * The PDF (one property) or the zip (several) and its server-built name. A refusal fails with `{status, message}`:
   * the server's text (plain text in the blob body), or a null message when it gave none.
   */
  render(spec: ControlReportSpecModel): Observable<ControlReportFile> {
    return this.store.select(selectBearerToken).pipe(
      take(1),
      switchMap(token => this.rawHttp.post(ComplianceReportsMethods.Render, spec, {
        observe: 'response',
        responseType: 'blob',
        headers: token ? {Authorization: `Bearer ${token}`} : {},
      })),
      map((res: HttpResponse<Blob>) => ({
        blob: res.body ?? new Blob(),
        fileName: parseContentDispositionFileName(res.headers.get('Content-Disposition'),
          CONTROL_REPORT_FALLBACK_FILE_NAME),
      })),
      catchError((err: unknown) => refusal(err).pipe(switchMap(error => throwError(() => error)))),
    );
  }

  /** The data the PDFs are built from (same body as render), for the live preview; nothing is converted. */
  preview(spec: ControlReportSpecModel): Observable<OperationDataResult<ControlReportPreviewModel>> {
    return this.apiBaseService.post(ComplianceReportsMethods.Preview, spec);
  }

  /** "Gemt i Arkivet": newest first. */
  getSaved(): Observable<OperationDataResult<SavedControlReportModel[]>> {
    return this.apiBaseService.get(ComplianceReportsMethods.Saved);
  }

  /** Saves the report and archives one PDF per property; answers the saved report as the list shows it. */
  save(model: SaveControlReportModel): Observable<OperationDataResult<SavedControlReportModel>> {
    return this.apiBaseService.post(ComplianceReportsMethods.Saved, model);
  }

  /** "Stop opdatering" / "Opdater hver måned". */
  setAutoUpdate(id: number, on: boolean): Observable<OperationResult> {
    const body: SavedControlReportAutoUpdateModel = {on};
    return this.apiBaseService.put(`${ComplianceReportsMethods.Saved}/${id}/auto-update`, body);
  }

  /** Stops the updates; the archived files stay. */
  delete(id: number): Observable<OperationResult> {
    return this.apiBaseService.delete(`${ComplianceReportsMethods.Saved}/${id}`);
  }
}

/** The statuses whose body is the server's reason (ComplianceReportsController.Render answers it as plain text). */
const REASON_STATUSES = [400, 404, 409];

/** A failed render as `{status, message}`; any other failure (5xx, no network) has no message. */
function refusal(err: unknown): Observable<{status: number; message: string | null}> {
  const status = err instanceof HttpErrorResponse ? err.status : 0;
  const body = err instanceof HttpErrorResponse ? err.error : null;
  if (!REASON_STATUSES.includes(status)) {
    return of({status, message: null});
  }
  if (!(body instanceof Blob)) {
    return of({status, message: typeof body === 'string' ? unquote(body.trim()) || null : null});
  }
  return from(body.text()).pipe(
    map(text => ({status, message: unquote(text.trim()) || null})),
    catchError(() => of({status, message: null})),
  );
}

/** The reason as text: ASP.NET may write a string result as a JSON string ("\"…\""), depending on the Accept header. */
function unquote(text: string): string {
  if (!text.startsWith('"')) {
    return text;
  }
  try {
    const parsed = JSON.parse(text);
    return typeof parsed === 'string' ? parsed.trim() : text;
  } catch {
    return text;
  }
}
