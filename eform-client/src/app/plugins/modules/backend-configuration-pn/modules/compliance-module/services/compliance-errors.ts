import {COMPLIANCE_GENERIC_ERROR, complianceErrorMessage} from './compliance-templates.service';

/** The HTTP status of a refused call (an HttpErrorResponse), or undefined for any other failure. */
export function httpStatus(error: unknown): number | undefined {
  const status = (error as {status?: unknown} | null)?.status;
  return typeof status === 'number' ? status : undefined;
}

/** The server's Danish reason for a refused call, or the generic "not saved" key when it gave none. */
export function complianceErrorText(error: unknown): string {
  return complianceErrorMessage(error) ?? COMPLIANCE_GENERIC_ERROR;
}
