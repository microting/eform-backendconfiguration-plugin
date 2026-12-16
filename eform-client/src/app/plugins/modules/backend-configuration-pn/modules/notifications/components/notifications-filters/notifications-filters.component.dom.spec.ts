import {describe, it, expect, beforeEach} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {provideNoopAnimations} from '@angular/platform-browser/animations';
import {TranslateModule} from '@ngx-translate/core';
import {NotificationDispatchKind} from '../../../../models';
import {NotificationsFilterValue, NotificationsFiltersComponent} from './notifications-filters.component';

/** The type filter: task reminders and the five visible push kinds, emitted with the other filters. */
describe('NotificationsFiltersComponent (type)', () => {
  let fixture: ComponentFixture<NotificationsFiltersComponent>;

  beforeEach(() => {
    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot(), NotificationsFiltersComponent],
      providers: [provideNoopAnimations()],
    });
    fixture = TestBed.createComponent(NotificationsFiltersComponent);
    fixture.detectChanges();
  });

  it('renders a type filter with every overview kind, and none of the silent ones', () => {
    const el = fixture.nativeElement as HTMLElement;
    expect(el.querySelector('#notificationsKindFilter')).not.toBeNull();
    expect(fixture.componentInstance.kindOptions.map((o) => o.kind)).toEqual([
      NotificationDispatchKind.TaskReminder, NotificationDispatchKind.TailBiteOutbreak,
      NotificationDispatchKind.AdhocReminder, NotificationDispatchKind.TailBiteDailyReminder,
      NotificationDispatchKind.ChemicalAlert, NotificationDispatchKind.ChemicalAlertSummary,
    ]);
  });

  it('starts with no type chosen and emits the chosen types', () => {
    const emitted: NotificationsFilterValue[] = [];
    fixture.componentInstance.filtersChanged.subscribe((v) => emitted.push(v));
    expect(fixture.componentInstance.filters.kinds).toEqual([]);

    fixture.componentInstance.filters.kinds = [NotificationDispatchKind.AdhocReminder];
    fixture.componentInstance.emit();

    expect(emitted.at(-1)?.kinds).toEqual([NotificationDispatchKind.AdhocReminder]);
  });
});
