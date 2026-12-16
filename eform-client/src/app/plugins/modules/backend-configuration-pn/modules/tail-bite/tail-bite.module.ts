import {NgModule} from '@angular/core';
import {TailBiteRouting} from './tail-bite.routing';

/**
 * Tail biting (halebid) web admin (spec 2026-10-04-halebid-app-design, sub-project 3). Lazy child of the
 * plugin root at `tail-bite`; the pages are standalone components (see tail-bite.routing.ts), one per child of the
 * Halebid menu group, listed in shared/tail-bite-route.ts (TAIL_BITE_TABS).
 */
@NgModule({
  imports: [TailBiteRouting],
})
export class TailBiteModule {}
