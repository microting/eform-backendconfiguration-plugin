import {describe, it, expect, beforeEach, afterEach, vi} from 'vitest';
import {of, Subject, throwError} from 'rxjs';
import {HttpErrorResponse} from '@angular/common/http';
import {CommonModule} from '@angular/common';
import {NO_ERRORS_SCHEMA} from '@angular/core';
import {TestBed} from '@angular/core/testing';
import {TranslateModule} from '@ngx-translate/core';
import {MatDialog} from '@angular/material/dialog';
import {Overlay} from '@angular/cdk/overlay';
import {BackendConfigurationPnAdhocService} from '../../../../services';
import {AdhocStateService} from '../store';
import {detectChanges} from '../../../../testing/detect-changes';
import {AdhocFiltersComponent} from './adhoc-filters.component';
import {adhocInitialState} from '../../../../state';

/**
 * Spy-service unit test for `AdhocFiltersComponent` (M5/F6). Authored, not
 * run - jest runs from the host frontend only (repo convention).
 */
describe('AdhocFiltersComponent', () => {
  let component: AdhocFiltersComponent;
  let adhocStateServiceSpy: any;
  let adhocServiceSpy: any;
  let elementRefSpy: any;
  let dialogSpy: any;
  let overlaySpy: any;

  beforeEach(() => {
    adhocStateServiceSpy = {
      currentFilters: {...adhocInitialState.filters},
      properties: [{id: 1, name: 'Gård Nord'}],
      tags: [
        {id: 10, name: 'Vedligehold', isUserTag: false},
        {id: 11, name: 'Sikkerhed', isUserTag: false},
      ],
      updateFilters: vi.fn().mockImplementation((partial: any) => {
        adhocStateServiceSpy.currentFilters = {...adhocStateServiceSpy.currentFilters, ...partial};
      }),
      getAreasForProperty: vi.fn().mockReturnValue(of([{id: 100, propertyId: 1, name: 'Stald 1'}])),
      getWorkersForProperty: vi.fn().mockReturnValue(of([{workerId: 7, displayName: 'Jane Doe', propertyIds: [1]}])),
      getAllWorkers: vi.fn().mockReturnValue(of([
        {workerId: 7, displayName: 'Jane Doe', propertyIds: [1]},
        {workerId: 8, displayName: 'John Roe', propertyIds: [2]},
      ])),
      loadTags: vi.fn().mockReturnValue(of([])),
    };
    adhocServiceSpy = {
      createTag: vi.fn().mockReturnValue(of({success: true, model: {id: 12, name: 'Ny', isUserTag: false}})),
      deleteTag: vi.fn().mockReturnValue(of({success: true})),
    };
    elementRefSpy = {nativeElement: {contains: () => true}};
    dialogSpy = {open: vi.fn()};
    // dialogConfigHelper reads overlay.scrollStrategies.reposition() — a bare
    // {} makes every dialog-opening action throw before dialog.open is hit.
    overlaySpy = {scrollStrategies: {reposition: vi.fn().mockReturnValue({})}};

    component = new AdhocFiltersComponent(adhocStateServiceSpy, adhocServiceSpy, elementRefSpy, dialogSpy, overlaySpy);
  });

  describe('assignee filter (Tildelt)', () => {
    it('assigneeOptions_followTheProperty_elseAllWorkers', () => {
      component.ngOnInit();
      expect(adhocStateServiceSpy.getAllWorkers).toHaveBeenCalled();
      expect(component.assigneeOptions.map((w) => w.displayName)).toEqual(['Jane Doe', 'John Roe']);

      component.onPropertyChange(1);
      expect(adhocStateServiceSpy.getWorkersForProperty).toHaveBeenCalledWith(1);
      expect(component.assigneeOptions.map((w) => w.displayName)).toEqual(['Jane Doe']);

      component.onPropertyChange(null);
      expect(component.assigneeOptions.map((w) => w.displayName)).toEqual(['Jane Doe', 'John Roe']);
    });

    it('a selected property loads its workers on init', () => {
      adhocStateServiceSpy.currentFilters.propertyId = 1;
      component.ngOnInit();
      expect(adhocStateServiceSpy.getWorkersForProperty).toHaveBeenCalledWith(1);
      expect(adhocStateServiceSpy.getAllWorkers).not.toHaveBeenCalled();
    });

    it('assigneeChange_updatesFilters', () => {
      component.onAssigneeChange(7);
      expect(adhocStateServiceSpy.updateFilters).toHaveBeenLastCalledWith({assigneeSiteId: 7});

      component.onAssigneeChange(undefined as any);
      expect(adhocStateServiceSpy.updateFilters).toHaveBeenLastCalledWith({assigneeSiteId: null});
    });

    it('propertyChange_clearsAnAssigneeNotOnTheNewProperty', () => {
      adhocStateServiceSpy.currentFilters.assigneeSiteId = 8;
      component.onPropertyChange(1);
      expect(adhocStateServiceSpy.updateFilters).toHaveBeenCalledWith({assigneeSiteId: null});
    });

    it('a late reply for the previous property cannot overwrite the new one', () => {
      const allWorkers$ = new Subject<any[]>();
      adhocStateServiceSpy.getAllWorkers.mockReturnValue(allWorkers$);
      component.ngOnInit();

      component.onPropertyChange(1);
      allWorkers$.next([{workerId: 8, displayName: 'John Roe', propertyIds: [2]}]);

      expect(component.assigneeOptions.map((w) => w.displayName)).toEqual(['Jane Doe']);
    });

    it('a 403 on the workers load shows the no-access state', () => {
      adhocStateServiceSpy.getAllWorkers.mockReturnValue(throwError(() => new HttpErrorResponse({status: 403})));
      component.ngOnInit();
      expect(adhocStateServiceSpy.accessDenied).toBe(true);
    });

    it('propertyChange keeps an assignee who works on the new property', () => {
      adhocStateServiceSpy.currentFilters.assigneeSiteId = 7;
      component.onPropertyChange(1);
      expect(adhocStateServiceSpy.updateFilters).not.toHaveBeenCalledWith({assigneeSiteId: null});
      expect(adhocStateServiceSpy.currentFilters.assigneeSiteId).toBe(7);
    });
  });

  describe('search', () => {
    afterEach(() => vi.useRealTimers());

    it('search_isDebounced', () => {
      vi.useFakeTimers();
      component.ngOnInit();

      component.searchControl.setValue('ta');
      component.searchControl.setValue('tag');
      expect(adhocStateServiceSpy.updateFilters).not.toHaveBeenCalled();

      vi.advanceTimersByTime(500);
      expect(adhocStateServiceSpy.updateFilters).toHaveBeenCalledTimes(1);
      expect(adhocStateServiceSpy.updateFilters).toHaveBeenCalledWith({search: 'tag'});
    });
  });

  describe('tag selection', () => {
    it('isTagSelected reflects currentFilters.tagIds', () => {
      adhocStateServiceSpy.currentFilters.tagIds = [10];
      expect(component.isTagSelected(10)).toBe(true);
      expect(component.isTagSelected(11)).toBe(false);
    });

    it('onToggleTag adds an unselected tag and removes a selected one', () => {
      component.onToggleTag(10);
      expect(adhocStateServiceSpy.updateFilters).toHaveBeenCalledWith(expect.objectContaining({tagIds: [10]}));

      component.onToggleTag(10);
      expect(adhocStateServiceSpy.updateFilters).toHaveBeenCalledWith(expect.objectContaining({tagIds: []}));
    });

    it('onTagLogicChange dispatches the new logic', () => {
      component.onTagLogicChange('and');
      expect(adhocStateServiceSpy.updateFilters).toHaveBeenCalledWith(expect.objectContaining({tagLogic: 'and'}));
    });

    it('onCreateTag ignores blank input and does not call the service', () => {
      component.newTagName = '   ';
      component.onCreateTag();
      expect(adhocServiceSpy.createTag).not.toHaveBeenCalled();
    });

    it('onCreateTag creates the tag, clears the input, and reloads tags on success', () => {
      component.newTagName = 'Ny tag';
      component.onCreateTag();
      expect(adhocServiceSpy.createTag).toHaveBeenCalledWith('Ny tag');
      expect(component.newTagName).toBe('');
      expect(adhocStateServiceSpy.loadTags).toHaveBeenCalled();
    });

    it('onDeleteTag deselects the tag if it was selected, then reloads tags', () => {
      adhocStateServiceSpy.currentFilters.tagIds = [10];
      component.onDeleteTag({id: 10, name: 'Vedligehold', isUserTag: false});
      expect(adhocServiceSpy.deleteTag).toHaveBeenCalledWith(10);
      expect(adhocStateServiceSpy.currentFilters.tagIds).toEqual([]);
      expect(adhocStateServiceSpy.loadTags).toHaveBeenCalled();
    });
  });

  describe('property/area cascade', () => {
    it('onPropertyChange clears areaId and loads the new property\'s areas', () => {
      component.onPropertyChange(1);
      expect(adhocStateServiceSpy.updateFilters).toHaveBeenCalledWith(expect.objectContaining({propertyId: 1, areaId: null}));
      expect(adhocStateServiceSpy.getAreasForProperty).toHaveBeenCalledWith(1);
      expect(component.areas).toEqual([{id: 100, propertyId: 1, name: 'Stald 1'}]);
    });

    it('onPropertyChange(null) clears the local areas list without fetching', () => {
      component.areas = [{id: 100, propertyId: 1, name: 'Stald 1'}];
      component.onPropertyChange(null);
      expect(component.areas).toEqual([]);
    });
  });

  describe('area create/admin modals', () => {
    it('openAreaCreateModal is a no-op without a selected property', () => {
      adhocStateServiceSpy.currentFilters.propertyId = null;
      component.openAreaCreateModal();
      expect(dialogSpy.open).not.toHaveBeenCalled();
    });

    it('openAreaCreateModal opens with the selected property and reloads areas when changed', () => {
      adhocStateServiceSpy.currentFilters.propertyId = 1;
      const afterClosedSpy = {afterClosed: vi.fn()};
      afterClosedSpy.afterClosed.mockReturnValue(of(true));
      dialogSpy.open.mockReturnValue(afterClosedSpy);

      component.openAreaCreateModal();

      expect(dialogSpy.open).toHaveBeenCalledWith(
        expect.any(Function),
        expect.objectContaining({data: {propertyId: 1, propertyName: 'Gård Nord'}}),
      );
      expect(adhocStateServiceSpy.getAreasForProperty).toHaveBeenCalledWith(1);
    });

    it('openAreaAdminModal is a no-op without a selected property', () => {
      adhocStateServiceSpy.currentFilters.propertyId = null;
      component.openAreaAdminModal();
      expect(dialogSpy.open).not.toHaveBeenCalled();
    });

    it('openAreaAdminModal opens with the selected property and only reloads areas when something changed', () => {
      adhocStateServiceSpy.currentFilters.propertyId = 1;
      const afterClosedSpy = {afterClosed: vi.fn()};
      afterClosedSpy.afterClosed.mockReturnValue(of(false));
      dialogSpy.open.mockReturnValue(afterClosedSpy);

      component.openAreaAdminModal();

      expect(dialogSpy.open).toHaveBeenCalledWith(
        expect.any(Function),
        expect.objectContaining({data: {propertyId: 1, propertyName: 'Gård Nord'}}),
      );
      expect(adhocStateServiceSpy.getAreasForProperty).not.toHaveBeenCalled();
    });
  });

  describe('template', () => {
    it('noStatusSelect, search labelled "Search task", the Tildelt select present', () => {
      TestBed.configureTestingModule({
        imports: [TranslateModule.forRoot()],
        providers: [
          {provide: AdhocStateService, useValue: adhocStateServiceSpy},
          {provide: BackendConfigurationPnAdhocService, useValue: adhocServiceSpy},
          {provide: MatDialog, useValue: dialogSpy},
          {provide: Overlay, useValue: overlaySpy},
        ],
        schemas: [NO_ERRORS_SCHEMA],
      }).overrideComponent(AdhocFiltersComponent, {set: {imports: [CommonModule, TranslateModule], schemas: [NO_ERRORS_SCHEMA]}});
      const fixture = TestBed.createComponent(AdhocFiltersComponent);
      detectChanges(fixture);
      const el: HTMLElement = fixture.nativeElement;

      expect(el.querySelector('#task-status-filter')).toBeNull();
      expect(el.textContent).not.toContain('Status');
      expect(el.textContent).toContain('Search task');
      expect(el.querySelector('#search')).not.toBeNull();
      expect(el.querySelector('#adhocAssigneeFilter')).not.toBeNull();
      fixture.destroy();
    });
  });
});
