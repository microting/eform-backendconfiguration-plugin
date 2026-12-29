import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatButton, MatIconButton} from '@angular/material/button';
import {MatCard} from '@angular/material/card';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {RouterLink} from '@angular/router';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, catchError, forkJoin, map, of} from 'rxjs';
import {
  GROUP_DESCRIPTION_MAX_LENGTH,
  GROUP_NAME_MAX_LENGTH,
  MiljoeteamStatusModel,
  TextKey,
  WorkerGroupRow,
  coverageText,
  groupSubtitle,
} from '../../models/compliance-worker-groups.models';
import {WorkerListRow, WorkerRoleModel, workerFullName} from '../../models/compliance-workers.models';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {ComplianceWorkerGroupsService} from '../../services/compliance-worker-groups.service';
import {ComplianceWorkersService} from '../../services/compliance-workers.service';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {CompliancePageTitleComponent} from '../page-title/page-title.component';
import {
  ComplianceStandardGroupsDialogComponent,
} from './standard-groups-dialog/standard-groups-dialog.component';

/** Shown when the groups did not arrive (a refusal without a reason, or no answer at all). */
export const GROUPS_LOAD_ERROR = 'Compliance groups: The groups could not be loaded';

/** R9's Medarbejdere page. */
export const WORKERS_PAGE_LINK = `${COMPLIANCE_MODULE_URL}/workers/overview`;

/**
 * "Grupper" of Compliance (ny) (spec R11, laid out as Skallen in MM-6): the list card on the left (Miljøteam first,
 * locked), the panel card of the chosen group on the right with Slet in its header, Navn, Ansvarsområde and Gem (text
 * only for the locked Miljøteam), the read-only "Åbne opgaver i Kontroller – hvem kan løse dem", its members with ×,
 * and "Alle medarbejdere" with a search, a Rolle filter and Tilføj. "Ny gruppe" uses the same panel. Opening the page
 * ensures Miljøteam (M9); a Miljøteam deleted outside the plugin is offered "Opret Miljøteam igen".
 */
@Component({
  selector: 'app-compliance-worker-groups-page',
  imports: [FormsModule, MatButton, MatCard, MatIcon, MatIconButton, RouterLink, TranslatePipe,
    CompliancePageTitleComponent],
  templateUrl: './worker-groups-page.component.html',
})
export class ComplianceWorkerGroupsPageComponent implements OnInit {
  private service = inject(ComplianceWorkerGroupsService);
  private workersService = inject(ComplianceWorkersService);
  private dialog = inject(MatDialog);

  readonly nameMaxLength = GROUP_NAME_MAX_LENGTH;
  readonly descriptionMaxLength = GROUP_DESCRIPTION_MAX_LENGTH;
  readonly coverage = coverageText;
  readonly subtitle = groupSubtitle;
  readonly workersLink = WORKERS_PAGE_LINK;
  readonly fullName = workerFullName;

  groups: WorkerGroupRow[] = [];
  workers: WorkerListRow[] = [];
  /** The Rolle filter's options: the roles the active workers have, by name. */
  roles: RoleOption[] = [];
  miljoeteam: MiljoeteamStatusModel | null = null;
  loaded = false;
  /** The group shown on the right; null with `creating` false shows nothing. */
  selectedTagId: number | null = null;
  creating = false;
  name = '';
  description = '';
  search = '';
  /** The Rolle filter of "Alle medarbejdere"; null is "Rolle: alle". */
  roleId: number | null = null;
  saving = false;
  /** "Slet" of the selected group waits for confirmation. */
  deleting = false;
  error: string | null = null;
  message: TextKey | null = null;

  ngOnInit(): void {
    // Ensure first (it may create Miljøteam), then the list shows it.
    this.service.ensureMiljoeteam().pipe(requireSuccess(), catchError(() => of(null))).subscribe(result => {
      this.miljoeteam = result?.model ?? null;
      this.reload();
    });
  }

  get selected(): WorkerGroupRow | null {
    return this.groups.find(g => g.tagId === this.selectedTagId) ?? null;
  }

  get deletedOutside(): boolean {
    return this.miljoeteam?.state === 'deletedOutside';
  }

  /** "Alle medarbejdere": active workers not in the group, filtered by name or initials and by role. */
  get candidates(): WorkerListRow[] {
    const group = this.selected;
    if (!group) {
      return [];
    }
    const members = new Set(group.members.map(m => m.siteId));
    const search = this.search.trim().toLocaleLowerCase();
    return this.workers.filter(w => !members.has(w.siteId))
      .filter(w => this.roleId == null || w.roleId === this.roleId)
      .filter(w => !search || `${workerFullName(w)} ${w.initials ?? ''}`.toLocaleLowerCase().includes(search));
  }

  /** A candidate's role and their other groups ("Medarbejder · Verify Team"). */
  candidateDetail(worker: WorkerListRow): string {
    return [worker.roleName, ...worker.tags.filter(t => t.id !== this.selectedTagId).map(t => t.name)]
      .filter(Boolean).join(' · ');
  }

  get canSave(): boolean {
    return !this.saving && !!this.name.trim();
  }

  isKey(value: TextKey | string | null): value is TextKey {
    return typeof value === 'object' && value !== null;
  }

