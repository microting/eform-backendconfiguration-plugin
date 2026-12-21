import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Observable, of} from 'rxjs';
import {detectChanges} from '../../../../testing/detect-changes';
import {SharedCalendarModel, SharedCalendarRange} from '../../shared-calendar.models';
import {SharedCalendarPublicResult, SharedCalendarPublicService} from '../../shared-calendar-public.service';
import {SharedCalendarPublicPageComponent} from './shared-calendar-public-page.component';

const CODE = 'AbCdEfGhIjKlMnOpQrStUvWxYz0123456789-_abcde';
const DEAD = 'Linket virker ikke.';

function answer(range: SharedCalendarRange): SharedCalendarModel {
  return {
    property: 'Ejendom A',
    sets: [{key: 1, name: 'Miljøtilsyn'}],
    generatedAt: '2026-12-19T08:14:00Z',
    from: range.from,
    to: range.to,
    entries: [{
      date: '2026-12-03', set: 1, group: 'Kontrolplan', control: 'Vandsystem', place: 'Stald 2', state: 'done',
      doneOn: '2026-12-03',
    }],
  };
}

describe('SharedCalendarPublicPageComponent', () => {
  let fixture: ComponentFixture<SharedCalendarPublicPageComponent>;
  let get: ReturnType<typeof vi.fn<(code: string, from: string, to: string) => Observable<SharedCalendarPublicResult>>>;

  const el = (): HTMLElement => fixture.nativeElement;
  const text = (): string => el().textContent!.replace(/\s+/g, ' ');

  function open(hash: string): void {
    history.replaceState(null, '', `/p/kalender${hash}`);
    fixture = TestBed.createComponent(SharedCalendarPublicPageComponent);
    detectChanges(fixture);
    detectChanges(fixture);
  }

  beforeEach(() => {
    vi.useFakeTimers({toFake: ['Date']});
    vi.setSystemTime(new Date(2026, 11, 19, 10, 0));
    get = vi.fn((_code: string, from: string, to: string) =>
      of<SharedCalendarPublicResult>({calendar: answer({from, to}), language: 'da'}));
    TestBed.configureTestingModule({
      imports: [SharedCalendarPublicPageComponent, TranslateModule.forRoot()],
      providers: [{provide: SharedCalendarPublicService, useValue: {get}}],
    });
  });

  afterEach(() => {
    fixture?.destroy();
    history.replaceState(null, '', '/');
    vi.useRealTimers();
  });

  it('reads the code from the fragment and shows the calendar in the language of the answer', () => {
    get.mockImplementation((_code, from, to) => of({calendar: answer({from, to}), language: 'en-US'}));
    open(`#${CODE}`);

    expect(get.mock.calls).toEqual([[CODE, '2026-11-30', '2027-01-10']]);
    expect(el().querySelector('#sharedCalendarProperty')!.textContent!.trim()).toBe('Ejendom A');
    expect(el().querySelector('.shared-calendar-day[data-date="2026-12-03"]')!.textContent).toContain('Vandsystem');
    expect(TestBed.inject(TranslateService).getCurrentLang()).toBe('en-US');
    expect(el().querySelector('#sharedCalendarLegend')!.textContent).toContain('Legend');
    expect(text()).not.toContain(DEAD);
  });

  it('shows "Linket virker ikke" without a request when the fragment is missing or malformed', () => {
    for (const hash of ['', '#', `#${CODE.slice(1)}`, `#${CODE}x`, `#${CODE.slice(1)}!`, `#${CODE.slice(1)}=`,
      `#${encodeURIComponent(CODE.slice(1) + '/')}`]) {
      open(hash);

      expect(get).not.toHaveBeenCalled();
      const dead = el().querySelector('#sharedCalendarPublicDead')!;
      expect(dead.textContent).toContain(DEAD);
      expect(dead.textContent).toContain(
        'Linket er ufuldstændigt eller er blevet stoppet. Bed om et nyt link fra ejendommen.');
      expect(el().querySelector('#sharedCalendar')).toBeNull();
      expect(TestBed.inject(TranslateService).getCurrentLang()).toBe('da');
      fixture.destroy();
    }
  });

  it('replaces a loaded calendar with "Linket virker ikke" on a 404 after navigation', () => {
    open(`#${CODE}`);
    expect(el().querySelector('#sharedCalendarProperty')).not.toBeNull();

    get.mockReturnValue(of({status: 404}));
    (el().querySelector('#sharedCalendarNextBtn') as HTMLButtonElement).click();
    detectChanges(fixture);

    expect(get.mock.calls.at(-1)).toEqual([CODE, '2026-12-28', '2027-02-07']);
    expect(el().querySelector('#sharedCalendar')).toBeNull();
    expect(el().querySelector('#sharedCalendarPublicDead')!.textContent).toContain(DEAD);
    expect(text()).not.toContain('Vandsystem');
  });

  it('shows "For mange forsøg. Prøv igen om lidt." on a 429', () => {
    get.mockReturnValue(of({status: 429}));
    open(`#${CODE}`);

    expect(el().querySelector('#sharedCalendarPublicTooMany')!.textContent!.trim())
      .toBe('For mange forsøg. Prøv igen om lidt.');
    expect(text()).not.toContain(DEAD);
    // The page stays, so the next navigation asks again.
    expect(el().querySelector('#sharedCalendarTodayBtn')).not.toBeNull();
  });

  it('adds the robots and referrer meta tags and removes them on destroy', () => {
    const tag = (name: string): string[] =>
      Array.from(document.head.querySelectorAll(`meta[name="${name}"]`)).map(m => m.getAttribute('content')!);
    open(`#${CODE}`);

    expect(tag('robots')).toEqual(['noindex']);
    expect(tag('referrer')).toEqual(['no-referrer']);

    fixture.destroy();

    expect(tag('robots')).toEqual([]);
    expect(tag('referrer')).toEqual([]);
  });
});
