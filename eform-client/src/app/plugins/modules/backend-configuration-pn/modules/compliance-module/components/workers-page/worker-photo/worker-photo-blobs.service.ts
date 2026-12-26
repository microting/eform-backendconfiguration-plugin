import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {TailBitePhotoBlobs} from '../../../../tail-bite/shared/tail-bite-photo-blobs';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';

/**
 * The workers' photos (N7), one fetch per photo for the list and the dialog. Keyed by site and photo key: a new upload
 * has a new key, so a cached Blob is never an older photo. Blobs only; each image owns its object URL.
 */
@Injectable({providedIn: 'root'})
export class ComplianceWorkerPhotoBlobs {
  private service = inject(ComplianceWorkersService);
  /** Keys are "{siteId}/{photoKey}"; the fetch reads the site back from the key it was given. */
  private blobs = new TailBitePhotoBlobs(key => this.service.photo(Number(key.split('/', 1)[0])));

  get(siteId: number, photoKey: string): Observable<Blob> {
    return this.blobs.get(`${siteId}/${photoKey}`);
  }
}
