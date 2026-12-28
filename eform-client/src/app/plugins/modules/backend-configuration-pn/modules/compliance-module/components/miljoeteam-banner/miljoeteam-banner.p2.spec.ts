import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {MiljoeteamStatusModel} from '../../models/compliance-worker-groups.models';
import {ComplianceMiljoeteamBannerComponent} from './miljoeteam-banner.component';

const ABC = {id: 3, name: 'abc', city: null};
const LERHOEJ = {id: 4, name: 'Lerhøjgaard I/S', city: 'Bramming'};
const status = (without: {id: number; name: string; city: string | null}[]): MiljoeteamStatusModel =>
  ({state: 'ok', tagId: 9, name: 'Miljøteam', propertyCount: 4, without});

/** P2: the rule as an amber card with the properties as chips, or a green line when it holds. */
describe('ComplianceMiljoeteamBannerComponent (P2 card)', () => {
  let fixture: ComponentFixture<ComplianceMiljoeteamBannerComponent>;
  let dialog: {open: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    dialog = {open: vi.fn(() => ({afterClosed: () => of('')}))};
    TestBed.configureTestingModule({
      imports: [ComplianceMiljoeteamBannerComponent, TranslateModule.forRoot()],
      providers: [{provide: MatDialog, useValue: dialog}],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  function render(model: MiljoeteamStatusModel): void {
    fixture = TestBed.createComponent(ComplianceMiljoeteamBannerComponent);
    fixture.componentInstance.status = model;
    detectChanges(fixture);
  }

  const q = (selector: string): HTMLElement | null => fixture.nativeElement.querySelector(selector);

  it('is an amber card, not a red one, with one chip per property and one outlined Tildel', () => {
    render(status([ABC, LERHOEJ]));

    const card = q('#complianceMiljoeteamBanner')!;
    expect(card.classList).toContain('alert--warning');
    expect(card.classList).not.toContain('alert--error');
    const chips = Array.from(card.querySelectorAll('[id^="complianceMiljoeteamAssign-"]')) as HTMLElement[];
    expect(chips.map(c => c.id)).toEqual(['complianceMiljoeteamAssign-3', 'complianceMiljoeteamAssign-4']);
    expect(chips.every(c => c.classList.contains('badge-warning'))).toBe(true);
    expect(chips[1].textContent!.replace(/\s+/g, ' ')).toContain('Lerhøjgaard I/S · Bramming');
    expect(card.querySelectorAll('.btn-primary')).toHaveLength(0);
    expect(q('#complianceMiljoeteamAssignFirst')!.classList).toContain('btn-cancel');
  });

  it('a chip opens Tildel for its property; the card\'s Tildel opens the first', () => {
    render(status([ABC, LERHOEJ]));

    q('#complianceMiljoeteamAssign-4')!.click();
    expect(dialog.open.mock.calls.at(-1)![1].data).toEqual({property: LERHOEJ, tagId: 9});

    q('#complianceMiljoeteamAssignFirst')!.click();
    expect(dialog.open.mock.calls.at(-1)![1].data).toEqual({property: ABC, tagId: 9});
  });

  it('the rule holds: a green line and no card', () => {
    render(status([]));

    expect(q('#complianceMiljoeteamBanner')).toBeNull();
    expect(q('#complianceMiljoeteamCovered')!.closest('.alert')!.classList).toContain('alert--success');
  });
});
