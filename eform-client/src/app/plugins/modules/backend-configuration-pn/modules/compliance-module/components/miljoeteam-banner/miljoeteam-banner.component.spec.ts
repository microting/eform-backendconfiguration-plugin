import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialog, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {MiljoeteamStatusModel} from '../../models/compliance-worker-groups.models';
import {WorkerListRow} from '../../models/compliance-workers.models';
import {ComplianceWorkerGroupsService} from '../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {ComplianceMiljoeteamAssignDialogComponent} from './assign-dialog/assign-dialog.component';
import {ComplianceMiljoeteamBannerComponent} from './miljoeteam-banner.component';

const HEDEGAARD = {id: 3, name: 'Hedegård', city: 'Grindsted'};
const status = (without: typeof HEDEGAARD[]): MiljoeteamStatusModel =>
  ({state: 'ok', tagId: 9, name: 'Miljøteam', propertyCount: 4, without});
const worker = (siteId: number, firstName: string, tagIds: number[], propertyIds: number[]) => ({
  siteId, firstName, lastName: 'Lund', tags: tagIds.map(id => ({id, name: ''})),
  properties: propertyIds.map(id => ({id, name: '', city: null})),
}) as unknown as WorkerListRow;

describe('ComplianceMiljoeteamBannerComponent', () => {
  let fixture: ComponentFixture<ComplianceMiljoeteamBannerComponent>;
  let dialog: {open: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    dialog = {open: vi.fn(() => ({afterClosed: () => of('Mette Lund er nu i Miljøteam på Hedegård.')}))};
    TestBed.configureTestingModule({
      imports: [ComplianceMiljoeteamBannerComponent, TranslateModule.forRoot()],
      providers: [{provide: MatDialog, useValue: dialog}],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  function render(model: MiljoeteamStatusModel | null): void {
    fixture = TestBed.createComponent(ComplianceMiljoeteamBannerComponent);
    fixture.componentInstance.status = model;
    detectChanges(fixture);
  }

  const text = (selector: string) =>
    fixture.nativeElement.querySelector(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  it('one property without Miljøteam: the singular heading, the rule and Tildel', () => {
    render(status([HEDEGAARD]));

    expect(text('#complianceMiljoeteamBanner b')).toBe('1 ejendom mangler en medarbejder fra Miljøteam');
    expect(text('#complianceMiljoeteamBanner')).toContain('Regel: Der skal være mindst én medarbejder fra Miljøteam');
    expect(text('#complianceMiljoeteamWithout-3')).toContain('Hedegård · Grindsted');
  });

  it('many properties: the plural heading', () => {
    render(status([HEDEGAARD, {id: 4, name: 'Bakkegård', city: null}]));

    expect(text('#complianceMiljoeteamBanner b')).toBe('2 ejendomme mangler en medarbejder fra Miljøteam');
  });

  it('all covered: the green line with the property count', () => {
    render(status([]));

    expect(text('#complianceMiljoeteamCovered'))
      .toBe('Miljøteam er på alle 4 ejendomme. Reglen er overholdt: mindst én medarbejder fra Miljøteam pr. ejendom.');
    expect(text('#complianceMiljoeteamBanner')).toBeNull();
  });

  it('nothing while Miljøteam is missing or deleted outside', () => {
    render({...status([HEDEGAARD]), state: 'deletedOutside'});
    expect(fixture.nativeElement.textContent.trim()).toBe('');
  });

  it('Tildel opens the dialog for the property and emits its success text', () => {
    render(status([HEDEGAARD]));
    const emitted: string[] = [];
    fixture.componentInstance.assigned.subscribe(t => emitted.push(t));
    fixture.nativeElement.querySelector('#complianceMiljoeteamAssign-3').click();

    expect(dialog.open).toHaveBeenCalledWith(ComplianceMiljoeteamAssignDialogComponent,
      expect.objectContaining({data: {property: HEDEGAARD, tagId: 9}}));
    expect(emitted).toEqual(['Mette Lund er nu i Miljøteam på Hedegård.']);
  });
});

describe('ComplianceMiljoeteamAssignDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceMiljoeteamAssignDialogComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};
  let rows: WorkerListRow[];

  beforeEach(() => {
    rows = [worker(1, 'Mette', [], [3]), worker(2, 'Ivan', [], [4]), worker(3, 'Lars', [9], [3])];
    service = {assignMiljoeteam: vi.fn(() => of({success: true, message: '', model: {names: ['Mette Lund', 'Ivan Lund']}}))};
    dialogRef = {close: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceMiljoeteamAssignDialogComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceWorkerGroupsService, useValue: service},
        {provide: ComplianceWorkersService, useValue: {
          list: vi.fn(() => of({success: true, message: '', model: {rows, activeCount: 3, resignedCount: 0}})),
        }},
        {provide: MatDialogRef, useValue: dialogRef},
        {provide: MAT_DIALOG_DATA, useValue: {property: HEDEGAARD, tagId: 9}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceMiljoeteamAssignDialogComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  function tick(siteId: number): void {
    const box = q<HTMLInputElement>(`#complianceMiljoeteamAssignWorker-${siteId}`)!;
    box.checked = true;
    box.dispatchEvent(new Event('change'));
    detectChanges(fixture);
  }

  it('splits the candidates by access and leaves out those already in Miljøteam', async () => {
    await render();

    expect(text('#complianceMiljoeteamAssignTitle')).toBe('Tildel Miljøteam på Hedegård');
    expect(text('#complianceMiljoeteamAssignWithAccess')).toBe('Mette Lund');
    expect(text('#complianceMiljoeteamAssignOthers')).toBe('Ivan Lund');
    expect(q('#complianceMiljoeteamAssignWorker-3')).toBeNull();
  });

  it('Tildel without a choice says so and sends nothing', async () => {
    await render();
    q<HTMLButtonElement>('#complianceMiljoeteamAssignSave')!.click();
    detectChanges(fixture);

    expect(text('#complianceMiljoeteamAssignNoneChosen')).toBe('Vælg mindst én medarbejder.');
    expect(service.assignMiljoeteam).not.toHaveBeenCalled();
  });

  it('sends the chosen workers and closes with the success text', async () => {
    await render();
    tick(1);
    tick(2);
    q<HTMLButtonElement>('#complianceMiljoeteamAssignSave')!.click();

    expect(service.assignMiljoeteam).toHaveBeenCalledWith(3, [1, 2]);
    expect(dialogRef.close).toHaveBeenCalledWith('Mette Lund, Ivan Lund er nu i Miljøteam på Hedegård.');
  });

  it('a refusal keeps the dialog open with the reason', async () => {
    service.assignMiljoeteam.mockReturnValue(of({success: false, message: 'Vælg mindst én medarbejder.'}));
    await render();
    tick(1);
    q<HTMLButtonElement>('#complianceMiljoeteamAssignSave')!.click();
    detectChanges(fixture);

    expect(dialogRef.close).not.toHaveBeenCalled();
    expect(text('#complianceMiljoeteamAssignError')).toBe('Vælg mindst én medarbejder.');
  });
});
