import {Component, Input, OnChanges, OnDestroy, SimpleChanges, inject} from '@angular/core';
import {Subscription} from 'rxjs';
import {ComplianceWorkerPhotoBlobs} from './worker-photo-blobs.service';

/**
 * A worker's photo (N7) as a round image; without one, or while it loads, or when it cannot be read, the projected
 * content (the login avatar image) is shown instead. The object URL is this component's own: made from the Blob, revoked
 * when the photo changes and on destroy.
 */
@Component({
  selector: 'app-compliance-worker-photo',
  template: `
    @if (url) {
      <img class="complianceWorkerPhoto" [class.complianceWorkerPhoto--large]="large" [src]="url" [alt]="alt"
           (error)="revoke()">
    } @else {
      <ng-content />
    }
  `,
  styles: [`
    :host {
      display: inline-flex;
      flex: none;
    }
    .complianceWorkerPhoto {
      display: block;
      width: 32px;
      height: 32px;
      border-radius: var(--radius-rounded-full, 50%);
      object-fit: cover;
    }
    .complianceWorkerPhoto--large {
      width: 64px;
      height: 64px;
    }
  `],
})
export class ComplianceWorkerPhotoComponent implements OnChanges, OnDestroy {
  private blobs = inject(ComplianceWorkerPhotoBlobs);

  @Input({required: true}) siteId!: number;
  @Input() photoKey?: string | null;
  /** Already translated. */
  @Input() alt = '';
  /** The 64 px avatar of the dialog; else the list's 32 px. */
  @Input() large = false;

  url: string | null = null;
  private sub?: Subscription;

  ngOnChanges(changes?: SimpleChanges): void {
    // Only a new site or photo means another image; a new alt text must not cancel the fetch.
    if (changes && !changes['siteId'] && !changes['photoKey']) {
      return;
    }
    this.release();
    if (!this.photoKey) {
      return;
    }
    this.sub = this.blobs.get(this.siteId, this.photoKey).subscribe({
      next: blob => (this.url = URL.createObjectURL(blob)),
      // The avatar image stays; the list is not toasted once per row.
      error: () => this.revoke(),
    });
  }

  ngOnDestroy(): void {
    this.release();
  }

  revoke(): void {
    if (this.url) {
      URL.revokeObjectURL(this.url);
      this.url = null;
    }
  }

  private release(): void {
    this.sub?.unsubscribe();
    this.revoke();
  }
}
