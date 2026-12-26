import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../../i18n/da';
import {detectChanges} from '../../../../../testing/detect-changes';
import {ComplianceWorkerGroupsService} from '../../../services/compliance-worker-groups.service';
import {ComplianceStandardGroupsDialogComponent} from './standard-groups-dialog.component';

describe('ComplianceStandardGroupsDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceStandardGroupsDialogComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    service = {
      standardPreview: vi.fn(() => of({success: true, message: '', model: {
        names: [{name: 'Teknik og vedligehold', exists: false}, {name: 'Foder', exists: true}, {name: 'Gylle', exists: false}],
        miljoeteamMissing: true,
      }})),
      createStandard: vi.fn(() => of({success: true, message: '', model: {created: [], skipped: []}})),
    };
    dialogRef = {close: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceStandardGroupsDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceWorkerGroupsService, useValue: service},
        {provide: MatDialogRef, useValue: dialogRef},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceStandardGroupsDialogComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  it('ticks the missing names, disables the existing one and says Miljøteam is created too', async () => {
    await render();

    expect(q<HTMLInputElement>('#complianceStandardGroup-0')!.checked).toBe(true);
    expect(q<HTMLInputElement>('#complianceStandardGroup-1')!.disabled).toBe(true);
    expect(q<HTMLInputElement>('#complianceStandardGroup-1')!.checked).toBe(false);
    expect(text('#complianceStandardGroupExists-1')).toBe('findes allerede');
    expect(text('#complianceStandardGroupsMiljoeteam')).toBe('Miljøteam oprettes også.');
    expect(text('#complianceStandardGroupsCreate')).toBe('Opret 2 grupper');
  });

  it('sends only the ticked names in the preview order and closes with true', async () => {
    await render();
    const box = q<HTMLInputElement>('#complianceStandardGroup-0')!;
    box.checked = false;
    box.dispatchEvent(new Event('change'));
    detectChanges(fixture);
    q<HTMLButtonElement>('#complianceStandardGroupsCreate')!.click();

    expect(service.createStandard).toHaveBeenCalledWith(['Gylle']);
    expect(dialogRef.close).toHaveBeenCalledWith(true);
  });

  it('a refusal keeps the dialog open with the reason', async () => {
    service.createStandard.mockReturnValue(of({success: false, message: 'Prøv igen om lidt.'}));
    await render();
    q<HTMLButtonElement>('#complianceStandardGroupsCreate')!.click();
    detectChanges(fixture);

    expect(dialogRef.close).not.toHaveBeenCalled();
    expect(text('#complianceStandardGroupsError')).toBe('Prøv igen om lidt.');
  });
});
