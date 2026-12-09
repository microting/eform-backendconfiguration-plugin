import {Injectable, inject} from '@angular/core';
import {CanDeactivateFn} from '@angular/router';

/**
 * Where the Adhoc page registers its "may I leave?" check (AdhocContainerComponent.canLeave). A guard on a child
 * route gets no component of the page, so the check is looked up here instead.
 */
@Injectable({providedIn: 'root'})
export class AdhocLeaveService {
  private check: (() => boolean | Promise<boolean>) | null = null;
  /** The answer being waited for: leaving the page deactivates the list route and the page route in one go. */
  private pending: Promise<boolean> | null = null;

  register(check: () => boolean | Promise<boolean>): void {
    this.check = check;
  }

  unregister(check: () => boolean | Promise<boolean>): void {
    if (this.check === check) {
      this.check = null;
    }
  }

  /** Both guards of one navigation share one question (a second ask would answer the first with "stay"). */
  canLeave(): boolean | Promise<boolean> {
    if (this.pending) {
      return this.pending;
    }
    const answer = this.check ? this.check() : true;
    if (answer instanceof Promise) {
      const pending = answer.finally(() => {
        if (this.pending === pending) {
          this.pending = null;
        }
      });
      this.pending = pending;
      return pending;
    }
    return answer;
  }
}

/**
 * Leaving the list (to Regler, by back/forward, or off the Adhoc page) with unsaved side-panel work asks
 * "Kassér ændringer?" in the panel first. On the page route and on the list's own empty-path child route.
 */
export const adhocLeaveGuard: CanDeactivateFn<unknown> = () => inject(AdhocLeaveService).canLeave();
