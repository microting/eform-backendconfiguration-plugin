import {afterEach, describe, expect, it, vi} from 'vitest';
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

const ROW: WorkerListRow = {
  siteId: 42, firstName: 'Mette', lastName: 'Lund', initials: 'MLU', employeeNo: '1021', roleId: 1, roleName: 'Leder',
  phone: '12345678', email: '', timeRegistrationEnabled: false, tags: [{id: 7, name: 'Stald'}],
  properties: [{id: 3, name: 'Hedegård', city: 'Vejen'}], functionsOn: 3, functionsTotal: 6, languageCode: 'da',
  hireDate: '2026-03-01', hireDateMissing: false, referencePeriodMonths: 12,
};

/** MM-3: Redigér medarbejder in Skallen's shape. */
describe('ComplianceWorkerDialogComponent (MM-3)', () => {
  let fixture: ComponentFixture<ComplianceWorkerDialogComponent>;
  let service: {update: ReturnType<typeof vi.fn>};

  async function render(row: WorkerListRow | null = ROW): Promise<void> {
    service = {update: vi.fn(() => of({success: true, message: '', model: {siteId: 42, initials: 'MLU', warnings: []}}))};
    const data: WorkerDialogData = {
      row,
      roles: [{id: 1, key: 'leader', name: 'Leder', sortOrder: 1, isLeader: true}],
      tags: [{id: 7, name: 'Stald'}, {id: 8, name: 'Mark'}] as any,
      properties: [
        {id: 3, name: 'Hedegård', city: 'Vejen'},
        {id: 4, name: 'Bakkegård', city: 'Vejen'},
        {id: 5, name: 'Engly', city: null},
      ],
      languages: [{languageCode: 'da', name: 'Danish'}],
    };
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
  const all = <T extends HTMLElement>(selector: string): T[] => [...fixture.nativeElement.querySelectorAll(selector)];
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  async function click(el: HTMLInputElement): Promise<void> {
    el.click();
    await settle();
  }

  async function save(): Promise<Record<string, unknown>> {
    q<HTMLButtonElement>('#complianceWorkerSaveBtn')!.click();
    await settle();
    return service.update.mock.calls[0][1];
  }

  it('is 720 px wide and shows the hire date as dd-mm-åååå, read back as yyyy-MM-dd', async () => {
    await render();

    expect(q<HTMLElement>('[mat-dialog-content]')!.style.width).toBe('720px');
    const date = q<HTMLInputElement>('#complianceWorkerHireDate')!;
    expect(date.value).toBe('01-03-2026');
    expect(date.placeholder).toBe('dd-mm-åååå');
    expect(q('#complianceWorkerHireDateToggle')).not.toBeNull();

    date.value = '15-02-2026';
    date.dispatchEvent(new Event('input'));
    await settle();
    expect(await save()).toEqual(expect.objectContaining({hireDate: '2026-02-15'}));
  });

  it('an unreadable hire date blocks Opret', async () => {
    await render(null);
    const date = q<HTMLInputElement>('#complianceWorkerHireDate')!;
    date.value = '2026-02-15';
    date.dispatchEvent(new Event('input'));
    await settle();
    expect(fixture.componentInstance.hireDay).toBeNull();
    expect(fixture.componentInstance.canSave).toBe(false);
  });

  it('Redigér does not save over the stored date while the typed one cannot be read', async () => {
    await render();
    const date = q<HTMLInputElement>('#complianceWorkerHireDate')!;
    const saveBtn = q<HTMLButtonElement>('#complianceWorkerSaveBtn')!;
    for (const typed of ['1.3.2026', '01-03-26']) {
      date.value = typed;
      date.dispatchEvent(new Event('input'));
      await settle();
      expect(saveBtn.disabled, typed).toBe(true);
      expect(date.getAttribute('aria-invalid'), typed).toBe('true');
    }
    date.value = '02-03-2026';
    date.dispatchEvent(new Event('input'));
    await settle();
    expect(saveBtn.disabled).toBe(false);
    expect(await save()).toEqual(expect.objectContaining({hireDate: '2026-03-02'}));
  });

  it('shows the groups as pills, blue with a check when chosen', async () => {
    await render();

    const pills = all<HTMLLabelElement>('.complianceWorkerTagPill');
    expect(pills.map(p => p.textContent!.replace('check', '').trim())).toEqual(['Stald', 'Mark']);
    expect(pills.map(p => p.classList.contains('chip-selected'))).toEqual([true, false]);
    expect(pills[0].querySelector('mat-icon')?.textContent).toBe('check');
    expect(pills[1].querySelector('mat-icon')).toBeNull();

    await click(q<HTMLInputElement>('#complianceWorkerTag-8')!);
    await click(q<HTMLInputElement>('#complianceWorkerTag-7')!);
    expect(all('.complianceWorkerTagPill').map(p => p.classList.contains('chip-selected'))).toEqual([false, true]);
    expect(await save()).toEqual(expect.objectContaining({tagIds: [8]}));
  });

  it('counts the chosen properties, and Fravælg alle clears them all', async () => {
    await render();

    expect(text('#complianceWorkerPropertyCount')).toBe('1 af 3 valgt');
    await click(q<HTMLInputElement>('#complianceWorkerProperty-5')!);
    expect(text('#complianceWorkerPropertyCount')).toBe('2 af 3 valgt');

    const deselect = q<HTMLButtonElement>('#complianceWorkerPropertyDeselectAll')!;
    expect(text('#complianceWorkerPropertyDeselectAll')).toBe('Fravælg alle');
    deselect.click();
    await settle();
    expect(text('#complianceWorkerPropertyCount')).toBe('0 af 3 valgt');
    expect(deselect.disabled).toBe(true);
    expect(all<HTMLInputElement>('[id^="complianceWorkerProperty-"]').some(c => c.checked)).toBe(false);
  });

  it('a town has its own checkbox: indeterminate for some, and it chooses or clears the whole town', async () => {
    await render();

    const vejen = () => all<HTMLInputElement>('.complianceWorkerPropertyTownToggle')[0];
    expect(vejen().checked).toBe(false);
    expect(vejen().indeterminate).toBe(true);

    await click(vejen());
    expect(vejen().checked).toBe(true);
    expect(vejen().indeterminate).toBe(false);
    expect(text('#complianceWorkerPropertyCount')).toBe('2 af 3 valgt');

    await click(vejen());
    expect(text('#complianceWorkerPropertyCount')).toBe('0 af 3 valgt');
  });

  it('the town checkbox acts on the properties the search shows only', async () => {
    await render(null);
    const search = q<HTMLInputElement>('#complianceWorkerPropertySearch')!;
    search.value = 'Bakke';
    search.dispatchEvent(new Event('input'));
    await settle();

    await click(all<HTMLInputElement>('.complianceWorkerPropertyTownToggle')[0]);
    expect([...fixture.componentInstance.propertyIds]).toEqual([4]);
  });

  it('puts "Ophør medarbejder" as a red outline on the left, then Annuller and Gem', async () => {
    await render();

    const buttons = all<HTMLButtonElement>('[mat-dialog-actions] button');
    expect(buttons.map(b => b.id)).toEqual(
      ['complianceWorkerResignBtn', 'complianceWorkerCancelBtn', 'complianceWorkerSaveBtn']);
    const resign = buttons[0];
    expect(resign.classList.contains('btn-cancel')).toBe(true);
    expect(resign.classList.contains('btn-delete')).toBe(false);
    expect(resign.classList.contains('mr-auto')).toBe(true);
    expect(resign.getAttribute('style')).toContain('var(--md-alert)');
  });
});
