import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {NO_ERRORS_SCHEMA} from '@angular/core';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule} from '@ngx-translate/core';
import {detectChanges} from '../../../../testing/detect-changes';
import {AdhocRecipients} from '../adhoc-task-panel/adhoc-task-panel.util';
import {AdhocAssigneeBoxComponent} from './adhoc-assignee-box.component';

const workers = [
  {workerId: 100, displayName: 'Jane Doe', propertyIds: [1]},
  {workerId: 101, displayName: 'Søren Kjær', propertyIds: [1]},
  {workerId: 102, displayName: 'John Smith', propertyIds: [1]},
];
const groups = [{id: 3, name: 'Teknik', memberSiteIds: [100]}];

describe('AdhocAssigneeBoxComponent', () => {
  let fixture: ComponentFixture<AdhocAssigneeBoxComponent>;
  let component: AdhocAssigneeBoxComponent;
  let emitted: AdhocRecipients[];

  function render(current: AdhocRecipients, pending: AdhocRecipients, disabled = false): void {
    fixture = TestBed.createComponent(AdhocAssigneeBoxComponent);
    component = fixture.componentInstance;
    fixture.componentRef.setInput('current', current);
    fixture.componentRef.setInput('pending', pending);
    fixture.componentRef.setInput('workers', workers);
    fixture.componentRef.setInput('groups', groups);
    fixture.componentRef.setInput('disabled', disabled);
    emitted = [];
    component.pendingChange.subscribe((r) => emitted.push(r));
    detectChanges(fixture);
  }

  const q = (sel: string): HTMLElement | null => fixture.nativeElement.querySelector(sel);
  const qa = (sel: string): HTMLElement[] => Array.from(fixture.nativeElement.querySelectorAll(sel));
  const click = (sel: string) => {
    (q(sel) as HTMLButtonElement).click();
    detectChanges(fixture);
  };

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [TranslateModule.forRoot()], schemas: [NO_ERRORS_SCHEMA]});
  });

  afterEach(() => fixture?.destroy());

  it('chips_groupsFirstWithIcon', () => {
    const set = {siteIds: [100], groupIds: [3]};
    render(set, set);
    const chips = qa('.adhoc-assignee');
    expect(chips.map((c) => c.getAttribute('data-kind'))).toEqual(['group', 'site']);
    expect(chips[0].textContent).toContain('Teknik');
    expect(chips[0].querySelector('mat-icon').textContent).toBe('group');
    expect(chips[1].querySelector('.adhoc-assignee__icon')).toBeNull();
    expect(chips[0].classList).not.toContain('tag-success');
  });

  it('empty_showsNoOneAssigned', () => {
    render({siteIds: [], groupIds: []}, {siteIds: [], groupIds: []});
    expect(q('#adhocAssigneeNone').textContent).toContain('No one assigned');
  });

  it('remove_emitsSetWithout', () => {
    const set = {siteIds: [100, 101], groupIds: [3]};
    render(set, set);
    click('#adhocAssigneeRemove-site-100');
    click('#adhocAssigneeRemove-group-3');
    expect(emitted).toEqual([{siteIds: [101], groupIds: [3]}, {siteIds: [100, 101], groupIds: []}]);
  });

  it('pickerToggle_addsAndRemoves', () => {
    render({siteIds: [100], groupIds: []}, {siteIds: [100], groupIds: []});
    expect(q('#adhocAssigneePicker')).toBeNull();
    click('#adhocAssigneeAdd');
    click('#adhocAssigneeWorker-102');
    click('#adhocAssigneeWorker-100');
    click('#adhocAssigneeGroup-3');
    expect(emitted).toEqual([
      {siteIds: [100, 102], groupIds: []},
      {siteIds: [], groupIds: []},
      {siteIds: [100], groupIds: [3]},
    ]);
    expect(q('#adhocAssigneeWorker-100').getAttribute('aria-pressed')).toBe('true');
  });

  it('search_filtersWorkers_caseInsensitive_withÆØÅ', () => {
    render({siteIds: [], groupIds: []}, {siteIds: [], groupIds: []});
    click('#adhocAssigneeAdd');
    component.search = 'søren';
    detectChanges(fixture);
    expect(qa('[id^="adhocAssigneeWorker-"]').map((b) => b.textContent.trim())).toEqual(['Søren Kjær']);
    component.search = 'KJÆR';
    detectChanges(fixture);
    expect(qa('[id^="adhocAssigneeWorker-"]').length).toBe(1);
  });

  it('summary_newAndRemoved', () => {
    render({siteIds: [100], groupIds: []}, {siteIds: [102], groupIds: [3]});
    const summary = q('#adhocPendingSummary').textContent;
    expect(summary).toContain('New: {{names}}.');
    expect(component.addedNames).toBe('Teknik, John Smith');
    expect(component.removedNames).toBe('Jane Doe');
    const removed = q('.adhoc-tag--removed');
    expect(removed.textContent).toContain('Jane Doe');
    expect(removed.querySelector('.adhoc-assignee__remove')).toBeNull();
    expect(q('[data-kind="group"]').classList).toContain('tag-success');
  });

  it('noChange_noSummary', () => {
    const set = {siteIds: [100], groupIds: []};
    render(set, set);
    expect(q('#adhocPendingSummary')).toBeNull();
  });

  it('unknownIds_renderAsTheId', () => {
    const set = {siteIds: [999], groupIds: [77]};
    render(set, set);
    expect(qa('.adhoc-assignee__name').map((n) => n.textContent)).toEqual(['77', '999']);
  });

  it('disabled_hidesAddAndRemove', () => {
    const set = {siteIds: [100], groupIds: []};
    render(set, set, true);
    expect(q('#adhocAssigneeAdd')).toBeNull();
    expect(q('.adhoc-assignee__remove')).toBeNull();
    component.toggleSite(101);
    expect(emitted).toEqual([]);
  });
});
