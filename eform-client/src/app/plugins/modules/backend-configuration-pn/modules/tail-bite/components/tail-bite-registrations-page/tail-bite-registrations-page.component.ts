import {Overlay} from '@angular/cdk/overlay';
import {NgFor, NgIf} from '@angular/common';
import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatButtonModule} from '@angular/material/button';
import {MatCardModule} from '@angular/material/card';
import {MatDatepickerModule} from '@angular/material/datepicker';
import {MatDialog} from '@angular/material/dialog';
import {MatFormFieldModule} from '@angular/material/form-field';
import {MatIconModule} from '@angular/material/icon';
import {MatInputModule} from '@angular/material/input';
import {MatPaginatorModule, PageEvent} from '@angular/material/paginator';
import {MatSlideToggleModule} from '@angular/material/slide-toggle';
import {MatTableModule} from '@angular/material/table';
import {MatTooltipModule} from '@angular/material/tooltip';
import {ActivatedRoute, RouterModule} from '@angular/router';
import {MtxSelectModule} from '@ng-matero/extensions/select';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {addDays} from 'date-fns';
import {Subscription, defaultIfEmpty, finalize, forkJoin} from 'rxjs';
import {dialogConfigHelper} from 'src/app/common/helpers';
import {TailBiteLocationTree} from '../../../../models';
import {BackendConfigurationPnTailBiteService} from '../../../../services';
import {whenRefused} from '../../shared/tail-bite-confirm';
import {copenhagenDateTime, toDateOnly} from '../../shared/tail-bite-dates';
import {memoize} from '../../shared/tail-bite-memo';
import {TailBiteOpenCountService} from '../../shared/tail-bite-open-count';
import {TailBitePhotoBlobs} from '../../shared/tail-bite-photo-blobs';
import {TAIL_BITE_BASE, propertyIdParam} from '../../shared/tail-bite-route';
import {liveNodes, orderedNodes, pathOptions} from '../../shared/tail-bite-tree';
import {TailBitePhotoThumbComponent} from '../tail-bite-photo-thumb/tail-bite-photo-thumb.component';
import {TailBitePhotoViewerComponent, TailBitePhotoViewerData} from '../tail-bite-photo-viewer/tail-bite-photo-viewer.component';
import {askText} from '../tail-bite-text-dialog/tail-bite-text-dialog.component';
import {TailBiteRegistrationListRow, registrationGallery, registrationRows} from './tail-bite-registration-rows';

/** The filter a list was loaded with; a refused or failed load puts the controls back to it. */
interface RegistrationFilter {
  from: Date;
  to: Date;
  locationId: number | null;
  showCancelled: boolean;
  pageIndex: number;
  pageSize: number;
}

/** The days the period covers by default: today and the 29 before it, as the server defaults. */
const DEFAULT_PERIOD_DAYS = 30;

/**
 * Every registration of the property in the URL (manager only; owner decision D2), newest first, a page at a time. Imported
 * old registrations are listed and marked (D4). A manager can cancel a registration here as on the outbreak page.
 */
@Component({
  selector: 'app-tail-bite-registrations-page',
  templateUrl: './tail-bite-registrations-page.component.html',
  imports: [NgFor, NgIf, FormsModule, RouterModule, MatButtonModule, MatCardModule, MatDatepickerModule, MatFormFieldModule,
    MatIconModule, MatInputModule, MatPaginatorModule, MatSlideToggleModule, MatTableModule, MatTooltipModule, MtxSelectModule,
    TranslateModule, TailBitePhotoThumbComponent],
})
export class TailBiteRegistrationsPageComponent implements OnInit, OnDestroy {
  private service = inject(BackendConfigurationPnTailBiteService);
  private route = inject(ActivatedRoute);
  private dialog = inject(MatDialog);
  private overlay = inject(Overlay);
  private translate = inject(TranslateService);
  private openCount = inject(TailBiteOpenCountService);

  readonly base = TAIL_BITE_BASE;
  readonly columns = ['effectiveAt', 'location', 'minor', 'severe', 'actions', 'siteName', 'photos', 'outbreaks', 'status'];
  readonly pageSizeOptions = [25, 50, 100, 200];
  /** The Photos column shows this many thumbnails of a registration, then "+n". */
  readonly photosShown = 3;
  readonly dateTime = copenhagenDateTime;

  filter: RegistrationFilter = TailBiteRegistrationsPageComponent.defaultFilter();
  private shownFilter: RegistrationFilter | null = null;
  rows: TailBiteRegistrationListRow[] = [];
  total = 0;
  tree: TailBiteLocationTree | null = null;
  /** True once a list for the current property and filter has arrived; "no registrations" is only said then. */
  loaded = false;
  /** Single-flight: set while a cancel (with its reason dialog) is running. */
  busy = false;
  photoBlobs = this.newPhotoBlobs();
  private propertyId: number | null = null;
  /** Bumped by every request; an answer carrying an older number (old property, old filter, older refresh) is dropped. */
  private requestSeq = 0;
  private subs = new Subscription();
  private request?: Subscription;

