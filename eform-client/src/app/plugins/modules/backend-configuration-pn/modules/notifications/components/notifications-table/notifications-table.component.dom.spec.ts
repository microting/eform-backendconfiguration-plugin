import {describe, it, expect, beforeEach} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {provideNoopAnimations} from '@angular/platform-browser/animations';
import {TranslateModule} from '@ngx-translate/core';
import {NotificationsTableComponent} from './notifications-table.component';

/**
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
});
