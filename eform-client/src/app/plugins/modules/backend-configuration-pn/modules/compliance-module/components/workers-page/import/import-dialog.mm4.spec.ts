import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {EMPTY, Observable, of, throwError} from 'rxjs';
import {da} from '../../../../../i18n/da';
import {detectChanges} from '../../../../../testing/detect-changes';
import {BackendConfigurationPnPropertiesService} from '../../../../../services/backend-configuration-pn-properties.service';
import {ComplianceWorkerGroupsService} from '../../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';
import {
  ComplianceWorkerImportDialogComponent, EXAMPLE_PROPERTY_PLACEHOLDER, IMPORT_COLUMNS, exampleFile,
} from './import-dialog.component';

/** MM-4: the dashed drop zone and "Prøv med eksempelfilen". */
describe('ComplianceWorkerImportDialogComponent (MM-4)', () => {
  let fixture: ComponentFixture<ComplianceWorkerImportDialogComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let properties: {getAllPropertiesDictionary: ReturnType<typeof vi.fn>};

  async function render(dictionary: () => Observable<unknown>): Promise<void> {
    service = {
      importDryRun: vi.fn(() => of({success: true, message: '', model: {fileName: 'medarbejdere-eksempel.csv', rows: []}})),
      importCommit: vi.fn(),
      importTemplate: vi.fn(),
    };
    properties = {getAllPropertiesDictionary: vi.fn(dictionary)};
    TestBed.configureTestingModule({
      imports: [ComplianceWorkerImportDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: MatDialogRef, useValue: {close: vi.fn()}},
        {provide: ComplianceWorkersService, useValue: service},
        {provide: ComplianceWorkerGroupsService, useValue: {create: vi.fn()}},
        {provide: BackendConfigurationPnPropertiesService, useValue: properties},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceWorkerImportDialogComponent);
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

  async function tryExample(): Promise<string[]> {
    q<HTMLButtonElement>('#complianceWorkerImportExample')!.click();
    await settle();
    const file: File = service.importDryRun.mock.calls[0][0];
    expect(file.name).toBe('medarbejdere-eksempel.csv');
    return (await file.text()).replace(/^\uFEFF/, '').trim().split('\r\n');
  }

  it('the drop zone is dashed, with an icon, the drag hint, Vælg fil, the templates and the example', async () => {
    await render(() => EMPTY);

    const drop = q<HTMLElement>('#complianceWorkerImportDrop')!;
    expect(drop.style.borderStyle).toBe('dashed');
    expect(drop.style.borderColor).toBe('var(--md-surface-variant)');
    expect(drop.querySelector('mat-icon')?.textContent?.trim()).toBe('upload_file');
    expect(text('#complianceWorkerImportDrop')).toContain('Træk filen hertil, eller Vælg fil');
    expect(text('#complianceWorkerImportDrop')).toContain('XLSX eller CSV');
    expect(drop.querySelector('#complianceWorkerImportTemplate-xlsx')).not.toBeNull();
    expect(text('#complianceWorkerImportExample')).toBe('science Prøv med eksempelfilen (8 rækker)');

    drop.dispatchEvent(new Event('dragover', {cancelable: true}));
    await settle();
    expect(drop.classList.contains('complianceWorkerImportDragging')).toBe(true);
    expect(drop.style.borderColor).toBe('var(--md-primary)');
  });

  it('"Prøv med eksempelfilen" sends eight rows on the first property through the dry run, to step 2', async () => {
    await render(() => of({success: true, model: [{id: 1, name: 'Bakkevej 14'}, {id: 2, name: 'Engly'}]}));

    const lines = await tryExample();
    expect(lines[0]).toBe(IMPORT_COLUMNS.map(c => c.header).join(';'));
    expect(lines).toHaveLength(9);
    expect(lines.slice(1).every(l => l.split(';')[9] === 'Bakkevej 14')).toBe(true);
    expect(service.importCommit).not.toHaveBeenCalled();
    expect(fixture.componentInstance.step).toBe('check');
  });

  it.each([
    ['refused', () => of({success: false, model: null})],
    ['failed', () => throwError(() => new Error('x'))],
    ['no answer', () => EMPTY],
  ])('without a property (%s) the example uses the template\'s placeholder', async (_, answer) => {
    await render(answer);
    const lines = await tryExample();
    expect(lines[1].split(';')[9]).toBe(EXAMPLE_PROPERTY_PLACEHOLDER);
    expect(fixture.componentInstance.busy).toBe(false);
  });

  it('quotes a property name with a semicolon or a quote', async () => {
    const lines = (await exampleFile('A; "B"').text()).split('\r\n');
    expect(lines[1].split(';').slice(9, 11).join(';')).toBe('"A; ""B"""');
  });
});
