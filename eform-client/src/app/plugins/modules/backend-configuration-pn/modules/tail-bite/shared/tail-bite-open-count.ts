import {Injectable} from '@angular/core';
import {Observable, Subject} from 'rxjs';

/**
 * Tells the tail-bite shell that a page changed the property's open outbreaks without navigating (closing an outbreak,
 * saving its assessment, cancelling a registration, which can close one), so the open-outbreak chip in the Outbreaks title reloads.
 */
@Injectable({providedIn: 'root'})
export class TailBiteOpenCountService {
  private readonly changes = new Subject<void>();
  readonly changed$: Observable<void> = this.changes.asObservable();

  refresh(): void {
    this.changes.next();
  }
}
