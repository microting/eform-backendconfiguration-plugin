import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {NEVER, Subject, of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {AreaTypeModel} from '../../models/compliance-area-types.models';
import {
  LocationModule,
  PropertyLocationKind,
  PropertyLocationModel,
} from '../../models/compliance-locations.models';
import {ComplianceAreaTypesService} from '../../services/compliance-area-types.service';
import {ComplianceLocationsService} from '../../services/compliance-locations.service';
import {ComplianceLocationsTreeComponent} from './locations-tree.component';

const C = LocationModule.Compliance;
const T = LocationModule.TailBite;

function area(id: number, name: string, modules: LocationModule[], kind = PropertyLocationKind.Stable,
              areaTypeId: number | null = null): PropertyLocationModel {
  return {id, parentId: null, kind, name, sortOrder: id, areaTypeId, modules, allowedModules: [C, T],
    liveControlCount: 0, children: []};
}

function type(id: number, name: string, kind: PropertyLocationKind, modules: LocationModule[],
              closedAt: string | null = null): AreaTypeModel {
  return {id, name, kind, color: null, sortOrder: id, modules, closedAt, propertyCount: 0};
}

const REFUSAL = 'Typen kan ikke ændres, fordi området bruges i Compliance og har en anden slags. Fjern det fra Compliance først.';
const NOTE = 'Halebid er ikke slået til på ejendommen og blev ikke valgt';

describe('ComplianceLocationsTreeComponent area types', () => {
  let fixture: ComponentFixture<ComplianceLocationsTreeComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let typesService: Record<string, ReturnType<typeof vi.fn>>;
  let tree: PropertyLocationModel[];
  let types: AreaTypeModel[];

  function configure(withTypes: boolean): void {
    service = {
      getTree: vi.fn(() => of({success: true, message: '', model: structuredClone(tree)})),
      create: vi.fn(() => of({success: true, message: '', model: 20})),
      setModules: vi.fn(() => of({success: true, message: ''})),
    };
    typesService = {
      list: vi.fn(() => of({success: true, message: '', model: structuredClone(types)})),
      setLocationType: vi.fn(() => of({success: true, message: ''})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceLocationsTreeComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceLocationsService, useValue: service},
        ...(withTypes ? [{provide: ComplianceAreaTypesService, useValue: typesService}] : []),
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  }

  beforeEach(() => {
    tree = [
      area(1, 'Stald 1', [C]),
      area(2, 'Halebid-stald', [T]),
      area(3, 'Rum A', [C], PropertyLocationKind.Room),
    ];
    types = [
      type(7, 'Farestald', PropertyLocationKind.Stable, [C, T]),
      type(8, 'Klimarum', PropertyLocationKind.Room, [C]),
      type(9, 'Gammel stald', PropertyLocationKind.Stable, [C], '2026-12-01T00:00:00Z'),
    ];
  });

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceLocationsTreeComponent);
    fixture.componentRef.setInput('propertyId', 11);
    detectChanges(fixture);
    await settle();
  }

  /** ngModel writes to the DOM a microtask after the change detection that set the model. */
  async function settle(): Promise<void> {
    await fixture.whenStable();
    detectChanges(fixture);
    await fixture.whenStable();
  }

  const q = <E extends HTMLElement>(selector: string): E | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => q(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;
  const select = (selector: string) => q<HTMLSelectElement>(selector)!;
  const selectedText = (selector: string) =>
    select(selector).selectedOptions[0]?.textContent?.trim() ?? null;
  const optionTexts = (selector: string) =>
    Array.from(select(selector).options).map(o => o.textContent!.trim());
  const option = (selector: string, value: string) =>
    Array.from(select(selector).options).find(o => o.value === value) ?? null;

  function click(selector: string): void {
    q<HTMLElement>(selector)!.click();
    detectChanges(fixture);
  }

  function choose(selector: string, value: string): void {
    const element = select(selector);
    element.value = value;
    element.dispatchEvent(new Event('change'));
    detectChanges(fixture);
  }

  function typeText(selector: string, value: string): void {
    const input = q<HTMLInputElement>(selector)!;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    detectChanges(fixture);
  }

  describe('with the types service', () => {
    beforeEach(() => configure(true));

    it('shows a Type column with the type name and "Uden type"', async () => {
      tree[2].areaTypeId = 8;
      await render();

      expect(typesService.list).toHaveBeenCalledTimes(1);
      const headers = Array.from(fixture.nativeElement.querySelectorAll('#complianceLocationsTable th'))
        .map(th => (th as HTMLElement).textContent!.trim());
      expect(headers.slice(0, 2)).toEqual(['Områder', 'Type']);
      expect(text('#complianceLocationTypeHeader')).toBe('Type');
      expect(selectedText('#complianceLocationType-1')).toBe('Uden type');
      expect(selectedText('#complianceLocationType-3')).toBe('Klimarum');
      const groups = Array.from(select('#complianceLocationType-1').querySelectorAll('optgroup'))
        .map(g => g.label);
      expect(groups).toEqual(['Stald', 'Rum']);
      expect(optionTexts('#complianceLocationType-1')).toEqual(['Uden type', 'Farestald', 'Klimarum']);
    });

    it('setting a type calls setLocationType(1, 7) and reloads', async () => {
      await render();
      const changed = vi.fn();
      fixture.componentInstance.changed.subscribe(changed);

      choose('#complianceLocationType-1', '7');

      expect(typesService.setLocationType).toHaveBeenCalledWith(1, 7);
      expect(service.getTree).toHaveBeenCalledTimes(2);
      expect(changed).toHaveBeenCalledTimes(1);

      choose('#complianceLocationType-1', '');
      expect(typesService.setLocationType).toHaveBeenLastCalledWith(1, null);
    });

    it('disables types of another kind on an area used in Compliance', async () => {
      await render();
      // Stald 1 is used in Compliance: a room type would change its kind.
      expect(option('#complianceLocationType-1', '8')!.disabled).toBe(true);
      expect(option('#complianceLocationType-1', '7')!.disabled).toBe(false);
      // Halebid-stald is used in Halebid: its kind is locked too.
      expect(option('#complianceLocationType-2', '8')!.disabled).toBe(true);
      expect(option('#complianceLocationType-2', '7')!.disabled).toBe(false);
    });

    it('offers every type on an area used in neither Compliance nor Halebid', async () => {
      tree[1].modules = [];
      await render();
      expect(option('#complianceLocationType-2', '7')!.disabled).toBe(false);
      expect(option('#complianceLocationType-2', '8')!.disabled).toBe(false);
    });

    it('shows "Typen kan ikke ændres, fordi området bruges i Compliance …" and restores the select on a refusal',
      async () => {
        typesService.setLocationType.mockReturnValueOnce(of({success: false, message: REFUSAL}));
        await render();
        // The reload never answers: only the restore can put the select back.
        service.getTree.mockReturnValue(NEVER);

        choose('#complianceLocationType-2', '8');

        expect(typesService.setLocationType).toHaveBeenCalledWith(2, 8);
        expect(text('#complianceLocationsError')).toBe(REFUSAL);
        expect(select('#complianceLocationType-2').value).toBe('');
        expect(selectedText('#complianceLocationType-2')).toBe('Uden type');
      });

    it('shows a closed type as "Farestald (afsluttet)" on its area and offers it nowhere else', async () => {
      types[0].closedAt = '2026-12-01T00:00:00Z';
      tree[1].areaTypeId = 7;
      await render();

      expect(selectedText('#complianceLocationType-2')).toBe('Farestald (afsluttet)');
      expect(optionTexts('#complianceLocationType-1').join('|')).not.toContain('Farestald');
      expect(optionTexts('#complianceLocationType-1').join('|')).not.toContain('Gammel stald');

      click('#complianceLocationNewBtn');
      expect(optionTexts('#complianceLocationNewType')).toEqual(['Uden type', 'Klimarum']);
    });

    it('choosing a type in the add form sets the kind, disables the kind select and suggests the name', async () => {
      await render();
      click('#complianceLocationNewBtn');
      expect(selectedText('#complianceLocationNewType')).toBe('Uden type');

      choose('#complianceLocationNewType', '8');
      await settle();
      expect(select('#complianceLocationKind').value).toBe(String(PropertyLocationKind.Room));
      expect(select('#complianceLocationKind').disabled).toBe(true);
      expect(q<HTMLInputElement>('#complianceLocationName')!.value).toBe('Klimarum');

      // The name is still the suggestion, so the next type replaces it.
      choose('#complianceLocationNewType', '7');
      await settle();
      expect(select('#complianceLocationKind').value).toBe(String(PropertyLocationKind.Stable));
      expect(q<HTMLInputElement>('#complianceLocationName')!.value).toBe('Farestald');

      choose('#complianceLocationNewType', '');
      await settle();
      expect(select('#complianceLocationKind').disabled).toBe(false);
    });

    it('shows "Betegnelse" only with a type: empty for the first area of the type, "2" for the next', async () => {
      tree.push(area(4, 'Farestald', [C], PropertyLocationKind.Stable, 7));
      await render();
      click('#complianceLocationNewBtn');
      expect(q('#complianceLocationDesignation')).toBeNull();

      choose('#complianceLocationNewType', '8');
      await settle();
      expect(text('label[for="complianceLocationDesignation"]')).toBe('Betegnelse');
      expect(q<HTMLInputElement>('#complianceLocationDesignation')!.value).toBe('');
      expect(q<HTMLInputElement>('#complianceLocationName')!.value).toBe('Klimarum');

      choose('#complianceLocationNewType', '7');
      await settle();
      expect(q<HTMLInputElement>('#complianceLocationDesignation')!.value).toBe('2');
      expect(q<HTMLInputElement>('#complianceLocationName')!.value).toBe('Farestald 2');

      choose('#complianceLocationNewType', '');
      await settle();
      expect(q('#complianceLocationDesignation')).toBeNull();
    });

    it('a changed "Betegnelse" renames the suggestion; the first area of the type keeps its name', async () => {
      tree.push(area(4, 'Farestald', [C], PropertyLocationKind.Stable, 7));
      await render();
      click('#complianceLocationNewBtn');
      choose('#complianceLocationNewType', '7');
      await settle();

      typeText('#complianceLocationDesignation', 'Syd');
      await settle();
      expect(q<HTMLInputElement>('#complianceLocationName')!.value).toBe('Farestald Syd');
      click('#complianceLocationSaveBtn');

      expect(service.create).toHaveBeenLastCalledWith(11,
        {parentId: null, kind: PropertyLocationKind.Stable, name: 'Farestald Syd', areaTypeId: 7});
      expect(service.create).toHaveBeenCalledTimes(1);
      expect(service.setModules).not.toHaveBeenCalled();
    });

    it('a "Betegnelse" no longer touches a name the admin typed', async () => {
      await render();
      click('#complianceLocationNewBtn');
      choose('#complianceLocationNewType', '7');
      await settle();
      typeText('#complianceLocationName', 'Min stald');

      typeText('#complianceLocationDesignation', '3');
      await settle();

      expect(q<HTMLInputElement>('#complianceLocationName')!.value).toBe('Min stald');
    });

    it('keeps a name the admin typed when a type is chosen', async () => {
      await render();
      click('#complianceLocationNewBtn');
      await settle();
      typeText('#complianceLocationName', 'Min stald');

      choose('#complianceLocationNewType', '7');
      await settle();

      expect(q<HTMLInputElement>('#complianceLocationName')!.value).toBe('Min stald');
      click('#complianceLocationSaveBtn');
      expect(service.create).toHaveBeenLastCalledWith(11,
        {parentId: null, kind: PropertyLocationKind.Stable, name: 'Min stald', areaTypeId: 7});
    });

    it('pre-ticks the type\'s default modules and sends no modules when they are unchanged', async () => {
      await render();
      click('#complianceLocationNewBtn');
      choose('#complianceLocationNewType', '7');
      await settle();

      expect(q<HTMLInputElement>(`#complianceLocationNewModule-${C}`)!.checked).toBe(true);
      expect(q<HTMLInputElement>(`#complianceLocationNewModule-${T}`)!.checked).toBe(true);
      click('#complianceLocationSaveBtn');

      const body = service.create.mock.lastCall![1];
      expect(Object.keys(body).sort()).toEqual(['areaTypeId', 'kind', 'name', 'parentId']);
      expect(body).toEqual({parentId: null, kind: PropertyLocationKind.Stable, name: 'Farestald', areaTypeId: 7});
    });

    it('sends the changed modules when a default is unticked', async () => {
      await render();
      click('#complianceLocationNewBtn');
      choose('#complianceLocationNewType', '7');
      await settle();

      click(`#complianceLocationNewModule-${T}`);
      expect(q<HTMLInputElement>(`#complianceLocationNewModule-${T}`)!.checked).toBe(false);
      click('#complianceLocationSaveBtn');

      expect(service.create).toHaveBeenLastCalledWith(11,
        {parentId: null, kind: PropertyLocationKind.Stable, name: 'Farestald', areaTypeId: 7, modules: [C]});
    });

    it('disables Save when every default module is unticked, and enables it again on a tick', async () => {
      await render();
      click('#complianceLocationNewBtn');
      choose('#complianceLocationNewType', '7');
      await settle();
      const save = () => q<HTMLButtonElement>('#complianceLocationSaveBtn')!;
      expect(save().disabled).toBe(false);

      click(`#complianceLocationNewModule-${C}`);
      click(`#complianceLocationNewModule-${T}`);
      expect(save().disabled).toBe(true);
      // Enter in the name field is no way around it.
      q<HTMLInputElement>('#complianceLocationName')!.dispatchEvent(new KeyboardEvent('keydown', {key: 'Enter'}));
      detectChanges(fixture);
      expect(service.create).not.toHaveBeenCalled();

      click(`#complianceLocationNewModule-${T}`);
      expect(save().disabled).toBe(false);
      click('#complianceLocationSaveBtn');
      expect(service.create).toHaveBeenLastCalledWith(11,
        {parentId: null, kind: PropertyLocationKind.Stable, name: 'Farestald', areaTypeId: 7, modules: [T]});
    });

    it('posts {parentId, kind, name, areaTypeId} and shows the answer\'s note "Halebid er ikke slået til på ejendommen og blev ikke valgt"',
      async () => {
        service.create.mockReturnValueOnce(of({success: true, message: NOTE, model: 20}));
        await render();
        click('#complianceLocationAddChild-1');
        choose('#complianceLocationNewType', '7');
        await settle();
        click('#complianceLocationSaveBtn');

        expect(service.create).toHaveBeenLastCalledWith(11,
          {parentId: 1, kind: PropertyLocationKind.Stable, name: 'Farestald', areaTypeId: 7});
        expect(q('div.alert#complianceLocationsNote')).not.toBeNull();
        expect(text('#complianceLocationsNote')).toBe(NOTE);
        expect(q('#complianceLocationsError')).toBeNull();
        expect(q('#complianceLocationNewBar')).toBeNull();
      });

    it('restores the select and shows the error when setLocationType fails', async () => {
      typesService.setLocationType.mockReturnValueOnce(throwError(() => new Error('down')));
      await render();
      service.getTree.mockReturnValue(NEVER);

      choose('#complianceLocationType-1', '7');

      expect(text('#complianceLocationsError')).toBe('down');
      expect(select('#complianceLocationType-1').value).toBe('');
    });

    it('sends one setLocationType request at a time and puts a select changed meanwhile back', async () => {
      const pending = new Subject<{success: boolean; message: string}>();
      typesService.setLocationType.mockReturnValueOnce(pending);
      await render();

      choose('#complianceLocationType-1', '7');
      choose('#complianceLocationType-3', '8');
      expect(typesService.setLocationType).toHaveBeenCalledTimes(1);
      expect(select('#complianceLocationType-3').value).toBe('');

      pending.next({success: true, message: ''});
      pending.complete();
      detectChanges(fixture);
      choose('#complianceLocationType-3', '8');
      expect(typesService.setLocationType).toHaveBeenCalledTimes(2);
      expect(typesService.setLocationType).toHaveBeenLastCalledWith(3, 8);
    });

    it('labels the kind select "Slags" beside the "Type" select', async () => {
      await render();
      click('#complianceLocationNewBtn');
      expect(text('label[for="complianceLocationNewType"]')).toBe('Type');
      expect(text('label[for="complianceLocationKind"]')).toBe('Slags');
    });

    it('replaces a suggestion after "Uden type" was chosen in between', async () => {
      await render();
      click('#complianceLocationNewBtn');
      choose('#complianceLocationNewType', '8');
      await settle();
      choose('#complianceLocationNewType', '');
      await settle();
      expect(q<HTMLInputElement>('#complianceLocationName')!.value).toBe('Klimarum');

      choose('#complianceLocationNewType', '7');
      await settle();
      expect(q<HTMLInputElement>('#complianceLocationName')!.value).toBe('Farestald');
    });

    it('clears the note when the next action starts', async () => {
      service.create.mockReturnValueOnce(of({success: true, message: NOTE, model: 20}));
      await render();
      click('#complianceLocationNewBtn');
      choose('#complianceLocationNewType', '7');
      await settle();
      click('#complianceLocationSaveBtn');
      expect(text('#complianceLocationsNote')).toBe(NOTE);

      click('#complianceLocationEdit-1');
      expect(q('#complianceLocationsNote')).toBeNull();
    });

    it('closes the open form and loads the other tree when the property changes', async () => {
      await render();
      click('#complianceLocationAddChild-1');
      expect(q('#complianceLocationNewBar')).not.toBeNull();

      fixture.componentRef.setInput('propertyId', 12);
      await settle();

      expect(service.getTree).toHaveBeenLastCalledWith(12);
      expect(q('#complianceLocationNewBar')).toBeNull();
    });

    it('keeps the tree\'s error when the type list fails too', async () => {
      service.getTree.mockReturnValueOnce(of({success: false, message: 'Ejendommen findes ikke.'}));
      typesService.list.mockReturnValueOnce(of({success: false, message: 'Typerne kunne ikke hentes.'}));
      await render();
      expect(text('#complianceLocationsError')).toBe('Ejendommen findes ikke.');
    });

    it('shows the type list\'s error when only the type list fails', async () => {
      typesService.list.mockReturnValueOnce(of({success: false, message: 'Typerne kunne ikke hentes.'}));
      await render();
      expect(text('#complianceLocationsError')).toBe('Typerne kunne ikke hentes.');
    });
  });

  describe('without the types service', () => {
    beforeEach(() => configure(false));

    it('renders no type column or type select without the types service', async () => {
      service.create.mockReturnValueOnce(of({success: true, message: NOTE, model: 20}));
      await render();

      expect(q('#complianceLocationTypeHeader')).toBeNull();
      expect(q('[id^="complianceLocationType-"]')).toBeNull();
      click('#complianceLocationNewBtn');
      expect(q('#complianceLocationNewType')).toBeNull();
      expect(q('[id^="complianceLocationNewModule-"]')).toBeNull();
      // The form stays as it was: the kind select is still labelled "Type".
      expect(text('label[for="complianceLocationKind"]')).toBe('Type');
      await settle();

      typeText('#complianceLocationName', 'Mødding');
      click('#complianceLocationSaveBtn');
      const body = service.create.mock.lastCall![1];
      expect(Object.keys(body).sort()).toEqual(['kind', 'name', 'parentId']);
      expect(body).toEqual({parentId: null, kind: PropertyLocationKind.Stable, name: 'Mødding'});
      // An untyped answer's message is no note.
      expect(q('#complianceLocationsNote')).toBeNull();
    });
  });
});
