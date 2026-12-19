import {describe, expect, it} from 'vitest';
import {HttpErrorResponse} from '@angular/common/http';
import {COMPLIANCE_GENERIC_ERROR} from './compliance-templates.service';
import {complianceErrorText, httpStatus} from './compliance-errors';

describe('compliance-errors', () => {
  it('reads the status of an HttpErrorResponse and nothing else', () => {
    expect(httpStatus(new HttpErrorResponse({status: 404}))).toBe(404);
    expect(httpStatus('')).toBeUndefined();
    expect(httpStatus(null)).toBeUndefined();
  });

  it('gives the server\'s reason, else the generic key', () => {
    expect(complianceErrorText(new HttpErrorResponse({status: 409, error: {message: 'Sættet er låst'}})))
      .toBe('Sættet er låst');
    expect(complianceErrorText({success: false, message: 'Nej'})).toBe('Nej');
    expect(complianceErrorText('')).toBe(COMPLIANCE_GENERIC_ERROR);
  });
});
