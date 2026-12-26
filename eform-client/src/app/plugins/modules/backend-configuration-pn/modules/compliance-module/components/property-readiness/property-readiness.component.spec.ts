import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {PropertyReadinessKey, PropertyReadinessModel} from '../../models/compliance-property-readiness.models';
import {CompliancePropertyReadinessComponent} from './property-readiness.component';

const KEYS: PropertyReadinessKey[] = ['masterData', 'areas', 'workers', 'miljoeteam', 'controls'];

function readiness(okKeys: PropertyReadinessKey[]): PropertyReadinessModel {
  const items = KEYS.map(key => ({key, ok: okKeys.includes(key)}));
  return {items, readyCount: items.filter(i => i.ok).length, readyTotal: items.length, miljoeteamTagId: null};
}

describe('CompliancePropertyReadinessComponent', () => {
  let fixture: ComponentFixture<CompliancePropertyReadinessComponent>;
  let acted: PropertyReadinessKey[];

  beforeEach(() => {
    acted = [];
    TestBed.configureTestingModule({imports: [CompliancePropertyReadinessComponent, TranslateModule.forRoot()]});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  function render(model: PropertyReadinessModel): HTMLElement {
    fixture = TestBed.createComponent(CompliancePropertyReadinessComponent);
    fixture.componentRef.setInput('readiness', model);
    fixture.componentInstance.act.subscribe(key => acted.push(key));
    detectChanges(fixture);
    return fixture.nativeElement as HTMLElement;
  }

  const text = (el: HTMLElement, selector: string) =>
    el.querySelector(selector)?.textContent?.replace(/\s+/g, ' ').trim() ?? null;

  it('starts open while something is missing, with a button on each missing item only', () => {
    const el = render(readiness(['masterData', 'controls']));

    expect(text(el, '#compliancePropertyReadinessTitle')).toBe('Klar til drift: 2 af 5');
    expect(el.querySelector('#compliancePropertyReadinessToggle')?.getAttribute('aria-expanded')).toBe('true');
    expect(Array.from(el.querySelectorAll('.compliancePropertyReadinessLabel')).map(x => x.textContent?.trim()))
      .toEqual(['Stamdata (adresse, CHR, CVR)', 'Stalde og områder', 'Medarbejdere med adgang',
        'Mindst én fra Miljøteam', 'Kontroller sat op (Compliance)']);
    expect(Array.from(el.querySelectorAll('[id^="compliancePropertyReadinessAction-"]')).map(b => b.textContent?.trim()))
      .toEqual(['Sæt op i Opsætning ejendomme', 'Giv adgang', 'Vælg fra Miljøteam']);
    const bar = el.querySelector<HTMLProgressElement>('#compliancePropertyReadinessBar')!;
    expect([bar.value, bar.max]).toEqual([2, 5]);
  });

  it('emits the item of a pressed button', () => {
    const el = render(readiness([]));

    el.querySelector<HTMLButtonElement>('#compliancePropertyReadinessAction-miljoeteam')!.click();
    el.querySelector<HTMLButtonElement>('#compliancePropertyReadinessAction-masterData')!.click();

    expect(acted).toEqual(['miljoeteam', 'masterData']);
  });

  it('starts closed when all is there, and the header opens it', () => {
    const el = render(readiness(KEYS));

    expect(text(el, '#compliancePropertyReadinessTitle')).toBe('Klar til drift: 5 af 5');
    expect(el.querySelector('#compliancePropertyReadinessItems')).toBeNull();

    el.querySelector<HTMLButtonElement>('#compliancePropertyReadinessToggle')!.click();
    detectChanges(fixture);
    expect(el.querySelectorAll('.compliancePropertyReadinessItem').length).toBe(5);
    expect(el.querySelectorAll('[id^="compliancePropertyReadinessAction-"]').length).toBe(0);
  });

  it('keeps the user\'s choice when a save reads it again', () => {
    const el = render(readiness([]));
    el.querySelector<HTMLButtonElement>('#compliancePropertyReadinessToggle')!.click();
    detectChanges(fixture);

    fixture.componentRef.setInput('readiness', readiness(['masterData']));
    detectChanges(fixture);

    expect(el.querySelector('#compliancePropertyReadinessItems')).toBeNull();
    expect(text(el, '#compliancePropertyReadinessTitle')).toBe('Klar til drift: 1 af 5');
  });
});
