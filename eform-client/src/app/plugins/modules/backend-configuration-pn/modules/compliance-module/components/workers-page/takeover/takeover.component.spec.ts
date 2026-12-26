import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../../i18n/da';
import {detectChanges} from '../../../../../testing/detect-changes';
import {
  WorkerCoverageGapModel,
  WorkerCoverageModel,
  WorkerTakeoverChoice,
  WorkerTakeoverModel,
} from '../../../models/compliance-workers.models';
import {ComplianceWorkerTakeoverComponent} from './takeover.component';

const FODER: WorkerCoverageGapModel = {
  propertyId: 1, propertyName: 'Bakkevej 14', tagId: 7, tagName: 'Foder', kind: 'required', openCount: 3, rollouts: 0,
};
const MILJOE: WorkerCoverageGapModel = {
  propertyId: 2, propertyName: 'Søvej 2', tagId: 9, tagName: 'Miljøteam', kind: 'miljoeteam', openCount: 0, rollouts: 0,
};
const CANDIDATES = [
  {siteId: 11, name: 'Anna Berg', roleName: 'Medarbejder', propertyIds: [1]},
  {siteId: 12, name: 'Bo Dahl', roleName: null, propertyIds: [2]},
];

describe('ComplianceWorkerTakeoverComponent', () => {
  let fixture: ComponentFixture<ComplianceWorkerTakeoverComponent>;
  let confirmed: WorkerTakeoverChoice[];
  let backs: WorkerTakeoverModel[][];

  async function render(gaps: WorkerCoverageGapModel[], mode: 'resign' | 'save' = 'resign',
                        kept: WorkerTakeoverModel[] = []): Promise<void> {
    TestBed.configureTestingModule({imports: [ComplianceWorkerTakeoverComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceWorkerTakeoverComponent);
    const coverage: WorkerCoverageModel = {gaps, candidates: CANDIDATES};
    fixture.componentRef.setInput('coverage', coverage);
    fixture.componentRef.setInput('mode', mode);
    fixture.componentRef.setInput('kept', kept);
    fixture.componentRef.setInput('leavingName', 'Mette Lund');
    confirmed = [];
    backs = [];
    fixture.componentInstance.confirm.subscribe(c => confirmed.push(c));
    fixture.componentInstance.back.subscribe(b => backs.push(b));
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
  const saveBtn = () => q<HTMLButtonElement>('#complianceWorkerTakeoverSaveBtn')!;

  async function choose(gap: WorkerCoverageGapModel, siteId: number): Promise<void> {
    const select = q<HTMLSelectElement>(`#complianceWorkerTakeoverSelect-${gap.propertyId}-${gap.tagId}`)!;
    select.selectedIndex = Array.from(select.options).findIndex(o => o.textContent!.startsWith(
      CANDIDATES.find(c => c.siteId === siteId)!.name));
    select.dispatchEvent(new Event('change'));
    await settle();
  }

  it('asks who takes over a required gap, split by access, and sends the choice', async () => {
    await render([FODER]);

    expect(text('#complianceWorkerTakeoverTitle')).toBe('Vælg, hvem der overtager');
    expect(text('.complianceWorkerTakeoverGap label')).toBe('Foder på Bakkevej 14 · 3 åbne opgaver');
    const groups = Array.from(fixture.nativeElement.querySelectorAll('optgroup')) as HTMLOptGroupElement[];
    expect(groups.map(g => g.label)).toEqual(['Har adgang til Bakkevej 14', 'Andre – får adgang']);
    expect(groups.map(g => g.textContent!.trim())).toEqual(['Anna Berg · Medarbejder', 'Bo Dahl']);
    expect(q('#complianceWorkerTakeoverSkipBtn')).toBeNull();
    expect(saveBtn().disabled).toBe(true);
    expect(text('#complianceWorkerTakeoverSaveBtn')).toBe('Overtag og ophør');

    await choose(FODER, 12);
    saveBtn().click();

    expect(confirmed).toEqual([{takeovers: [{propertyId: 1, tagId: 7, successorSiteId: 12}], skipMiljoeteam: false}]);
  });

  it('offers to go without a successor when only Miljøteam is left uncovered', async () => {
    await render([MILJOE], 'save');

    expect(text('#complianceWorkerTakeoverTitle')).toBe('En ejendom står uden Miljøteam');
    expect(text('#complianceWorkerTakeoverMiljoeteamText')).toBe(
      'Mette Lund er den sidste fra Miljøteam på denne ejendom. Vælg, hvem der overtager Miljøteam, før ændringen gemmes.');
    expect(text('#complianceWorkerTakeoverSkipBtn')).toBe('Gem uden at tildele');
    expect(saveBtn().disabled).toBe(true);

    q<HTMLButtonElement>('#complianceWorkerTakeoverSkipBtn')!.click();

    expect(confirmed).toEqual([{takeovers: [], skipMiljoeteam: true}]);
  });

  it('with a required and a Miljøteam gap, lets the Miljøteam row stay empty', async () => {
    await render([FODER, MILJOE]);

    expect(q('#complianceWorkerTakeoverSkipBtn')).toBeNull();
    await choose(FODER, 11);
    expect(saveBtn().disabled).toBe(false);
    saveBtn().click();

    expect(confirmed).toEqual([{takeovers: [{propertyId: 1, tagId: 7, successorSiteId: 11}], skipMiljoeteam: true}]);
  });

  it('keeps the earlier choices that still fit, and gives them back on Tilbage', async () => {
    await render([FODER, MILJOE], 'resign', [
      {propertyId: 1, tagId: 7, successorSiteId: 11},
      {propertyId: 2, tagId: 9, successorSiteId: 99},
    ]);

    expect(saveBtn().disabled).toBe(false);
    q<HTMLButtonElement>('#complianceWorkerTakeoverBackBtn')!.click();

    expect(backs).toEqual([[{propertyId: 1, tagId: 7, successorSiteId: 11}]]);
  });
});
