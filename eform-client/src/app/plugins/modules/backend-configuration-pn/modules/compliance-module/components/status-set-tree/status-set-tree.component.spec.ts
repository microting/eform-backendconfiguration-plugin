import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {
  ControlStatusControlModel,
  ControlStatusNumbers,
  ControlStatusSetModel,
} from '../../models/compliance-status.models';
import {ComplianceStatusSetTreeComponent} from './status-set-tree.component';

function numbers(percent: number | null, extra: Partial<ControlStatusNumbers> = {}): ControlStatusNumbers {
  return {done: 0, due: 0, percent, notDone: 0, openFollowUps: 0, controlPoints: 0, ...extra};
}

function control(linkId: number, name: string, percent: number | null,
                 extra: Partial<ControlStatusNumbers> = {}): ControlStatusControlModel {
  return {linkId, name, stateText: 'Kører', numbers: numbers(percent, extra)};
}

const SET: ControlStatusSetModel = {
  setId: 1, name: 'Miljøtilsyn', isLocked: true, propertyCount: 1, numbers: numbers(90),
  properties: [{
    id: 11, name: 'Ejendom A', chr: '12345', numbers: numbers(90),
    groups: [
      {
        folderId: 3, name: 'Kontrolplan', numbers: numbers(90),
        controls: [control(21, 'Vandsystem', 95, {done: 19, due: 20})],
        areas: [
          // The missing area comes first here: the tree still shows it last.
          {propertyLocationId: null, name: 'Stald', missing: true, numbers: numbers(null), controls: []},
          {
            propertyLocationId: 5, name: 'Tank 2', missing: false, numbers: numbers(88),
            controls: [
              control(22, 'Gyllebeholder', 94, {done: 47, due: 50, notDone: 3, openFollowUps: 1}),
              control(23, 'Pumpe', 85),
              control(24, 'Omrører', 84),
            ],
          },
        ],
      },
      {
        folderId: 0, name: 'Uden kontrolområde', numbers: numbers(null), areas: [],
        controls: [control(25, 'Alarm', null)],
      },
    ],
  }],
};

describe('ComplianceStatusSetTreeComponent', () => {
  let fixture: ComponentFixture<ComplianceStatusSetTreeComponent>;

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [ComplianceStatusSetTreeComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceStatusSetTreeComponent);
    const {properties, ...row} = structuredClone(SET);
    fixture.componentRef.setInput('row', row);
    fixture.componentRef.setInput('tree', {...row, properties});
    fixture.componentRef.setInput('open', true);
    detectChanges(fixture);
  });

  afterEach(() => fixture?.destroy());

  /** The tree's rows, under the set's own row. */
  const rows = (): HTMLTableRowElement[] => Array.from(fixture.nativeElement.querySelectorAll('tr:not([data-level="set"])'));
  const clean = (el: Element | null) => el?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const first = (row: HTMLTableRowElement) => clean(row.querySelector('.status-name'));

  it('nests property (name · CHR), group, area and control, colours 95/94/85/84 % as green/yellow/yellow/red, and shows a missing area grey dashed and last',
    () => {
      expect(rows().map(r => r.getAttribute('data-level'))).toEqual(
        ['property', 'group', 'control', 'area', 'control', 'control', 'control', 'area', 'group', 'control']);
      expect(rows().map(r => r.getAttribute('data-depth'))).toEqual(['1', '2', '3', '3', '4', '4', '4', '3', '2', '3']);
      expect(rows().map(first)).toEqual([
        'Ejendom A · CHR 12345', 'Kontrolplan', 'Vandsystem', 'Tank 2', 'Gyllebeholder', 'Pumpe', 'Omrører',
        'Stald Findes ikke på ejendommen', 'Uden kontrolområde', 'Alarm',
      ]);

      const tone = (linkId: number) =>
        fixture.nativeElement.querySelector(`tr[data-link-id="${linkId}"]`).getAttribute('data-tone');
      expect([21, 22, 23, 24, 25].map(tone)).toEqual(['success', 'warning', 'warning', 'error', 'neutral']);
      expect(fixture.nativeElement.querySelector('tr[data-link-id="22"] .status-percent').className)
        .toContain('badge-warning');
      expect(fixture.nativeElement.querySelector('tr[data-link-id="24"] .status-percent').className)
        .toContain('badge-error');

      const control = Array.from(fixture.nativeElement.querySelectorAll('tr[data-link-id="22"] td')).map(clean);
      expect(control.slice(1)).toEqual(['', '', '47/50', '94 %', '3 phone_android', '–', 'pending 1', '']);

      const missing = rows()[7];
      expect(missing.getAttribute('data-tone')).toBe('missing');
      expect(missing.classList.contains('status-area--missing')).toBe(true);
      expect(missing.querySelector('.status-area__name')).not.toBeNull();
      expect(missing.querySelector('.progress')).toBeNull();
    });

  it('renders the set row and opens the tree from it', () => {
    const toggled: number[] = [];
    fixture.componentInstance.toggle.subscribe(() => toggled.push(1));
    const setRow = fixture.nativeElement.querySelector('tr[data-set-id="1"]');
    expect(setRow.getAttribute('data-level')).toBe('set');
    expect(setRow.getAttribute('data-tone')).toBe('warning');
    expect(fixture.nativeElement.querySelector('#complianceStatusToggle-1').getAttribute('aria-expanded')).toBe('true');
    fixture.nativeElement.querySelector('#complianceStatusToggle-1').click();
    expect(toggled).toEqual([1]);

    fixture.componentRef.setInput('open', false);
    detectChanges(fixture);
    expect(rows()).toEqual([]);
  });

  it('collapses a property and a group, and opens the rounds from a control\'s Udført', () => {
    const opened: number[] = [];
    fixture.componentInstance.openRounds.subscribe((c: ControlStatusControlModel) => opened.push(c.linkId));

    fixture.nativeElement.querySelector('#complianceStatusDone-22').click();
    expect(opened).toEqual([22]);

    fixture.nativeElement.querySelector('#complianceStatusGroupToggle-11-3').click();
    detectChanges(fixture);
    expect(rows().map(first)).toEqual(['Ejendom A · CHR 12345', 'Kontrolplan', 'Uden kontrolområde', 'Alarm']);

    fixture.nativeElement.querySelector('#complianceStatusPropertyToggle-11').click();
    detectChanges(fixture);
    expect(rows().map(first)).toEqual(['Ejendom A · CHR 12345']);
  });
});
