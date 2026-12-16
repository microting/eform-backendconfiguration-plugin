import {Overlay} from '@angular/cdk/overlay';
import {DatePipe, DecimalPipe, NgFor, NgIf} from '@angular/common';
import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {MatButtonModule} from '@angular/material/button';
import {MatCardModule} from '@angular/material/card';
import {MatDialog} from '@angular/material/dialog';
import {MatIconModule} from '@angular/material/icon';
import {MatTableModule} from '@angular/material/table';
import {MatTooltipModule} from '@angular/material/tooltip';
import {ActivatedRoute, Router, RouterModule} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Subscription, catchError, combineLatest, distinctUntilChanged, finalize, forkJoin, map, of, switchMap, tap} from 'rxjs';
import {dialogConfigHelper} from 'src/app/common/helpers';
import {TailBiteAssignableWorker, TailBiteOccupancy, TailBiteOutbreakDetail, TailBiteRuleVersion} from '../../../../models';
import {BackendConfigurationPnTailBiteService} from '../../../../services';
import {openConfirm, whenRefused} from '../../shared/tail-bite-confirm';
import {TailBiteOpenCountService} from '../../shared/tail-bite-open-count';
import {OUTBREAK_STATUS_BADGE, OUTBREAK_STATUS_LABEL} from '../../shared/tail-bite-outbreak-status';
import {TailBitePhotoBlobs} from '../../shared/tail-bite-photo-blobs';
import {TAIL_BITE_BASE} from '../../shared/tail-bite-route';
import {describeRule} from '../../shared/tail-bite-rule-text';
import {TailBiteAssessmentFormComponent} from '../tail-bite-assessment-form/tail-bite-assessment-form.component';
import {TailBiteFollowUpsComponent} from '../tail-bite-follow-ups/tail-bite-follow-ups.component';
import {TailBitePhotoThumbComponent} from '../tail-bite-photo-thumb/tail-bite-photo-thumb.component';
import {TailBitePhotoViewerComponent, TailBitePhotoViewerData} from '../tail-bite-photo-viewer/tail-bite-photo-viewer.component';
import {askText} from '../tail-bite-text-dialog/tail-bite-text-dialog.component';
import {TailBiteOutbreakRowView, TailBiteOutbreakView, buildOutbreakView} from './tail-bite-outbreak-view';

/**
 * One outbreak: the registrations behind it, the risk assessment, the follow-ups and closing (manager only;
 * the server refuses everyone else with "Not found or no access."). The outbreak names its property: a link that
 * carries another property id is corrected to the outbreak's own, so the picker always shows the right property.
 */
@Component({
  selector: 'app-tail-bite-outbreak-detail',
  templateUrl: './tail-bite-outbreak-detail.component.html',
  imports: [DatePipe, DecimalPipe, NgFor, NgIf, RouterModule, MatButtonModule, MatCardModule, MatIconModule, MatTableModule,
    MatTooltipModule, TranslateModule, TailBiteAssessmentFormComponent, TailBiteFollowUpsComponent, TailBitePhotoThumbComponent],
  styles: [`
    .tail-bite-photo-button {
      display: block;
      padding: 0;
      border: 0;
      background: none;
      cursor: pointer;
      font: inherit;
      color: inherit;
      text-align: left;
    }
    .tail-bite-photo-small {
      width: 48px;
      height: 48px;
      flex: none;
    }
    .tail-bite-gallery {
      display: grid;
      grid-template-columns: repeat(auto-fill, minmax(120px, 1fr));
      gap: var(--spacing-md);
    }
    .tail-bite-gallery-item {
      display: flex;
      flex-direction: column;
      gap: var(--spacing-xs);
    }
    /* Square tiles: the thumbnail fills its box, so the gallery gives it a width-bound height. */
    .tail-bite-gallery-tile {
      height: auto;
      aspect-ratio: 1;
    }
  `],
})
export class TailBiteOutbreakDetailComponent implements OnInit, OnDestroy {
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private service = inject(BackendConfigurationPnTailBiteService);
  private dialog = inject(MatDialog);
  private overlay = inject(Overlay);
  private translate = inject(TranslateService);
  private openCount = inject(TailBiteOpenCountService);

