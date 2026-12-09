import {CanDeactivateFn} from '@angular/router';
import {AdhocContainerComponent} from './components/adhoc-container/adhoc-container.component';

/** Leaving the Adhoc page with unsaved side-panel work asks "Kassér ændringer?" in the panel first. */
export const adhocLeaveGuard: CanDeactivateFn<AdhocContainerComponent> = (component) => component?.canLeave() ?? true;
