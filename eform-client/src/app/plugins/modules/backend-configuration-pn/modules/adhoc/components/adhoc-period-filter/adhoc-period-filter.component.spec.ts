import {describe, it, expect, afterEach} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {DateAdapter, MAT_DATE_LOCALE} from '@angular/material/core';
import {NoopAnimationsModule} from '@angular/platform-browser/animations';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from 'date-fns/locale';
import {BehaviorSubject} from 'rxjs';
import {EformDateFnsDateAdapter} from 'src/app/common/modules/eform-date-adapter/eform-mat-datefns-date-adapter';
import {detectChanges} from '../../../../testing/detect-changes';
import {AdhocPeriodValue} from '../../adhoc-period.util';
import {AdhocPeriodFilterComponent} from './adhoc-period-filter.component';

describe('AdhocPeriodFilterComponent', () => {
  let fixture: ComponentFixture<AdhocPeriodFilterComponent>;
  let emitted: AdhocPeriodValue[];

  const el = (): HTMLElement => fixture.nativeElement;
  const chip = (p: string): HTMLButtonElement => el().querySelector(`#adhocPeriod-${p}`);
  const input = (id: string): HTMLInputElement => el().querySelector(`#${id}`);

  function render(value: AdhocPeriodValue = {period: '90', periodFrom: null, periodTo: null}, today = '2026-12-08'): void {
    TestBed.configureTestingModule({
      imports: [AdhocPeriodFilterComponent, NoopAnimationsModule, TranslateModule.forRoot()],
      providers: [
        // What the host app provides: its date-fns adapter, the locale as a subject.
        {provide: DateAdapter, useClass: EformDateFnsDateAdapter},
        {provide: MAT_DATE_LOCALE, useValue: new BehaviorSubject(da)},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', {
      '90 days': '90 dage',
      Period: 'Periode',
      'Period by archive date': 'Periode efter arkiveringsdato',
      'Active period': 'Aktiv periode',
      '{{from}} to {{to}} inclusive of both days': '{{from}} — {{to}} (inkl. begge dage).',
    });
    translate.use('da');
    fixture = TestBed.createComponent(AdhocPeriodFilterComponent);
    emitted = [];
    fixture.componentInstance.valueChange.subscribe((v) => emitted.push(v));
    fixture.componentRef.setInput('value', value);
    fixture.componentRef.setInput('today', today);
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  it('rendersSixChips_90Selected', () => {
    render();

    const chips = Array.from(el().querySelectorAll('#adhocPeriodFilter .chip-row button.chip'));
    expect(chips.map((c) => c.id)).toEqual(
      ['adhocPeriod-30', 'adhocPeriod-60', 'adhocPeriod-90', 'adhocPeriod-6m', 'adhocPeriod-12m', 'adhocPeriod-custom']);
    expect(chip('90').classList).toContain('chip-selected');
    expect(chip('90').getAttribute('aria-pressed')).toBe('true');
    expect(chip('90').textContent.trim()).toBe('90 dage');
    expect(chip('30').classList).not.toContain('chip-selected');
    expect(chip('30').getAttribute('aria-pressed')).toBe('false');
    expect(el().querySelector('#adhocPeriodFilter').getAttribute('role')).toBe('group');
  });

  it('clickingAPreset_emitsIt', () => {
    render();
    chip('30').click();
    expect(emitted).toEqual([{period: '30', periodFrom: null, periodTo: null}]);
  });

  it('clickingTheSelectedPreset_emitsNothing', () => {
    render();
    chip('90').click();
    expect(emitted).toEqual([]);
  });

  it('custom_keepsTheShownRange', () => {
    render();
    chip('custom').click();
    expect(emitted).toEqual([{period: 'custom', periodFrom: '2026-09-10', periodTo: '2026-12-08'}]);
  });

  it('editingFrom_switchesToCustom', () => {
    render();
    fixture.componentInstance.onFrom(new Date(2026, 10, 1));
    expect(emitted).toEqual([{period: 'custom', periodFrom: '2026-11-01', periodTo: '2026-12-08'}]);

    fixture.componentInstance.onTo(new Date(2026, 10, 20));
    expect(emitted[1]).toEqual({period: 'custom', periodFrom: '2026-09-10', periodTo: '2026-11-20'});

    fixture.componentInstance.onTo(null);
    expect(emitted[2]).toEqual({period: 'custom', periodFrom: '2026-09-10', periodTo: null});
  });

  it('dateFields_showTheResolvedRange', async () => {
    render();
    await fixture.whenStable();
    expect(input('adhocPeriodFrom').value).toBe('10.09.2026');
    expect(input('adhocPeriodTo').value).toBe('08.12.2026');
  });

  it('activeLine_namesTheRange', () => {
    render();
    const line = el().querySelector('#adhocPeriodActive');
    expect(line.getAttribute('aria-live')).toBe('polite');
    expect(line.textContent.trim()).toBe('Aktiv periode: 10.09.2026 — 08.12.2026 (inkl. begge dage).');
  });

  it('names the archive date on Arkiverede', () => {
    render();
    expect(el().querySelector('#adhocPeriodLabel').textContent.trim()).toBe('Periode');
    fixture.componentRef.setInput('archived', true);
    detectChanges(fixture);
    expect(el().querySelector('#adhocPeriodLabel').textContent.trim()).toBe('Periode efter arkiveringsdato');
    expect(el().querySelector('#adhocPeriodFilter').getAttribute('aria-label')).toBe('Periode efter arkiveringsdato');
  });

  it('follows a new value from the container', () => {
    render();
    fixture.componentRef.setInput('value', {period: 'custom', periodFrom: '2026-01-01', periodTo: '2026-01-31'});
    detectChanges(fixture);
    expect(chip('custom').classList).toContain('chip-selected');
    expect(el().querySelector('#adhocPeriodActive').textContent).toContain('01.01.2026 — 31.01.2026');
  });
});
