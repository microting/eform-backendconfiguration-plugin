import {Injectable} from '@angular/core';

/**
 * The property last shown in the tail-bite area, so a menu link (which carries no `?propertyId=`) opens the same one.
 * Kept for the app's lifetime, like Kemi's selected property in its store; a reload starts from the first property.
 */
@Injectable({providedIn: 'root'})
export class TailBiteLastProperty {
  propertyId: number | null = null;
}
