import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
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

/** Redigér's note "Uden billede vises initialerne …" is shown only while the worker has no photo. */
describe('ComplianceWorkerDialogComponent photo note', () => {
  const NOTE_TEXT = 'Uden billede vises initialerne MLU';
  const jpeg = new Blob(['jpeg'], {type: 'image/jpeg'});
  const original = {create: (URL as any).createObjectURL, revoke: (URL as any).revokeObjectURL};
  let fixture: ComponentFixture<ComplianceWorkerDialogComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;

  async function render(photoKey: string | null): Promise<void> {
    const row: WorkerListRow = {
      siteId: 42, firstName: 'Mette', lastName: 'Lund', initials: 'MLU', employeeNo: '1021', roleId: null,
      roleName: null, phone: '12345678', email: '', timeRegistrationEnabled: false, tags: [], properties: [],
      functionsOn: 0, functionsTotal: 6, languageCode: 'da', hireDate: null, hireDateMissing: false,
      referencePeriodMonths: null, photoKey,
    };
    const data: WorkerDialogData = {row, roles: [], tags: [], properties: [], languages: []};
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerDialogComponent, TranslateModule.forRoot()],
      providers: [
        ...WORKER_DIALOG_DATE_PROVIDERS,
        {provide: MatDialogRef, useValue: {close: vi.fn()}},
        {provide: MAT_DIALOG_DATA, useValue: data},
        {provide: ComplianceWorkersService, useValue: service},
        {provide: ToastrService, useValue: {warning: vi.fn()}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceWorkerDialogComponent);
    fixture.componentInstance.scalePhoto = () => Promise.resolve(jpeg);
    await settle();
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  function note(): string | null {
    return fixture.nativeElement.querySelector('#complianceWorkerAvatarNote')?.textContent?.trim() ?? null;
  }

  async function choose(file: File): Promise<void> {
    const input: HTMLInputElement = fixture.nativeElement.querySelector('#complianceWorkerPhotoInput');
    Object.defineProperty(input, 'files', {value: [file], configurable: true});
    input.dispatchEvent(new Event('change'));
    await settle();
    await settle();
  }

  beforeEach(() => {
    (URL as any).createObjectURL = vi.fn(() => 'blob:test/1');
    (URL as any).revokeObjectURL = vi.fn();
    service = {
      uploadPhoto: vi.fn(() => of({success: true, message: '', model: {photoKey: 'worker-photo-42-b.jpg'}})),
      removePhoto: vi.fn(() => of({success: true, message: ''})),
      photo: vi.fn(() => of(jpeg)),
    };
  });

  afterEach(() => {
    fixture?.destroy();
    (URL as any).createObjectURL = original.create;
    (URL as any).revokeObjectURL = original.revoke;
  });

  it('a worker with a photo gets no "Uden billede" note; "Fjern billede" brings it back', async () => {
    await render('worker-photo-42-a.jpg');
    expect(note()).toBeNull();

    fixture.nativeElement.querySelector('#complianceWorkerPhotoRemove').click();
    await settle();

    expect(note()).toBe(NOTE_TEXT);
  });

  it('the note goes away once "Vælg fil" has stored a photo', async () => {
    await render(null);
    expect(note()).toBe(NOTE_TEXT);

    await choose(new File(['png'], 'p.png', {type: 'image/png'}));

    expect(service.uploadPhoto).toHaveBeenCalled();
    expect(note()).toBeNull();
  });
});