  // Bound to an mtx-select: keeps its reference until the tree changes (see memoize).
  private readonly locationOptionsOf = memoize((tree: TailBiteLocationTree | null) => {
    const nodes = liveNodes(tree);
    return pathOptions(orderedNodes(nodes), nodes);
  });

  get locationOptions() {
    return this.locationOptionsOf(this.tree);
  }

  private static defaultFilter(): RegistrationFilter {
    const today = new Date();
    today.setHours(0, 0, 0, 0);
    return {from: addDays(today, 1 - DEFAULT_PERIOD_DAYS), to: today, locationId: null, showCancelled: false, pageIndex: 0, pageSize: 50};
  }

  ngOnInit(): void {
    this.subs.add(
      propertyIdParam(this.route).subscribe((id) => {
        this.propertyId = id;
        this.clearPage();
        this.load();
      }),
    );
  }

  ngOnDestroy(): void {
    this.requestSeq++;
    this.request?.unsubscribe();
    this.subs.unsubscribe();
  }

  /** Forgets the property's list and filter, so nothing stale is visible while the next one loads. */
  private clearPage(): void {
    this.rows = [];
    this.total = 0;
    this.tree = null;
    this.loaded = false;
    this.filter = TailBiteRegistrationsPageComponent.defaultFilter();
    this.shownFilter = null;
    this.photoBlobs = this.newPhotoBlobs();
  }

  private newPhotoBlobs(): TailBitePhotoBlobs {
    return new TailBitePhotoBlobs((uuid) => this.service.getPhotoBlob(uuid));
  }

  /**
   * A changed filter starts again on the first page. A period that is incomplete or ends before it starts is kept in the
   * controls but not sent.
   */
  setFilter(change: Partial<Pick<RegistrationFilter, 'from' | 'to' | 'locationId' | 'showCancelled'>>): void {
    this.filter = {...this.filter, ...change, pageIndex: 0};
    if (this.filter.from && this.filter.to && this.filter.from <= this.filter.to) {
      this.load();
    }
  }

  pageChanged(event: PageEvent): void {
    this.filter = {...this.filter, pageIndex: event.pageIndex, pageSize: event.pageSize};
    this.load();
  }

  /**
   * Refreshes the list. A refused or failed refresh keeps what is shown and puts the controls back to the filter it was
   * loaded with, so the controls always match the rows; only the first load starts (and stays) empty.
   */
  load(): void {
    const propertyId = this.propertyId;
    if (propertyId === null) {
      return;
    }
    const seq = ++this.requestSeq;
    // setFilter and pageChanged replace the filter, never change it in place, so this keeps the one sent.
    const filter = this.filter;
    this.request?.unsubscribe();
    // The host's error interceptor answers a 404 by completing without a value: forkJoin would then complete empty too.
    this.request = forkJoin([
      this.service.getRegistrations(propertyId, {
        from: toDateOnly(filter.from), to: toDateOnly(filter.to), locationId: filter.locationId,
        includeCancelled: filter.showCancelled, page: filter.pageIndex + 1, pageSize: filter.pageSize,
      }).pipe(defaultIfEmpty(null)),
      this.service.getTree(propertyId).pipe(defaultIfEmpty(null)),
    ]).subscribe({
      next: ([list, tree]) => {
        if (seq !== this.requestSeq) {
          return;
        }
        if (list?.success && tree?.success) {
          this.tree = tree.model;
          this.rows = registrationRows(list.model, tree.model.locations, tree.model.actionTypes, this.translate.instant('Deleted location'));
          this.total = list.model.total;
          this.shownFilter = filter;
          this.loaded = true;
        } else {
          this.restoreFilter();
        }
      },
      // The API service already toasts the error.
      error: () => {
        if (seq === this.requestSeq) {
          this.restoreFilter();
        }
      },
    });
  }

  private restoreFilter(): void {
    if (this.shownFilter) {
      this.filter = this.shownFilter;
    }
  }

  /** Opens the viewer on a photo; previous/next walk every photo on the page. */
  openPhoto(photoUuid: string): void {
    const items = registrationGallery(this.rows);
    const index = items.findIndex((item) => item.uuid === photoUuid);
    if (index < 0) {
      return;
    }
    this.dialog.open<TailBitePhotoViewerComponent, TailBitePhotoViewerData>(TailBitePhotoViewerComponent, {
      ...dialogConfigHelper(this.overlay, {items, index, blobs: this.photoBlobs}),
      disableClose: false,
      width: '880px',
      maxWidth: '95vw',
    });
  }

  /** As on the outbreak page: a reason is required; a refusal reloads underneath and keeps the dialog open for a retry. */
  cancelRegistration(row: TailBiteRegistrationListRow): void {
    if (this.busy) {
      return;
    }
    this.busy = true;
    askText(this.dialog, this.overlay, {title: this.translate.instant('Cancel registration'), label: 'Reason', maxLength: 1000},
      (reason) => this.service.cancelRegistration(row.registrationId, reason).pipe(whenRefused(() => this.load())))
      .pipe(finalize(() => (this.busy = false)))
      .subscribe(() => {
        this.load();
        // A cancel can close an outbreak: the shell reloads its open-outbreaks badge.
        this.openCount.refresh();
      });
  }
}