  readonly base = TAIL_BITE_BASE;
  readonly statusLabel = OUTBREAK_STATUS_LABEL;
  readonly statusBadge = OUTBREAK_STATUS_BADGE;
  readonly columns = ['effectiveAt', 'location', 'minor', 'severe', 'actions', 'siteName', 'photos', 'cancel'];
  /** The Fotos column shows this many thumbnails of a registration, then "+n". */
  readonly photosShown = 3;
  outbreakId: number | null = null;
  propertyId: number | null = null;
  detail: TailBiteOutbreakDetail | null = null;
  view: TailBiteOutbreakView | null = null;
  workers: TailBiteAssignableWorker[] = [];
  /** The optional enrichments of the last load; a refused or failed refresh of one keeps these. */
  private occupancy: TailBiteOccupancy[] = [];
  /** This outbreak's fetched photos, shared by its thumbnails and the viewer; kept over a refresh, new per outbreak. */
  photoBlobs = this.newPhotoBlobs();
  private history: TailBiteRuleVersion[] = [];
  /** Single-flight: set while a cancel (with its reason dialog) or a close is running. */
  busy = false;
  /** True when the first load of this outbreak was refused or failed: the page says so instead of staying blank. */
  notFound = false;
  private redirected = false;
  /** Bumped by every request; an answer carrying an older number (other outbreak, older refresh, left page) is dropped. */
  private requestSeq = 0;
  private request?: Subscription;
  private sub?: Subscription;

  ngOnInit(): void {
    // The outbreak is the path's :id, its property the ?propertyId= (both change together on a redirect).
    this.sub = combineLatest([this.route.paramMap, this.route.queryParamMap]).pipe(
      map(([params, query]) => {
        const id = Number(params.get('id'));
        return {outbreakId: Number.isInteger(id) && id > 0 ? id : null, propertyId: Number(query.get('propertyId'))};
      }),
      distinctUntilChanged((a, b) => a.outbreakId === b.outbreakId && a.propertyId === b.propertyId),
    ).subscribe(({outbreakId, propertyId}) => {
      this.outbreakId = outbreakId;
      this.propertyId = propertyId;
      this.clearPage();
      this.load();
    });
  }

  ngOnDestroy(): void {
    this.requestSeq++;
    this.request?.unsubscribe();
    this.sub?.unsubscribe();
  }

  /** Forgets the outbreak so nothing of the previous one is visible while the next loads. */
  private clearPage(): void {
    this.requestSeq++;
    this.request?.unsubscribe();
    this.detail = null;
    this.view = null;
    this.workers = [];
    this.occupancy = [];
    this.history = [];
    this.notFound = false;
    this.photoBlobs = this.newPhotoBlobs();
  }

  private newPhotoBlobs(): TailBitePhotoBlobs {
    return new TailBitePhotoBlobs((uuid) => this.service.getPhotoBlob(uuid));
  }

  /** Called when a load ends without a page: only a first load (nothing shown yet, no redirect under way) is a "not found". */
  private loadFailed(seq: number): void {
    if (seq === this.requestSeq && !this.view && !this.redirected) {
      this.notFound = true;
    }
  }

