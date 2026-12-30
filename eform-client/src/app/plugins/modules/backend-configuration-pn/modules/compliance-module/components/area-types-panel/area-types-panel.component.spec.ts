import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Subject, of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {AreaTypeModel} from '../../models/compliance-area-types.models';
import {LocationModule, PropertyLocationKind} from '../../models/compliance-locations.models';
import {ComplianceAreaTypesService} from '../../services/compliance-area-types.service';
import {AREA_TYPE_SAVED_MS, ComplianceAreaTypesPanelComponent} from './area-types-panel.component';

const C = LocationModule.Compliance;
const T = LocationModule.TailBite;
const STABLE = PropertyLocationKind.Stable;
const ROOM = PropertyLocationKind.Room;
const OUTDOOR = PropertyLocationKind.Outdoor;
const SWATCH = 'compliance-area-types__swatch';
const SELECTED = 'compliance-area-types__swatch--selected';

function type(id: number, name: string, kind: PropertyLocationKind, extra: Partial<AreaTypeModel> = {}): AreaTypeModel {
  return {id, name, kind, color: null, sortOrder: 0, modules: [C], closedAt: null, propertyCount: 0, ...extra};
}

const DUPLICATE = 'Der findes allerede en type med det navn.';

describe('ComplianceAreaTypesPanelComponent', () => {
  let fixture: ComponentFixture<ComplianceAreaTypesPanelComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let types: AreaTypeModel[];

  beforeEach(() => {
    types = [
      type(1, 'Slagtesvinestald', STABLE, {sortOrder: 2, modules: [C, T], propertyCount: 3}),
      type(2, 'Farestald', STABLE, {sortOrder: 1, color: '#5ba8ff'}),
      type(3, 'Klimarum', ROOM, {sortOrder: 1}),
      type(4, 'Gyllebeholder', OUTDOOR, {sortOrder: 1, propertyCount: 1}),
      type(5, 'Aaa-stald', STABLE, {sortOrder: 2}),
    ];
    const ok = () => of({success: true, message: ''});
    service = {
      list: vi.fn(() => of({success: true, message: '', model: structuredClone(types)})),
      create: vi.fn(() => of({success: true, message: '', model: 20})),
      update: vi.fn(ok),
      close: vi.fn(ok),
      reopen: vi.fn(ok),
      usage: vi.fn(() => of({success: true, message: '', model: {typeCount: 5, propertyCount: 3}})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceAreaTypesPanelComponent, TranslateModule.forRoot()],
      providers: [{provide: ComplianceAreaTypesService, useValue: service}],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceAreaTypesPanelComponent);
    detectChanges(fixture);
    await settle();
  }

  async function settle(): Promise<void> {
    await fixture.whenStable();
    detectChanges(fixture);
    await fixture.whenStable();
  }

  const q = <E extends HTMLElement>(selector: string): E | null => fixture.nativeElement.querySelector(selector);
  const all = (selector: string, root: ParentNode = fixture.nativeElement) =>
    Array.from(root.querySelectorAll(selector)) as HTMLElement[];
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const section = (kind: PropertyLocationKind) => q(`#complianceAreaTypes-${kind}`)!;
  const rowIds = (kind: PropertyLocationKind) =>
    all('[data-area-type-id]', section(kind)).map(r => Number(r.dataset.areaTypeId));

  function click(selector: string): void {
    q<HTMLElement>(selector)!.click();
    detectChanges(fixture);
  }

  function typeText(selector: string, value: string): void {
    const input = q<HTMLInputElement>(selector)!;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    detectChanges(fixture);
  }

  function key(selector: string, name: string): void {
    q<HTMLElement>(selector)!.dispatchEvent(new KeyboardEvent('keydown', {key: name}));
    detectChanges(fixture);
  }

  it('lists the types in sections Stalde, Rum and Udendørs, each with one header row: Compliance and Halebid', async () => {
      await render();

      expect(service.list).toHaveBeenCalledTimes(1);
      expect(all('[id^="complianceAreaTypes-"]').map(s => s.id))
        .toEqual([`complianceAreaTypes-${STABLE}`, `complianceAreaTypes-${ROOM}`, `complianceAreaTypes-${OUTDOOR}`]);
      expect([STABLE, ROOM, OUTDOOR].map(k => section(k).querySelector('h3')!.textContent!.trim()))
        .toEqual(['Stalde', 'Rum', 'Udendørs']);
      // By sortOrder, then name.
      expect(rowIds(STABLE)).toEqual([2, 5, 1]);
      expect(rowIds(ROOM)).toEqual([3]);
      expect(rowIds(OUTDOOR)).toEqual([4]);

      // The header text without its icon's ligature.
      const columns = (kind: PropertyLocationKind) => all('.area-type-module-header', section(kind))
        .map(th => {
          const copy = th.cloneNode(true) as HTMLElement;
          copy.querySelectorAll('mat-icon').forEach(icon => icon.remove());
          return copy.textContent!.trim();
        });
      expect([STABLE, ROOM, OUTDOOR].map(k => all('thead tr', section(k)).length)).toEqual([1, 1, 1]);
      expect(columns(STABLE)).toEqual(['Compliance', 'Halebid']);
      expect(columns(ROOM)).toEqual(['Compliance', 'Halebid']);
      expect(columns(OUTDOOR)).toEqual(['Compliance', 'Halebid']);

      expect(q<HTMLInputElement>('#complianceAreaTypeName-1')!.value).toBe('Slagtesvinestald');
      expect(q<HTMLInputElement>(`#complianceAreaTypeModule-1-${C}`)!.checked).toBe(true);
      expect(q<HTMLInputElement>(`#complianceAreaTypeModule-1-${T}`)!.checked).toBe(true);
      expect(q<HTMLInputElement>(`#complianceAreaTypeModule-2-${T}`)!.checked).toBe(false);
      expect(q(`#complianceAreaTypeModule-3-${T}`)).toBeNull();
      expect(q<HTMLInputElement>(`#complianceAreaTypeNewName-${STABLE}`)!.placeholder).toBe('Nyt navn, fx Kalvehytte');
      expect(text(`#complianceAreaTypeAdd-${STABLE} > span`)).toBe('Tilføj');
      expect(text('#complianceAreaTypeClose-1 > span')).toBe('Afslut');
      // No closed type: no "Afsluttede" under any table, and no "Slet" anywhere (René, 30.12.2026).
      expect(q('details.compliance-area-types__closed')).toBeNull();
      expect(q('[id^="complianceAreaTypeDelete-"]')).toBeNull();
    });

  it('shows the colour chips only for Stald and saves a chip as {color: "#d04d4d"}', async () => {
    await render();

    const chips = all('[id^="complianceAreaTypeColor-2-"]');
    expect(chips.map(c => c.id)).toEqual([
      ...[0, 1, 2, 3, 4, 5, 6, 7].map(i => `complianceAreaTypeColor-2-${i}`), 'complianceAreaTypeColor-2-none',
    ]);
    expect(chips.every(c => c.classList.contains(SWATCH))).toBe(true);
    expect(chips.filter(c => c.classList.contains(SELECTED)).map(c => c.id)).toEqual(['complianceAreaTypeColor-2-1']);
    expect(q<HTMLElement>('#complianceAreaTypeColor-2-0')!.style.background).not.toBe('');
    expect(all('[id^="complianceAreaTypeColor-1-"]').filter(c => c.classList.contains(SELECTED)).map(c => c.id))
      .toEqual(['complianceAreaTypeColor-1-none']);
    expect(q('#complianceAreaTypeColor-1-none')!.getAttribute('title')).toBe('Ingen farve');
    expect(q('#complianceAreaTypeColor-1-none')!.getAttribute('aria-label')).toBe('Ingen farve');
    expect(all('[id^="complianceAreaTypeColor-3-"]')).toEqual([]);
    expect(all('[id^="complianceAreaTypeColor-4-"]')).toEqual([]);

    click('#complianceAreaTypeColor-1-0');
    expect(service.update).toHaveBeenCalledWith(1, {name: 'Slagtesvinestald', color: '#d04d4d', modules: [C, T], sortOrder: 2});
    expect(service.list).toHaveBeenCalledTimes(2);

    // The chip already chosen sends nothing; "none" sends null.
    click('#complianceAreaTypeColor-2-1');
    expect(service.update).toHaveBeenCalledTimes(1);
    click('#complianceAreaTypeColor-2-none');
    expect(service.update).toHaveBeenLastCalledWith(2, expect.objectContaining({color: null}));
  });

  // R2 changed what a new type starts with: its kind's "Standard for nye" and, on a stable, the first free colour
  // (was {color: null, modules: [Compliance]} for every kind).
  it('adds "Kalvehytte" under Stald as {name, kind: Stable, color: first free, modules: [Compliance, Halebid]}', async () => {
    await render();

    typeText(`#complianceAreaTypeNewName-${STABLE}`, '  Kalvehytte ');
    click(`#complianceAreaTypeAdd-${STABLE}`);
    // Farestald has #5ba8ff; #d04d4d is the first colour no type has.
    expect(service.create).toHaveBeenCalledWith({name: 'Kalvehytte', kind: STABLE, color: '#d04d4d', modules: [C, T]});
    expect(service.list).toHaveBeenCalledTimes(2);
    await settle();
    expect(q<HTMLInputElement>(`#complianceAreaTypeNewName-${STABLE}`)!.value).toBe('');
    // Skallen: what was added, next to Tilføj.
    expect(text(`#complianceAreaTypeAddMessage-${STABLE}`))
      .toBe('Kalvehytte er tilføjet og kan nu vælges på ejendommene.');
    expect(q(`#complianceAreaTypeAddMessage-${STABLE}`)!.classList).toContain('compliance-area-types__msg--added');

    typeText(`#complianceAreaTypeNewName-${ROOM}`, 'Mellemgang');
    key(`#complianceAreaTypeNewName-${ROOM}`, 'Enter');
    expect(service.create).toHaveBeenLastCalledWith({name: 'Mellemgang', kind: ROOM, color: null, modules: [C]});
  });

  it('keeps Tilføj enabled: an empty name says "Skriv et navn.", a taken one "Findes allerede", and nothing is sent',
    async () => {
      types.push(type(6, 'Kalve-hytte', STABLE, {closedAt: '2026-12-01T12:00:00Z'}));
      await render();
      const message = () => text(`#complianceAreaTypeAddMessage-${STABLE}`);

      expect(q<HTMLButtonElement>(`#complianceAreaTypeAdd-${STABLE}`)!.disabled).toBe(false);
      click(`#complianceAreaTypeAdd-${STABLE}`);
      expect(message()).toBe('Skriv et navn.');
      expect(q(`#complianceAreaTypeAddMessage-${STABLE}`)!.classList).toContain('compliance-area-types__msg--error');

      // Compared as Skallen: case, spaces and "-" do not count, and every kind is searched.
      typeText(`#complianceAreaTypeNewName-${STABLE}`, 'klima rum');
      click(`#complianceAreaTypeAdd-${STABLE}`);
      expect(message()).toBe('Findes allerede: Klimarum');

      typeText(`#complianceAreaTypeNewName-${STABLE}`, 'Kalvehytte');
      key(`#complianceAreaTypeNewName-${STABLE}`, 'Enter');
      expect(message()).toBe('Findes allerede: Kalve-hytte (afsluttet – genåbn den)');
      expect(service.create).not.toHaveBeenCalled();
      // One message at a time: another section's add clears it.
      click(`#complianceAreaTypeAdd-${ROOM}`);
      expect(q(`#complianceAreaTypeAddMessage-${STABLE}`)).toBeNull();
      expect(text(`#complianceAreaTypeAddMessage-${ROOM}`)).toBe('Skriv et navn.');
    });

  it('ticks Halebid as a default and sends the whole module list', async () => {
    await render();
    click(`#complianceAreaTypeModule-2-${T}`);
    expect(service.update).toHaveBeenCalledWith(2, {name: 'Farestald', color: '#5ba8ff', modules: [C, T], sortOrder: 1});

    click(`#complianceAreaTypeModule-1-${C}`);
    expect(service.update).toHaveBeenLastCalledWith(1, expect.objectContaining({modules: [T]}));
  });

  it('renames on Enter and does not send an unchanged name', async () => {
    await render();

    key('#complianceAreaTypeName-3', 'Enter');
    q('#complianceAreaTypeName-3')!.dispatchEvent(new Event('blur'));
    expect(service.update).not.toHaveBeenCalled();

    q<HTMLInputElement>('#complianceAreaTypeName-3')!.value = ' Klimarum 2 ';
    key('#complianceAreaTypeName-3', 'Enter');
    expect(service.update).toHaveBeenCalledWith(3, {name: 'Klimarum 2', color: null, modules: [C], sortOrder: 1});

    q<HTMLInputElement>('#complianceAreaTypeName-4')!.value = 'Gyllebeholder Nord';
    q('#complianceAreaTypeName-4')!.dispatchEvent(new Event('blur'));
    detectChanges(fixture);
    expect(service.update).toHaveBeenLastCalledWith(4, expect.objectContaining({name: 'Gyllebeholder Nord'}));

    // An emptied name is not sent; the field shows the name again.
    q<HTMLInputElement>('#complianceAreaTypeName-1')!.value = '  ';
    key('#complianceAreaTypeName-1', 'Enter');
    expect(service.update).toHaveBeenCalledTimes(2);
    expect(q<HTMLInputElement>('#complianceAreaTypeName-1')!.value).toBe('Slagtesvinestald');
  });

  it('shows the property count; only "Afslut" is offered, also on a type no property uses', async () => {
    await render();

    expect(text('[data-area-type-id="1"] .area-type-count')).toBe('3');
    expect(text('[data-area-type-id="4"] .area-type-count')).toBe('1');
    expect(text('[data-area-type-id="3"] .area-type-count')).toBe('0');
    expect(all('[data-area-type-id="3"] button').map(b => b.id)).toEqual(['complianceAreaTypeClose-3']);
  });

  it('closes with "Afslut", and lists the type under its own category\'s "Afsluttede (1)" with "Genåbn"', async () => {
    await render();

    service.list.mockReturnValue(of({success: true, message: '', model: types.map(t => t.id === 1
      ? {...t, closedAt: '2026-12-21T12:00:00Z'} : t)}));
    click('#complianceAreaTypeClose-1');
    expect(service.close).toHaveBeenCalledWith(1);
    await settle();

    expect(rowIds(STABLE)).toEqual([2, 5]);
    const foldOut = q<HTMLDetailsElement>(`#complianceAreaTypesClosed-${STABLE}`)!;
    // Under the Stalde table, folded in, and none under Rum and Udendørs.
    expect(section(STABLE).contains(foldOut)).toBe(true);
    expect(foldOut.previousElementSibling!.classList.contains('table-scroll')).toBe(true);
    expect(foldOut.open).toBe(false);
    expect(text(`#complianceAreaTypesClosedToggle-${STABLE}`)).toBe('Afsluttede (1)');
    expect(q(`#complianceAreaTypesClosed-${ROOM}`)).toBeNull();
    expect(q(`#complianceAreaTypesClosed-${OUTDOOR}`)).toBeNull();
    // One line: the dot, the name, "afsluttet dd-mm-åååå" and Genåbn; no "Slet".
    const line = q('[data-closed-area-type-id="1"]')!;
    expect(text('[data-closed-area-type-id="1"] b')).toBe('Slagtesvinestald');
    expect(text('[data-closed-area-type-id="1"] .compliance-area-types__lille')).toBe('afsluttet 21-12-2026');
    expect(line.querySelector('.area-type-dot')).not.toBeNull();
    expect(text('#complianceAreaTypeReopen-1 > span')).toBe('Genåbn');
    expect(all('button', line).map(b => b.id)).toEqual(['complianceAreaTypeReopen-1']);

    click('#complianceAreaTypeReopen-1');
    expect(service.reopen).toHaveBeenCalledWith(1);
  });

  it('gives each category with a closed type its own "Afsluttede (n)", sorted as the table', async () => {
    types[2].closedAt = '2026-12-20T12:00:00Z';
    types[1].closedAt = '2026-12-19T12:00:00Z';
    types[4].closedAt = '2026-12-18T12:00:00Z';
    await render();

    expect(all('details.compliance-area-types__closed').map(d => d.id))
      .toEqual([`complianceAreaTypesClosed-${STABLE}`, `complianceAreaTypesClosed-${ROOM}`]);
    expect(text(`#complianceAreaTypesClosedToggle-${STABLE}`)).toBe('Afsluttede (2)');
    expect(text(`#complianceAreaTypesClosedToggle-${ROOM}`)).toBe('Afsluttede (1)');
    expect(all('[data-closed-area-type-id]', q(`#complianceAreaTypesClosed-${STABLE}`)!)
      .map(r => Number(r.dataset.closedAreaTypeId))).toEqual([2, 5]);
    expect(rowIds(STABLE)).toEqual([1]);
    expect(rowIds(ROOM)).toEqual([]);
  });

  it('shows "Gemt – slår igennem alle steder" under a saved rename for 2 s', async () => {
    await render();
    vi.useFakeTimers();
    try {
      q<HTMLInputElement>('#complianceAreaTypeName-3')!.value = 'Klimarum 2';
      key('#complianceAreaTypeName-3', 'Enter');
      expect(service.update).toHaveBeenCalledTimes(1);
      const saved = q('#complianceAreaTypeSaved-3')!;
      expect(saved.closest('td')!.contains(q('#complianceAreaTypeName-3'))).toBe(true);
      expect(saved.getAttribute('role')).toBe('status');
      expect(text('#complianceAreaTypeSaved-3 mat-icon')).toBe('check');
      expect(text('#complianceAreaTypeSaved-3')).toBe('check Gemt – slår igennem alle steder');

      vi.advanceTimersByTime(AREA_TYPE_SAVED_MS - 1);
      detectChanges(fixture);
      expect(q('#complianceAreaTypeSaved-3')).not.toBeNull();
      vi.advanceTimersByTime(1);
      detectChanges(fixture);
      expect(q('#complianceAreaTypeSaved-3')).toBeNull();
    } finally {
      vi.useRealTimers();
    }
  });

  it('shows no "Gemt" when the rename is refused', async () => {
    service.update.mockReturnValueOnce(of({success: false, message: DUPLICATE}));
    await render();

    q<HTMLInputElement>('#complianceAreaTypeName-3')!.value = 'Farestald';
    key('#complianceAreaTypeName-3', 'Enter');
    expect(q('#complianceAreaTypeSaved-3')).toBeNull();
    expect(text('#complianceAreaTypesError')).toBe(DUPLICATE);
  });

  it('shows the server\'s refusal "Der findes allerede en type med det navn."', async () => {
    service.update.mockReturnValueOnce(of({success: false, message: DUPLICATE}));
    await render();

    q<HTMLInputElement>('#complianceAreaTypeName-3')!.value = 'Farestald';
    key('#complianceAreaTypeName-3', 'Enter');
    expect(service.update).toHaveBeenCalledTimes(1);
    expect(q('div.alert#complianceAreaTypesError')!.textContent!.trim()).toBe(DUPLICATE);
    // The field shows the name the type still has.
    expect(q<HTMLInputElement>('#complianceAreaTypeName-3')!.value).toBe('Klimarum');

    // A name the panel does not know (another user's new type): the server's refusal.
    service.create.mockReturnValueOnce(of({success: false, message: DUPLICATE}));
    typeText(`#complianceAreaTypeNewName-${STABLE}`, 'Kalvehytte');
    click(`#complianceAreaTypeAdd-${STABLE}`);
    expect(text('#complianceAreaTypesError')).toBe(DUPLICATE);
    expect(q(`#complianceAreaTypeAddMessage-${STABLE}`)).toBeNull();
    // A refused add keeps what was typed.
    expect(q<HTMLInputElement>(`#complianceAreaTypeNewName-${STABLE}`)!.value).toBe('Kalvehytte');
  });

  it('sends one request while busy', async () => {
    const pending = new Subject<{success: boolean; message: string}>();
    service.update.mockReturnValueOnce(pending);
    await render();

    click(`#complianceAreaTypeModule-2-${T}`);
    click(`#complianceAreaTypeModule-2-${T}`);
    click('#complianceAreaTypeColor-1-0');
    click('#complianceAreaTypeClose-3');
    expect(service.update).toHaveBeenCalledTimes(1);
    expect(service.close).not.toHaveBeenCalled();

    pending.next({success: true, message: ''});
    pending.complete();
    detectChanges(fixture);
    click('#complianceAreaTypeClose-3');
    expect(service.close).toHaveBeenCalledTimes(1);
  });

  it('sends a rename made while another change is on its way once that change is over, and keeps what was typed',
    async () => {
      const pending = new Subject<{success: boolean; message: string}>();
      service.close.mockReturnValueOnce(pending);
      await render();

      click('#complianceAreaTypeClose-1');
      const input = q<HTMLInputElement>('#complianceAreaTypeName-3')!;
      expect(input.disabled).toBe(false);
      input.value = 'Klimarum 2';
      input.dispatchEvent(new Event('blur'));
      detectChanges(fixture);
      expect(service.update).not.toHaveBeenCalled();
      expect(input.value).toBe('Klimarum 2');

      pending.next({success: true, message: ''});
      pending.complete();
      detectChanges(fixture);
      expect(service.update).toHaveBeenCalledWith(3, {name: 'Klimarum 2', color: null, modules: [C], sortOrder: 1});
      expect(q<HTMLInputElement>('#complianceAreaTypeName-3')!.value).toBe('Klimarum 2');
    });

  it('keeps the controls enabled while a rename saved on blur runs, and sends the click that followed it after it',
    async () => {
      const pending = new Subject<{success: boolean; message: string}>();
      service.update.mockReturnValueOnce(pending);
      await render();

      q<HTMLInputElement>('#complianceAreaTypeName-3')!.value = 'Klimarum 2';
      q('#complianceAreaTypeName-3')!.dispatchEvent(new Event('blur'));
      detectChanges(fixture);
      expect(service.update).toHaveBeenCalledTimes(1);
      expect(q<HTMLButtonElement>('#complianceAreaTypeClose-3')!.disabled).toBe(false);
      expect(q<HTMLInputElement>(`#complianceAreaTypeModule-2-${T}`)!.disabled).toBe(false);

      click('#complianceAreaTypeClose-3');
      click(`#complianceAreaTypeModule-2-${T}`);
      expect(service.close).not.toHaveBeenCalled();
      expect(service.update).toHaveBeenCalledTimes(1);

      pending.next({success: true, message: ''});
      pending.complete();
      detectChanges(fixture);
      expect(service.close).toHaveBeenCalledWith(3);
      expect(service.update).toHaveBeenCalledTimes(2);
      expect(service.update).toHaveBeenLastCalledWith(2, {name: 'Farestald', color: '#5ba8ff', modules: [C, T], sortOrder: 1});
      expect(service.close.mock.invocationCallOrder[0]).toBeLessThan(service.update.mock.invocationCallOrder[1]);
    });

  it('sends the saved name with a later change when the list could not be read again after the rename', async () => {
    await render();

    service.list.mockReturnValueOnce(throwError(() => new Error('network')));
    q<HTMLInputElement>('#complianceAreaTypeName-2')!.value = 'Farestald 2';
    key('#complianceAreaTypeName-2', 'Enter');
    expect(service.update).toHaveBeenCalledWith(2, {name: 'Farestald 2', color: '#5ba8ff', modules: [C], sortOrder: 1});
    expect(service.list).toHaveBeenCalledTimes(2);

    click('#complianceAreaTypeColor-2-0');
    expect(service.update).toHaveBeenLastCalledWith(2, {name: 'Farestald 2', color: '#d04d4d', modules: [C], sortOrder: 1});
  });

  it('sends one PUT for a rename on Enter followed by blur before the PUT answers', async () => {
    const pending = new Subject<{success: boolean; message: string}>();
    service.update.mockReturnValueOnce(pending);
    await render();

    q<HTMLInputElement>('#complianceAreaTypeName-3')!.value = 'Klimarum 2';
    key('#complianceAreaTypeName-3', 'Enter');
    q('#complianceAreaTypeName-3')!.dispatchEvent(new Event('blur'));
    detectChanges(fixture);

    types[2].name = 'Klimarum 2';
    pending.next({success: true, message: ''});
    pending.complete();
    detectChanges(fixture);
    q('#complianceAreaTypeName-3')!.dispatchEvent(new Event('blur'));
    detectChanges(fixture);
    expect(service.update).toHaveBeenCalledTimes(1);
    expect(service.update).toHaveBeenCalledWith(3, {name: 'Klimarum 2', color: null, modules: [C], sortOrder: 1});
  });

  it('queues a double click on "Afslut" once, and passes over a queued rename the type already has when it is sent',
    async () => {
      const pending = new Subject<{success: boolean; message: string}>();
      service.update.mockReturnValueOnce(pending);
      await render();

      q<HTMLInputElement>('#complianceAreaTypeName-3')!.value = 'Klimarum 2';
      q('#complianceAreaTypeName-3')!.dispatchEvent(new Event('blur'));
      detectChanges(fixture);
      click('#complianceAreaTypeClose-5');
      click('#complianceAreaTypeClose-5');
      // The same name again, after another change: queued, but the first rename has saved it by the time it is sent.
      q('#complianceAreaTypeName-3')!.dispatchEvent(new Event('blur'));
      detectChanges(fixture);

      types[2].name = 'Klimarum 2';
      pending.next({success: true, message: ''});
      pending.complete();
      detectChanges(fixture);
      expect(service.close).toHaveBeenCalledTimes(1);
      expect(service.close).toHaveBeenCalledWith(5);
      expect(service.update).toHaveBeenCalledTimes(1);
    });

  it('keeps the running change\'s refusal shown while the next change waits, and clears it when that one starts',
    async () => {
      const pending = new Subject<{success: boolean; message: string}>();
      const next = new Subject<{success: boolean; message: string}>();
      service.update.mockReturnValueOnce(pending);
      service.close.mockReturnValueOnce(next);
      await render();

      q<HTMLInputElement>('#complianceAreaTypeName-3')!.value = 'Farestald';
      q('#complianceAreaTypeName-3')!.dispatchEvent(new Event('blur'));
      detectChanges(fixture);
      click('#complianceAreaTypeClose-5');
      expect(q('#complianceAreaTypesError')).toBeNull();

      pending.next({success: false, message: DUPLICATE});
      pending.complete();
      detectChanges(fixture);
      // The refusal came in, the list was read, and the close has started: the banner is cleared for it.
      expect(service.close).toHaveBeenCalledWith(5);
      expect(q('#complianceAreaTypesError')).toBeNull();

      next.next({success: false, message: DUPLICATE});
      next.complete();
      detectChanges(fixture);
      expect(text('#complianceAreaTypesError')).toBe(DUPLICATE);
    });
  it('shows "5 navne" and "Bruges på 3 ejendomme" and reads it again after a change', async () => {
    await render();

    expect(text('#complianceAreaTypesUsageTypes')).toBe('5 navne');
    expect(text('#complianceAreaTypesUsageProperties')).toBe('Bruges på 3 ejendomme');
    expect(service.usage).toHaveBeenCalledTimes(1);

    click('#complianceAreaTypeClose-2');
    await settle();
    expect(service.usage).toHaveBeenCalledTimes(2);
  });

  it('leaves the usage line out when it cannot be read, without an error', async () => {
    service.usage.mockReturnValue(of({success: false, message: 'nope'}));
    await render();

    expect(q('#complianceAreaTypesUsage')).toBeNull();
    expect(q('#complianceAreaTypesError')).toBeNull();
  });

  it('names "Standard for nye" per section: Compliance, Halebid for Stald; Compliance for Rum and Udendørs', async () => {
    await render();

    expect([STABLE, ROOM, OUTDOOR].map(k => text(`#complianceAreaTypesNewDefaults-${k}`))).toEqual([
      'Standard for nye: Compliance, Halebid', 'Standard for nye: Compliance', 'Standard for nye: Compliance',
    ]);
  });

  it('gives a new stable the first colour no type has, closed ones included, and the first when all are taken', async () => {
    types[0].color = '#d04d4d';
    types.push(type(6, 'Lukket', STABLE, {color: '#fd9b6b', closedAt: '2026-12-01T00:00:00Z'}));
    await render();

    typeText(`#complianceAreaTypeNewName-${STABLE}`, 'Kalvehytte');
    click(`#complianceAreaTypeAdd-${STABLE}`);
    expect(service.create).toHaveBeenLastCalledWith(expect.objectContaining({color: '#9588fd'}));
  });
  it('EM-7: Halebid and Farve show "–" outside Stalde; each name has its colour dot', async () => {
    await render();
    const cells = (id: number) => all(`[data-area-type-id="${id}"] td`).map(td => td.textContent!.trim());
    // Navn, Compliance, Halebid, Farve, Ejendomme, actions.
    expect(cells(3).slice(2, 5)).toEqual(['–', '–', '0']);
    expect(cells(4).slice(2, 5)).toEqual(['–', '–', '1']);
    expect(q(`#complianceAreaTypeModule-3-${C}`)).not.toBeNull();
    expect(q('[id^="complianceAreaTypeColor-3-"]')).toBeNull();
    const dot = (id: number) => q<HTMLElement>(`[data-area-type-id="${id}"] .area-type-dot`)!.style.background;
    expect(dot(2)).toBe('#5ba8ff');
    expect(dot(3)).toContain('var(--md-outline)');
  });

  it('EM-7: an empty section says so in one row that spans the table', async () => {
    types = [type(3, 'Klimarum', ROOM, {sortOrder: 1})];
    await render();
    expect(text(`#complianceAreaTypesEmpty-${STABLE}`)).toBe('Ingen stalde endnu.');
    expect(text(`#complianceAreaTypesEmpty-${OUTDOOR}`)).toBe('Ingen udendørs områder endnu.');
    expect(q(`#complianceAreaTypesEmpty-${ROOM}`)).toBeNull();
    const headerCells = all('thead th', section(STABLE)).length;
    expect(q(`#complianceAreaTypesEmpty-${STABLE}`)!.getAttribute('colspan')).toBe(String(headerCells));

    types = [];
    await render();
    expect(text(`#complianceAreaTypesEmpty-${ROOM}`)).toBe('Ingen rum endnu.');
  });

  it('EM-7: the add row sits inside the table frame, with a placeholder per section and Tilføj always enabled',
    async () => {
      await render();
      for (const kind of [STABLE, ROOM, OUTDOOR]) {
        const frame = section(kind).querySelector('.table-scroll')!;
        expect(frame.contains(q(`#complianceAreaTypeNewName-${kind}`))).toBe(true);
        expect(frame.contains(q(`#complianceAreaTypeAdd-${kind}`))).toBe(true);
        expect(q(`#complianceAreaTypeNewName-${kind}`)!.parentElement!.classList.contains('field')).toBe(true);
      }
      expect([STABLE, ROOM, OUTDOOR].map(k => q<HTMLInputElement>(`#complianceAreaTypeNewName-${k}`)!.placeholder))
        .toEqual(['Nyt navn, fx Kalvehytte', 'Nyt navn, fx Værksted', 'Nyt navn, fx Plansilo']);
      const addButton = () => q<HTMLButtonElement>(`#complianceAreaTypeAdd-${ROOM}`)!;
      // Always enabled (René, 30.12.2026, as Skallen): an empty name is answered with "Skriv et navn.".
      expect(addButton().disabled).toBe(false);
      expect(addButton().classList.contains('btn-primary')).toBe(true);
    });

  it('Skallen look: the panel class, fixed-width module columns with the icon above the label, and no dot between the facts',
    async () => {
      await render();
      expect(q('#complianceAreaTypesPanel')!.classList.contains('compliance-area-types')).toBe(true);
      for (const kind of [STABLE, ROOM, OUTDOOR]) {
        const table = section(kind).querySelector('table')!;
        expect(Array.from(table.classList))
          .toEqual(expect.arrayContaining(['compliance-table', 'compliance-area-types__table']));
        const headers = all('thead th.compliance-area-types__app', table);
        expect(headers.every(th => th.firstElementChild!.matches('mat-icon.compliance-area-types__app-icon'))).toBe(true);
        expect(all('thead th', table).map(th => th.className.split(' ').filter(c => c.startsWith('compliance-'))))
          .toEqual([[], ['compliance-area-types__app'], ['compliance-area-types__app'], ['compliance-area-types__color'],
            ['compliance-area-types__count'], ['compliance-area-types__actions']]);
        expect(section(kind).querySelector(`#complianceAreaTypeAddRow-${kind}`)!.classList
          .contains('compliance-area-types__add')).toBe(true);
      }
      expect(q(`#complianceAreaTypeModule-1-${C}`)!.closest('td')!.classList.contains('compliance-area-types__app'))
        .toBe(true);
      expect(all('[id^="complianceAreaTypeModule-"]').every(tick => tick.classList.contains('compliance-tick'))).toBe(true);
      expect(q('#complianceAreaTypeName-1')!.classList.contains('compliance-area-types__input')).toBe(true);
      expect(text('#complianceAreaTypesUsage')).toBe('5 navne Bruges på 3 ejendomme');
    });

  it('Skallen look: Ingen farve is an empty swatch in the palette row; Afslut, Genåbn and Tilføj carry their icons',
    async () => {
      types[2].closedAt = '2026-12-19T12:00:00Z';
      await render();
      const none = q<HTMLButtonElement>('#complianceAreaTypeColor-2-none')!;
      expect(none.classList.contains(SWATCH)).toBe(true);
      expect(none.classList.contains('compliance-area-types__swatch--none')).toBe(true);
      expect(none.textContent!.trim()).toBe('');
      expect(none.parentElement!.classList.contains('compliance-area-types__swatches')).toBe(true);

      const icon = (selector: string) => q(`${selector} > mat-icon`)?.textContent?.trim();
      expect(icon('#complianceAreaTypeClose-1')).toBe('event_busy');
      expect(icon('#complianceAreaTypeReopen-3')).toBe('undo');
      expect(icon(`#complianceAreaTypeAdd-${STABLE}`)).toBe('add');
      expect(q('#complianceAreaTypeClose-1')!.classList.contains('compliance-area-types__btn')).toBe(true);
      expect(q('#complianceAreaTypeReopen-3')!.classList.contains('compliance-area-types__btn')).toBe(true);
      expect(q(`#complianceAreaTypesClosed-${ROOM} [data-closed-area-type-id="3"]`)!.classList
        .contains('compliance-area-types__closed-row')).toBe(true);
    });
});
