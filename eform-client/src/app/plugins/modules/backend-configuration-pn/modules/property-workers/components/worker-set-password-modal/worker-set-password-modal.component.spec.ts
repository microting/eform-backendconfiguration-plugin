import {describe, it, expect, vi} from 'vitest';
import {NO_ERRORS_SCHEMA} from '@angular/core';
import {TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule} from '@ngx-translate/core';
import {of} from 'rxjs';
import {AuthService} from 'src/app/common/services';
import {WorkerSetPasswordModalComponent} from './worker-set-password-modal.component';

const KEY = '4520000001@phone.invalid';

/** #1562: a phone-only worker's login key is a synthetic address; it goes to the call and is never shown. */
describe('WorkerSetPasswordModalComponent', () => {
  function render(data: {email: string; contact: string}) {
    const changePasswordAdmin = vi.fn().mockReturnValue(of({success: true}));
    TestBed.resetTestingModule();
    TestBed.configureTestingModule({
      imports: [WorkerSetPasswordModalComponent, TranslateModule.forRoot()],
      providers: [
        {provide: AuthService, useValue: {changePasswordAdmin}},
        {provide: MatDialogRef, useValue: {close: vi.fn()}},
        {provide: MAT_DIALOG_DATA, useValue: data},
      ],
      schemas: [NO_ERRORS_SCHEMA],
    });
    const fixture = TestBed.createComponent(WorkerSetPasswordModalComponent);
    fixture.detectChanges();
    return {fixture, changePasswordAdmin};
  }

  it('shows the phone, never the login key, and names the login by the key in the call', () => {
    const {fixture, changePasswordAdmin} = render({email: KEY, contact: '20 00 00 01'});
    const html: string = fixture.nativeElement.textContent;
    expect(html).toContain('20 00 00 01');
    expect(html).toContain('Phone number');
    expect(html).not.toContain('phone.invalid');
    fixture.componentInstance.setPassword();
    expect(changePasswordAdmin).toHaveBeenCalledTimes(1);
    expect(changePasswordAdmin.mock.calls[0][0].email).toBe(KEY);
  });

  it('an e-mail worker: shows the e-mail under "Email"', () => {
    const {fixture} = render({email: 'jane.doe@example.org', contact: 'jane.doe@example.org'});
    expect(fixture.nativeElement.querySelector('#workerSetPasswordContact').textContent.trim()).toBe('jane.doe@example.org');
    expect(fixture.nativeElement.textContent).toContain('Email');
  });
});