  /** Refreshes the page. A refused or failed refresh keeps what is shown; only the first load starts (and stays) empty. */
  load(): void {
    const id = this.outbreakId;
    if (id === null) {
      return;
    }
    const seq = ++this.requestSeq;
    this.redirected = false;
    this.request?.unsubscribe();
    this.request = forkJoin({detail: this.service.getOutbreak(id), regs: this.service.getOutbreakRegistrations(id)})
      .pipe(
        switchMap(({detail, regs}) => {
          if (seq !== this.requestSeq || !detail?.success || !regs?.success) {
            return of(null);
          }
          const propertyId = regs.model.propertyId;
          if (propertyId !== this.propertyId) {
            // The URL names another property: move to the outbreak's own; the route change reloads.
            this.redirected = true;
            this.router.navigate([TAIL_BITE_BASE, 'outbreaks', id], {queryParams: {propertyId}, replaceUrl: true});
            return of(null);
          }
          return forkJoin({
            tree: this.service.getTree(propertyId),
            // The rest only enriches the page: a failed call is treated like a refused one.
            // Manager-checked, names only; not getWorkers, which needs the worker-update permission a manager may lack.
            workers: this.service.getAssignableWorkers(propertyId).pipe(catchError(() => of(null))),
            occupancy: this.service.getOccupancy(propertyId).pipe(catchError(() => of(null))),
            history: this.service.getRuleHistory(detail.model.ruleId).pipe(catchError(() => of(null))),
          }).pipe(map((rest) => ({detail: detail.model, regs: regs.model, ...rest})));
        }),
      )
      .subscribe({
        next: (data) => {
          if (seq !== this.requestSeq) {
            return;
          }
          if (!data?.tree?.success) {
            this.loadFailed(seq);
            return;
          }
          this.notFound = false;
          this.detail = data.detail;
          // An enrichment that is refused or fails keeps what is shown (nothing on a first load), so known
          // responsible people are not turned into "#id" or "No longer on the property" by a hiccup.
          if (data.workers?.success) {
            this.workers = data.workers.model;
          }
          if (data.occupancy?.success) {
            this.occupancy = data.occupancy.model;
          }
          if (data.history?.success) {
            this.history = data.history.model;
          }
          this.view = buildOutbreakView(data.detail, data.regs, data.tree.model, this.occupancy, this.history,
            this.translate.instant('Deleted location'));
        },
        // A failed refresh keeps what is shown; the API service already toasts the error.
        error: () => this.loadFailed(seq),
      });
  }

  get ruleText(): string {
    return this.view?.rule ? describeRule(this.translate, this.view.rule) : '';
  }

  /** Mirrors TailBiteOutbreakService.Close: assessed, no open follow-up, not closed already. */
  get canClose(): boolean {
    return this.view?.status === 'readyToClose';
  }

  /** The translation key saying why closing is not possible yet; null when it is, or when the outbreak is closed. */
  get closeBlockedReason(): string | null {
    switch (this.view?.status) {
      case 'needsAssessment':
        return 'Save the risk assessment before closing.';
      case 'followUp':
        return 'Can be closed when every follow-up is done or withdrawn.';
      default:
        return null;
    }
  }

  /** Asks first. A refusal or failure reloads (the page may be out of date) and leaves the dialog open for a retry. */
  close(): void {
    const detail = this.detail;
    if (this.busy || !this.canClose || !detail || !this.view) {
      return;
    }
    openConfirm(this.dialog, this.overlay, {
      headerText: this.translate.instant('Close outbreak'), itemLabel: this.translate.instant('Location'), itemName: this.view.title,
      confirmText: this.translate.instant('Close outbreak'), confirmId: 'tailBiteCloseConfirm',
    }, () => {
      this.busy = true;
      return this.service.closeOutbreak(detail.summary.id).pipe(
        tap({
          next: (res) => {
            if (!res?.success) {
              this.load();
            }
          },
          error: () => this.load(),
        }),
        finalize(() => (this.busy = false)),
      );
    }).subscribe({next: () => this.reloadAfterChange(), error: () => undefined});
  }

  /** The assessment form emits `saved` only after the server accepted it. */
  assessmentSaved(): void {
    this.reloadAfterChange();
  }

  /** After an accepted close, assessment save or cancel: reloads the page and the shell's open-outbreaks badge. */
  private reloadAfterChange(): void {
    this.load();
    this.openCount.refresh();
  }

  /** Opens the viewer on a photo; previous/next walk the whole gallery. */
  openPhoto(photoUuid: string): void {
    const items = this.view?.gallery ?? [];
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

  /**
   * The reason dialog keeps the page busy; dismissing it completes without a value, which only frees the page. A refusal
   * reloads underneath and keeps the dialog open with the typed reason.
   */
  cancelRegistration(row: TailBiteOutbreakRowView): void {
    if (this.busy) {
      return;
    }
    this.busy = true;
    askText(this.dialog, this.overlay, {title: this.translate.instant('Cancel registration'), label: 'Reason', maxLength: 1000},
      (reason) => this.service.cancelRegistration(row.registrationId, reason).pipe(whenRefused(() => this.load())))
      .pipe(finalize(() => (this.busy = false)))
      .subscribe(() => this.reloadAfterChange());
  }
}
