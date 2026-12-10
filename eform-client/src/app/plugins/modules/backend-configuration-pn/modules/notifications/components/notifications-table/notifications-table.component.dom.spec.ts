import {describe, it, expect, beforeEach, vi} from 'vitest';
import {DatePipe} from '@angular/common';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {provideNoopAnimations} from '@angular/platform-browser/animations';
import {TranslateModule} from '@ngx-translate/core';
import {NotificationLogRowModel, NotificationState} from '../../../../models';
import {NotificationsTableComponent} from './notifications-table.component';

const row = (id: number): NotificationLogRowModel => ({
  id,
  title: `Task ${id}`,
  body: 'Body',
  sdkSiteId: 10 + id,
  workerName: `Worker ${id}`,
  propertyId: 1,
  propertyName: 'Property',
  plannedStartUtc: '2026-12-01T09:00:00Z',
  sendAtUtc: '2026-12-01T08:45:00Z',
  sentAtUtc: '2026-12-01T08:45:02Z',
  withdrawnAtUtc: null,
  state: NotificationState.Sent,
  attempts: 1,
  lastError: null,
  createdAtUtc: '2026-11-30T12:00:00Z',
  updatedAtUtc: '2026-12-01T08:45:02Z',
});

/**
 * Row expansion: see the template comment.
 *
 * The page's own styling greys out the paginator's first/previous/next/last buttons by Material's disabled class
 * (they are "disabled interactive": aria-disabled, never :disabled). This pins that hook.
 */
describe('NotificationsTableComponent (DOM)', () => {
  let fixture: ComponentFixture<NotificationsTableComponent>;

  const navigation = () => ['first', 'previous', 'next', 'last'].map((name) =>
    fixture.nativeElement.querySelector(`.mat-mdc-paginator-navigation-${name}`) as HTMLButtonElement);

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot(), NotificationsTableComponent],
      providers: [provideNoopAnimations()],
    });
    fixture = TestBed.createComponent(NotificationsTableComponent);
  });

  it('disables every navigation button when everything fits on one page', () => {
    fixture.componentRef.setInput('total', 0);
    fixture.detectChanges();

    const buttons = navigation();
    expect(buttons.every((b) => b !== null)).toBe(true);
    for (const button of buttons) {
      expect(button.classList).toContain('mat-mdc-button-disabled');
      expect(button.getAttribute('aria-disabled')).toBe('true');
    }
  });

  it('enables next and last on the first of several pages, and keeps first and previous disabled', () => {
    fixture.componentRef.setInput('total', 60);
    fixture.componentRef.setInput('pageSize', 25);
    fixture.detectChanges();

    const [first, previous, next, last] = navigation();
    expect(first.classList).toContain('mat-mdc-button-disabled');
    expect(previous.classList).toContain('mat-mdc-button-disabled');
    expect(next.classList).not.toContain('mat-mdc-button-disabled');
    expect(last.classList).not.toContain('mat-mdc-button-disabled');
  });

  describe('row expansion', () => {
    const el = () => fixture.nativeElement as HTMLElement;
    const toggle = (id: number) => el().querySelector(`#notificationExpand-${id}`) as HTMLButtonElement;
    const timeline = (id: number) => el().querySelector(`#notificationTimeline-${id}`);
    const dataRow = (id: number) => toggle(id).closest('tr') as HTMLTableRowElement;
    const click = (target: Element) => {
      target.dispatchEvent(new MouseEvent('click', {bubbles: true}));
      fixture.detectChanges();
    };

    beforeEach(() => {
      fixture.componentRef.setInput('rows', [row(1), row(2)]);
      fixture.componentRef.setInput('total', 2);
      fixture.detectChanges();
    });

    it('gives every row a collapsed chevron toggle with a label, in its own column before the date', () => {
      for (const id of [1, 2]) {
        const button = toggle(id);
        expect(button).not.toBeNull();
        expect(button.getAttribute('aria-expanded')).toBe('false');
        expect(button.getAttribute('aria-label')).toBe('Show timeline');
        expect(button.textContent?.trim()).toBe('expand_more');
        expect(button.closest('td')?.classList).not.toContain('mat-column-sendAtUtc');
        expect(dataRow(id).querySelector('.mat-column-sendAtUtc')?.textContent?.trim()).toBe(
          new DatePipe('en-US').transform('2026-12-01T08:45:00Z', 'dd.MM.yyyy HH:mm'));
        expect(timeline(id)).toBeNull();
      }
    });

    it('opens the timeline with the chevron, flips it to expand_less, and closes it again', () => {
      click(toggle(1));
      expect(timeline(1)).not.toBeNull();
      expect(timeline(1)?.textContent).toContain('Timeline');
      expect(toggle(1).getAttribute('aria-expanded')).toBe('true');
      expect(toggle(1).getAttribute('aria-label')).toBe('Hide timeline');
      expect(toggle(1).textContent?.trim()).toBe('expand_less');
      expect(timeline(2)).toBeNull();

      click(toggle(1));
      expect(timeline(1)).toBeNull();
      expect(toggle(1).getAttribute('aria-expanded')).toBe('false');
      expect(toggle(1).textContent?.trim()).toBe('expand_more');
    });

    it('toggles exactly once per chevron click (the row click ignores clicks inside a button)', () => {
      const toggleSpy = vi.spyOn(fixture.componentInstance, 'toggle');
      click(toggle(1));
      expect(toggleSpy).toHaveBeenCalledTimes(1);
      expect(timeline(1)).not.toBeNull();
    });

    it('rebuilds the timeline when new rows reuse an id (filter change)', () => {
      click(toggle(1));
      expect(timeline(1)?.textContent).not.toContain('E_NEW');

      fixture.componentRef.setInput('rows', [
        {...row(1), state: NotificationState.Failed, attempts: 3, lastError: 'E_NEW'}, row(2)]);
      fixture.detectChanges();
      click(toggle(1));
      expect(timeline(1)?.textContent).toContain('E_NEW');
    });

    it('toggles when the row itself is clicked', () => {
      const cell = dataRow(2).querySelector('.mat-column-title') as HTMLElement;
      click(cell);
      expect(timeline(2)).not.toBeNull();
      expect(toggle(2).getAttribute('aria-expanded')).toBe('true');

      click(cell);
      expect(timeline(2)).toBeNull();
      expect(toggle(2).getAttribute('aria-expanded')).toBe('false');
    });

    it('does not toggle when the click ends a text selection', () => {
      const getSelection = vi.spyOn(window, 'getSelection').mockReturnValue({toString: () => 'Task 2'} as Selection);
      click(dataRow(2).querySelector('.mat-column-title') as HTMLElement);
      getSelection.mockRestore();
      expect(timeline(2)).toBeNull();
    });
  });
});