  select(group: WorkerGroupRow): void {
    this.show(group);
    this.search = '';
    this.roleId = null;
    this.error = null;
  }

  startCreate(): void {
    this.creating = true;
    this.deleting = false;
    this.selectedTagId = null;
    this.name = '';
    this.description = '';
    this.error = null;
    this.message = null;
  }

  cancelCreate(): void {
    this.creating = false;
    const first = this.groups[0];
    if (first) {
      this.select(first);
    }
  }

  save(): void {
    if (!this.canSave) {
      return;
    }
    const model = {name: this.name.trim(), description: this.description.trim() || null};
    const creating = this.creating;
    const call: Observable<{tagId: number | null}> = creating
      ? this.service.create(model).pipe(requireSuccess(), map(r => ({tagId: r.model?.tagId ?? null})))
      : this.service.update(this.selectedTagId!, model).pipe(requireSuccess(), map(() => ({tagId: this.selectedTagId})));
    this.run(call, result => {
      this.message = creating
        ? {key: 'Compliance groups: {{name}} is created. Press Add next to the workers who should be in it.',
          params: {name: model.name}}
        : {key: 'Compliance groups: Saved'};
      this.creating = false;
      this.reload(result.tagId);
    });
  }

  askDelete(): void {
    this.error = null;
    this.deleting = true;
  }

  confirmDelete(): void {
    const group = this.selected;
    this.deleting = false;
    if (!group) {
      return;
    }
    this.run(this.service.delete(group.tagId).pipe(requireSuccess()), () => {
      this.message = {key: 'Compliance groups: {{name}} is deleted.', params: {name: group.name}};
      this.reload(null);
    });
  }

  addMember(worker: WorkerListRow): void {
    const group = this.selected;
    if (!group) {
      return;
    }
    this.run(this.service.addMember(group.tagId, worker.siteId).pipe(requireSuccess()), () => {
      this.message = {key: 'Compliance groups: {{name}} is added – now in {{group}}.',
        params: {name: workerFullName(worker), group: group.name}};
      this.reload(group.tagId);
    });
  }

  removeMember(siteId: number, name: string): void {
    const group = this.selected;
    if (!group) {
      return;
    }
    this.run(this.service.removeMember(group.tagId, siteId).pipe(requireSuccess()), () => {
      this.message = {key: 'Compliance groups: {{name}} is taken out of {{group}}.', params: {name, group: group.name}};
      this.reload(group.tagId);
    });
  }

  repairMiljoeteam(): void {
    this.run(this.service.ensureMiljoeteam(true).pipe(requireSuccess()), result => {
      this.miljoeteam = result.model ?? null;
      this.message = {key: 'Compliance groups: Miljøteam is created again.'};
      this.reload(result.model?.tagId ?? null);
    });
  }

  openStandardGroups(): void {
    this.dialog.open<ComplianceStandardGroupsDialogComponent, void, boolean>(
      ComplianceStandardGroupsDialogComponent, {minWidth: 480, maxWidth: '95vw'})
      .afterClosed().subscribe(created => {
        if (created) {
          this.message = {key: 'Compliance groups: The standard groups are created.'};
          this.reload(this.selectedTagId);
        }
      });
  }

  /** The groups and the active workers; keeps the chosen group (or picks the first) when it is still there. */
  reload(selectTagId: number | null = this.selectedTagId): void {
    const safe = <T>(source: Observable<T>) => source.pipe(catchError(e => {
      this.error = complianceErrorText(e, GROUPS_LOAD_ERROR);
      return of(null);
    }));
    forkJoin([
      safe(this.service.list().pipe(requireSuccess())),
      safe(this.workersService.list({tab: 'active'}).pipe(requireSuccess())),
    ]).subscribe(([groups, workers]) => {
      this.loaded = true;
      if (!groups) {
        return;
      }
      this.groups = groups.model?.groups ?? [];
      this.workers = workers?.model?.rows ?? [];
      this.roles = workerRoles(this.workers);
      if (this.creating) {
        return;
      }
      const next = this.groups.find(g => g.tagId === selectTagId) ?? this.groups[0];
      if (next) {
        // Keeps the search and any error of this load.
        this.show(next);
      } else {
        this.selectedTagId = null;
      }
    });
  }

  private show(group: WorkerGroupRow): void {
    this.creating = false;
    this.deleting = false;
    this.selectedTagId = group.tagId;
    this.name = group.name;
    this.description = group.description ?? '';
  }

  private run<T>(call: Observable<T>, done: (result: T) => void): void {
    this.saving = true;
    this.error = null;
    this.message = null;
    call.subscribe({
      next: result => {
        this.saving = false;
        done(result);
      },
      error: e => {
        this.saving = false;
        this.error = complianceErrorText(e);
      },
    });
  }
}

type RoleOption = Pick<WorkerRoleModel, 'id' | 'name'>;

function workerRoles(workers: WorkerListRow[]): RoleOption[] {
  const roles = new Map<number, string>();
  for (const w of workers) {
    if (w.roleId != null && w.roleName) {
      roles.set(w.roleId, w.roleName);
    }
  }
  return [...roles].map(([id, name]) => ({id, name})).sort((a, b) => a.name.localeCompare(b.name, 'da'));
}
