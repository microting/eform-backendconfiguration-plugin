import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {provideRouter} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ControlRoundModel, ControlRoundsModel} from '../../models/compliance-status.models';
import {ComplianceStatusRoundsPanelComponent} from './status-rounds-panel.component';

function round(complianceId: number, date: string, extra: Partial<ControlRoundModel> = {}): ControlRoundModel {
  return {
    complianceId, date, due: true, done: false, doneDate: null, workerInitials: null, registeredByOffice: false,
    registeredByName: null, deviations: [], remindOn: null, canRegister: false, ...extra,
  };
}

const ROUNDS: ControlRoundsModel = {
  linkId: 22, controlName: 'Gyllebeholder – Tank 2', propertyName: 'Ejendom A',
  subControls: [{fieldId: 1, label: 'Niveau'}, {fieldId: 2, label: 'Låg'}],
  rounds: [
    round(4, '2027-01-05T00:00:00', {due: false}),
    round(3, '2026-12-01T00:00:00', {canRegister: true}),
    round(2, '2026-11-01T00:00:00', {canRegister: false}),
    round(1, '2026-10-01T00:00:00', {
      done: true, doneDate: '2026-10-02T00:00:00', workerInitials: 'JH', registeredByOffice: true,
      registeredByName: 'Anne Kontor', remindOn: '2026-10-09T00:00:00',
      deviations: [
        {fieldId: 2, fieldLabel: 'Låg', text: 'Revnet', adhocTaskId: 77, open: true},
        {fieldId: 1, fieldLabel: 'Niveau', text: null, adhocTaskId: null, open: false},
      ],
    }),
  ],
};

describe('ComplianceStatusRoundsPanelComponent', () => {
  let fixture: ComponentFixture<ComplianceStatusRoundsPanelComponent>;
  let registered: number[];
  let closed: number;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [ComplianceStatusRoundsPanelComponent, TranslateModule.forRoot()],
      providers: [provideRouter([])],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceStatusRoundsPanelComponent);
    fixture.componentRef.setInput('rounds', structuredClone(ROUNDS));
    registered = [];
    closed = 0;
    fixture.componentInstance.register.subscribe((id: number) => registered.push(id));
    fixture.componentInstance.closed.subscribe(() => closed++);
    detectChanges(fixture);
  });

  afterEach(() => fixture?.destroy());

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const clean = (el: Element | null) => el?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const row = (id: number) => q(`[data-compliance-id="${id}"]`)!;

  it('shows each round with date, chip, initials, reg. af kontoret and deviations linking to Adhoc, and emits register only when canRegister',
    () => {
      expect(clean(q('.status-panel__title'))).toBe('Gyllebeholder – Tank 2');
      expect(clean(q('.status-panel__property'))).toBe('Ejendom A');
      expect(Array.from(q('#complianceStatusSubControls')!.children).map(clean)).toEqual(['Delkontroller', 'Niveau', 'Låg']);
      expect(clean(q('#complianceStatusRoundsHeading'))).toBe('Udførelser');
      expect(Array.from(fixture.nativeElement.querySelectorAll('[data-compliance-id]'))
        .map((r: any) => r.getAttribute('data-compliance-id'))).toEqual(['4', '3', '2', '1']);

      expect(clean(row(1).querySelector('.status-round__date'))).toBe('01-10-2026');
      expect(clean(row(1).querySelector('.status-round__chip'))).toBe('Udført');
      expect(row(1).querySelector('.status-round__chip')!.className).toContain('badge-success');
      expect(clean(row(1).querySelector('.status-round__initials'))).toBe('JH');
      expect(clean(row(1).querySelector('.status-round__office'))).toBe('reg. af kontoret');
      expect(row(1).querySelector('.status-round__office')!.getAttribute('title')).toBe('Anne Kontor');
      expect(clean(row(1).querySelector('.status-round__reminder'))).toBe('påmindelse 09-10-2026');

      const deviations = Array.from(row(1).querySelectorAll('.status-round__deviation'));
      expect(deviations.map(clean)).toEqual(['Afvigelse: Låg – Revnet #77 Åbn i Adhoc', 'Afvigelse: Niveau']);
      const link = deviations[0].querySelector('a')!;
      expect(link.getAttribute('href')).toBe('/plugins/backend-configuration-pn/adhoc-tasks?task=77');

      expect(clean(row(3).querySelector('.status-round__chip'))).toBe('phone_android Ikke udført');
      expect(row(3).querySelector('.status-round__chip')!.className).toContain('badge-error');
      expect(row(3).querySelector('.status-round__office')).toBeNull();
      expect(row(3).querySelector('.status-round__reminder')).toBeNull();
      expect(clean(row(4).querySelector('.status-round__chip'))).toBe('–');

      // Only a round the server lets the office register is a button.
      expect(row(3).querySelector('button.status-round__chip')).not.toBeNull();
      expect(row(2).querySelector('button.status-round__chip')).toBeNull();
      (row(3).querySelector('.status-round__chip') as HTMLElement).click();
      (row(2).querySelector('.status-round__chip') as HTMLElement).click();
      (row(1).querySelector('.status-round__chip') as HTMLElement).click();
      expect(registered).toEqual([3]);

      q<HTMLButtonElement>('#complianceStatusPanelClose')!.click();
      expect(closed).toBe(1);
    });

  it('says so when the period has no rounds', () => {
    fixture.componentRef.setInput('rounds', {...structuredClone(ROUNDS), subControls: [], rounds: []});
    detectChanges(fixture);
    expect(clean(q('#complianceStatusNoRounds'))).toBe('Ingen udførelser i perioden');
    expect(q('#complianceStatusSubControls')).toBeNull();
  });
});
