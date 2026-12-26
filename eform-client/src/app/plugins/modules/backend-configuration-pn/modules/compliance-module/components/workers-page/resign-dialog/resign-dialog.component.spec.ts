import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../../i18n/da';
import {detectChanges} from '../../../../../testing/detect-changes';
import {WorkerListRow} from '../../../models/compliance-workers.models';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';
import {COMPLIANCE_NOW} from '../../start-dialog/start-dialog.component';
import {ComplianceWorkerResignDialogComponent} from './resign-dialog.component';

const ROW = {siteId: 42, firstName: 'Mette', lastName: 'Lund'} as WorkerListRow;

describe('ComplianceWorkerResignDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceWorkerResignDialogComponent>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};
  let service: {resign: ReturnType<typeof vi.fn>};

  async function render(): Promise<void> {
    dialogRef = {close: vi.fn()};
    service = {resign: vi.fn(() => of({success: true, message: ''}))};
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerResignDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: MAT_DIALOG_DATA, useValue: {row: ROW}},
        {provide: ComplianceWorkersService, useValue: service},
        // 00:30 local: today is the local date, never the UTC date of local midnight.
        {provide: COMPLIANCE_NOW, useValue: () => new Date(2026, 11, 20, 0, 30)},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceWorkerResignDialogComponent);
    await settle();
  }

  async function settle(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const saveBtn = () => q<HTMLButtonElement>('#complianceWorkerResignSaveBtn')!;

  async function select(selector: string, index: number): Promise<void> {
    const el = q<HTMLSelectElement>(selector)!;
    el.selectedIndex = index;
    el.dispatchEvent(new Event('change'));
    await settle();
  }

  it('shows the date, the five reasons and what happens, and resigns with no reason', async () => {
    await render();

    expect(text('#complianceWorkerResignTitle')).toBe('Ophør Mette Lund');
    expect(q<HTMLInputElement>('#complianceWorkerResignDate')!.value).toBe('2026-12-20');
    expect(Array.from(q<HTMLSelectElement>('#complianceWorkerResignReason')!.options).map(o => o.textContent!.trim()))
      .toEqual(['Vælg', 'Fratrådt efter eget ønske', 'Afskediget', 'Sæsonansættelse slut', 'Pension', 'Andet']);
    expect(Array.from(fixture.nativeElement.querySelectorAll('#complianceWorkerResignConsequences li'))
      .map((li: any) => li.textContent.trim())).toEqual([
      'Adgangen til AppM6 lukkes efter sidste arbejdsdag.',
      'Medarbejderen fjernes fra arbejdsplaner, grupper og chat fra samme dag.',
      'Timer og registreringer bliver stående til lønkørsel og dokumentation.',
      'Medarbejderen flyttes til Ophørte og kan genansættes derfra.',
    ]);
    expect(q('#complianceWorkerResignReasonText')).toBeNull();

    saveBtn().click();
    await settle();
    expect(service.resign).toHaveBeenCalledWith(42, {resignedAt: '2026-12-20', reason: null, reasonText: null});
    expect(dialogRef.close).toHaveBeenCalledWith(true);
  });

  it('asks for a text only with Andet, and sends it only then', async () => {
    await render();

    await select('#complianceWorkerResignReason', 5);
    expect(q('#complianceWorkerResignReasonText')).not.toBeNull();
    expect(saveBtn().disabled).toBe(true);
    const textInput = q<HTMLInputElement>('#complianceWorkerResignReasonText')!;
    textInput.value = ' Flytter ';
    textInput.dispatchEvent(new Event('input'));
    await settle();
    expect(saveBtn().disabled).toBe(false);

    await select('#complianceWorkerResignReason', 3);
    expect(q('#complianceWorkerResignReasonText')).toBeNull();
    saveBtn().click();
    await settle();
    expect(service.resign).toHaveBeenCalledWith(42, {resignedAt: '2026-12-20', reason: 3, reasonText: null});
  });

  it('keeps the dialog open with the server\'s reason on a refusal', async () => {
    await render();
    service.resign.mockReturnValue(of({success: false, message: 'Medarbejderen er stadig tildelt aktive opgaver'}));

    saveBtn().click();
    await settle();
    expect(text('#complianceWorkerResignError')).toBe('Medarbejderen er stadig tildelt aktive opgaver');
    expect(dialogRef.close).not.toHaveBeenCalled();
  });
});
