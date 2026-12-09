import {Component, ElementRef, HostListener, OnDestroy, OnInit} from '@angular/core';
import {FormControl, FormsModule, ReactiveFormsModule} from '@angular/forms';
import {TranslatePipe} from '@ngx-translate/core';
import {MatDialog} from '@angular/material/dialog';
import {ComponentType} from '@angular/cdk/portal';
import {Overlay} from '@angular/cdk/overlay';
import {dialogConfigHelper} from 'src/app/common/helpers';
import {Subscription, debounceTime, distinctUntilChanged} from 'rxjs';
import {AutoUnsubscribe} from 'ngx-auto-unsubscribe';
import {AdhocAreaModel, AdhocTagModel, AdhocWorkerModel} from '../../../../models';
import {AdhocFiltrationModel} from '../../../../state';
import {BackendConfigurationPnAdhocService} from '../../../../services';
import {AdhocStateService, isAdhocAccessDenied} from '../store';
import {AdhocAreaCreateModalComponent} from '../adhoc-area-create-modal/adhoc-area-create-modal.component';
import {AdhocAreaAdminModalComponent} from '../adhoc-area-admin-modal/adhoc-area-admin-modal.component';
import {NgIf, NgFor} from '@angular/common';
import {MatIcon} from '@angular/material/icon';
import {MatIconButton, MatButton} from '@angular/material/button';
import {MatFormField, MatLabel} from '@angular/material/form-field';
import {MatInput} from '@angular/material/input';
import {MtxSelect} from '@ng-matero/extensions/select';
import {MatTooltip} from '@angular/material/tooltip';
import {MatCheckbox} from '@angular/material/checkbox';
import {MatButtonToggleGroup, MatButtonToggle} from '@angular/material/button-toggle';
import {PropertySelectWidthDirective} from '../../../../directives';

/**
 * Toolbar filters for the "Adhoc overblik" table (M5/F6), rendered inline
 * in the container's `eform-sub-header` card via the plugin's
 * `.filters-inline` display:contents convention (see
 * task-management-filters / documents-filters): tag filter popup (OG/ELLER + inline
 * create/delete - "Administrer/opret tags" per the plan, kept inline
 * rather than as separate modal components since none are named in the F6
 * file list), debounced search, property select, dependent area select,
 * and the "Tildelt" assignee select (M6 Web 1; the tabs in the container
 * replaced the old status select).
 *
 * `EformSharedTagsModule`'s `EformsTagsComponent` was considered (per the
 * plan's own VERIFY-AT-EXECUTION note) but doesn't fit: it drives a
 * flat-list tag-management dialog against the global `EformTagService`,
 * with no AND/OR filter semantics and no notion of "selected for this
 * filter" - building a small custom popup here is simpler and correct.
 */
@AutoUnsubscribe()
@Component({
  selector: 'app-adhoc-filters',
  imports: [NgIf, NgFor, FormsModule, ReactiveFormsModule, TranslatePipe, MatIcon, MatIconButton, MatButton, MatFormField, MatLabel, MatInput, MtxSelect, MatTooltip, MatCheckbox, MatButtonToggleGroup, MatButtonToggle, PropertySelectWidthDirective],
  templateUrl: './adhoc-filters.component.html',
  styleUrls: ['./adhoc-filters.component.scss'],
})
export class AdhocFiltersComponent implements OnInit, OnDestroy {
  searchControl = new FormControl('');
  tagPopupOpen = false;
  newTagName = '';
  areas: AdhocAreaModel[] = [];
  /**
   * The "Tildelt" options: the selected property's workers, else every worker the caller can see. A field (not a
   * getter) so ng-select keeps one array reference between change-detection passes.
   */
  assigneeOptions: AdhocWorkerModel[] = [];

  searchSub$: Subscription;
  areasSub$: Subscription;
  assigneesSub$: Subscription;
  createTagSub$: Subscription;
  deleteTagSub$: Subscription;
  loadTagsSub$: Subscription;

  constructor(
    public adhocStateService: AdhocStateService,
    private adhocService: BackendConfigurationPnAdhocService,
    private elementRef: ElementRef,
    private dialog: MatDialog,
    private overlay: Overlay,
  ) {
  }

  get currentFilters(): AdhocFiltrationModel {
    return this.adhocStateService.currentFilters;
  }

  ngOnInit(): void {

    this.searchControl.setValue(this.currentFilters.search, {emitEvent: false});
    this.searchSub$ = this.searchControl.valueChanges
      .pipe(debounceTime(500), distinctUntilChanged())
      .subscribe((value) => this.adhocStateService.updateFilters({search: value ?? ''}));

    if (this.currentFilters.propertyId != null) {
      this.loadAreas(this.currentFilters.propertyId);
    }
    this.loadAssignees(this.currentFilters.propertyId);
  }

