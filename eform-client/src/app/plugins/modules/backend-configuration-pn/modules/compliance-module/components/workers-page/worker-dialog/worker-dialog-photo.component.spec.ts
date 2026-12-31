import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import type {Mock} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {ToastrService} from 'ngx-toastr';
import {of} from 'rxjs';
import {da} from '../../../../../i18n/da';
import {detectChanges} from '../../../../../testing/detect-changes';
import {WorkerListRow} from '../../../models/compliance-workers.models';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';
import {ComplianceWorkerDialogComponent, WorkerDialogData} from './worker-dialog.component';
import {WORKER_DIALOG_DATE_PROVIDERS} from './worker-dialog.testing';

/** Redigér's photo box (N7): "Vælg fil" and "Fjern billede" take effect at once, and the dialog says so on close. */
describe('ComplianceWorkerDialogComponent photo', () => {
  const jpeg = new Blob(['jpeg'], {type: 'image/jpeg'});
  const original = {create: (URL as any).createObjectURL, revoke: (URL as any).revokeObjectURL};
  let fixture: ComponentFixture<ComplianceWorkerDialogComponent>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let scale: Mock<(file: Blob) => Promise<Blob>>;

  function row(extra: Partial<WorkerListRow> = {}): WorkerListRow {
    return {
      siteId: 42, firstName: 'Mette', lastName: 'Lund', initials: 'MLU', employeeNo: '1021', roleId: null,
      roleName: null, phone: '12345678', email: '', timeRegistrationEnabled: false, tags: [], properties: [],
      functionsOn: 0, functionsTotal: 6, languageCode: 'da', hireDate: null, hireDateMissing: false,
      referencePeriodMonths: null, ...extra,
    };
  }

  async function render(worker: WorkerListRow | null): Promise<void> {
    const data: WorkerDialogData = {row: worker, roles: [], tags: [], properties: [], languages: []};
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerDialogComponent, TranslateModule.forRoot()],
      providers: [
        ...WORKER_DIALOG_DATE_PROVIDERS,
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: MAT_DIALOG_DATA, useValue: data},
        {provide: ComplianceWorkersService, useValue: service},
        {provide: ToastrService, useValue: {warning: vi.fn()}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceWorkerDialogComponent);
    fixture.componentInstance.scalePhoto = scale;
    await settle();
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);

  async function choose(file: File): Promise<void> {
    const input = q<HTMLInputElement>('#complianceWorkerPhotoInput')!;
    Object.defineProperty(input, 'files', {value: [file], configurable: true});
    input.dispatchEvent(new Event('change'));
    await settle();
    await settle();
  }

  beforeEach(() => {
    (URL as any).createObjectURL = vi.fn(() => 'blob:test/1');
    (URL as any).revokeObjectURL = vi.fn();
    dialogRef = {close: vi.fn()};
    service = {
      uploadPhoto: vi.fn(() => of({success: true, message: '', model: {photoKey: 'worker-photo-42-b.jpg'}})),
      removePhoto: vi.fn(() => of({success: true, message: ''})),
      photo: vi.fn(() => of(jpeg)),
    };
    scale = vi.fn<(file: Blob) => Promise<Blob>>().mockResolvedValue(jpeg);
  });

  afterEach(() => {
    fixture?.destroy();
    (URL as any).createObjectURL = original.create;
    (URL as any).revokeObjectURL = original.revoke;
    vi.clearAllMocks();
  });

  it('Opret has no photo box', async () => {
    await render(null);
    expect(q('#complianceWorkerPhotoBox')).toBeNull();
  });

  it('Redigér without a photo shows the Gravatar default (never initials), "Vælg fil" and no "Fjern billede"', async () => {
    await render(row());
    const avatar = q<HTMLImageElement>('img#complianceWorkerAvatar')!;
    expect(avatar.getAttribute('src')).toBe('https://www.gravatar.com/avatar/?d=retro&s=32');
    expect(q('#complianceWorkerPhotoBox .badge')).toBeNull();
    expect(q('#complianceWorkerPhotoBox')?.textContent).not.toContain('MLU');
    expect(q('#complianceWorkerPhotoChoose')?.textContent?.trim()).toBe('Vælg fil');
    expect(q('#complianceWorkerPhotoRemove')).toBeNull();
    expect(service.photo).not.toHaveBeenCalled();
  });

  it('"Vælg fil" uploads the scaled JPEG at once, and a cancel tells the page the photo changed', async () => {
    await render(row());
    const chosen = new File(['raw'], 'me.png', {type: 'image/png'});

    await choose(chosen);

    expect(scale).toHaveBeenCalledWith(chosen);
    const [siteId, sent] = service.uploadPhoto.mock.calls[0] as [number, File];
    expect(siteId).toBe(42);
    expect(sent.type).toBe('image/jpeg');
    expect(q('#complianceWorkerPhotoBox .complianceWorkerPhoto')).not.toBeNull();
    expect(q('#complianceWorkerPhotoRemove')?.textContent?.trim()).toBe('Fjern billede');

    q<HTMLButtonElement>('#complianceWorkerCancelBtn')!.click();
    expect(dialogRef.close).toHaveBeenCalledWith({photoChanged: true});
  });

  it('a file the browser cannot read is not sent', async () => {
    await render(row());
    scale.mockRejectedValue(new Error('decode'));

    await choose(new File(['?'], 'x.heic', {type: 'image/heic'}));

    expect(service.uploadPhoto).not.toHaveBeenCalled();
    expect(q('#complianceWorkerDialogError')?.textContent?.trim()).toBe('Billedet kunne ikke læses');
  });

  it('"Fjern billede" removes at once and brings the login avatar back; Ophør carries the change', async () => {
    await render(row({photoKey: 'worker-photo-42-a.jpg'}));
    expect(service.photo).toHaveBeenCalledWith(42);
    expect(q('#complianceWorkerPhotoBox .complianceWorkerPhoto')).not.toBeNull();

    q<HTMLButtonElement>('#complianceWorkerPhotoRemove')!.click();
    await settle();

    expect(service.removePhoto).toHaveBeenCalledWith(42);
    expect(q('#complianceWorkerPhotoRemove')).toBeNull();
    expect(q<HTMLImageElement>('img#complianceWorkerAvatar')?.getAttribute('src')).toContain('gravatar.com/avatar/');
    q<HTMLButtonElement>('#complianceWorkerResignBtn')!.click();
    expect(dialogRef.close).toHaveBeenCalledWith({resign: true, photoChanged: true});
  });
});