  ngOnDestroy(): void {
  }

  @HostListener('document:click', ['$event'])
  onDocumentClick(event: MouseEvent): void {
    if (this.tagPopupOpen && !this.elementRef.nativeElement.contains(event.target)) {
      this.tagPopupOpen = false;
    }
  }

  // -----------------------------------------------------------------
  // Property / area / assignee
  // -----------------------------------------------------------------

  onPropertyChange(propertyId: number | null): void {
    this.adhocStateService.updateFilters({propertyId, areaId: null});
    if (propertyId != null) {
      this.loadAreas(propertyId);
    } else {
      this.areas = [];
    }
    this.loadAssignees(propertyId, true);
  }

  /**
   * Loads the "Tildelt" options for the property (or all of them). After a property change, an assignee who does not
   * work on the new property is cleared, so the list never filters on a person the select cannot show.
   */
  private loadAssignees(propertyId: number | null, clearMissing = false): void {
    const workers$ = propertyId != null
      ? this.adhocStateService.getWorkersForProperty(propertyId)
      : this.adhocStateService.getAllWorkers();
    // Only the latest property counts: a late reply for the previous choice must not overwrite it.
    this.assigneesSub$?.unsubscribe();
    this.assigneesSub$ = workers$.subscribe({
      next: (workers) => {
        this.assigneeOptions = workers;
        const siteId = this.currentFilters.assigneeSiteId;
        if (clearMissing && siteId != null && !workers.some((w) => w.workerId === siteId)) {
          this.adhocStateService.updateFilters({assigneeSiteId: null});
        }
      },
      // A 403 shows the container's no-access state; other failures were already shown by HttpErrorInterceptor.
      error: (err: unknown) => {
        if (isAdhocAccessDenied(err)) {
          this.adhocStateService.accessDenied = true;
        }
      },
    });
  }

  onAssigneeChange(siteId: number | null): void {
    this.adhocStateService.updateFilters({assigneeSiteId: siteId ?? null});
  }

  private loadAreas(propertyId: number): void {
    this.areasSub$ = this.adhocStateService.getAreasForProperty(propertyId).subscribe((areas) => (this.areas = areas));
  }

  onAreaChange(areaId: number | null): void {
    this.adhocStateService.updateFilters({areaId});
  }

  openAreaCreateModal(): void {
    this.openAreaModal(AdhocAreaCreateModalComponent, 400);
  }

  openAreaAdminModal(): void {
    this.openAreaModal(AdhocAreaAdminModalComponent, 440);
  }

  private openAreaModal(component: ComponentType<unknown>, minWidth: number): void {
    const propertyId = this.currentFilters.propertyId;
    if (propertyId == null) {
      return;
    }
    this.dialog
      .open(component, {
        ...dialogConfigHelper(this.overlay, {propertyId, propertyName: this.propertyName(propertyId)}),
        minWidth,
      })
      .afterClosed()
      .subscribe((changed) => {
        if (changed) {
          this.loadAreas(propertyId);
        }
      });
  }

  private propertyName(propertyId: number): string {
    return this.adhocStateService.properties.find((p) => p.id === propertyId)?.name ?? '';
  }

  // -----------------------------------------------------------------
  // Tags (filter popup: OG/ELLER + inline create/delete)
  // -----------------------------------------------------------------

  toggleTagPopup(): void {
    this.tagPopupOpen = !this.tagPopupOpen;
  }

  isTagSelected(tagId: number): boolean {
    return this.currentFilters.tagIds.includes(tagId);
  }

  onToggleTag(tagId: number): void {
    const current = this.currentFilters.tagIds;
    const next = current.includes(tagId) ? current.filter((id) => id !== tagId) : [...current, tagId];
    this.adhocStateService.updateFilters({tagIds: next});
  }

  onTagLogicChange(tagLogic: AdhocFiltrationModel['tagLogic']): void {
    this.adhocStateService.updateFilters({tagLogic});
  }

  onCreateTag(): void {
    const name = this.newTagName.trim();
    if (!name) {
      return;
    }
    this.createTagSub$ = this.adhocService.createTag(name).subscribe((res) => {
      if (res && res.success) {
        this.newTagName = '';
        this.loadTagsSub$ = this.adhocStateService.loadTags().subscribe();
      }
    });
  }

  onDeleteTag(tag: AdhocTagModel): void {
    this.deleteTagSub$ = this.adhocService.deleteTag(tag.id).subscribe((res) => {
      if (res && res.success) {
        if (this.isTagSelected(tag.id)) {
          this.onToggleTag(tag.id);
        }
        this.loadTagsSub$ = this.adhocStateService.loadTags().subscribe();
      }
    });
  }
}
