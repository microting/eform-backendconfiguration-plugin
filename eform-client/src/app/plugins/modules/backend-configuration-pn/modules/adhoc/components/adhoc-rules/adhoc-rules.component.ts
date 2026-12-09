import {Component, OnDestroy, OnInit, ViewChild, inject} from '@angular/core';
import {NgFor, NgIf} from '@angular/common';
import {MatDialog} from '@angular/material/dialog';
import {ActivatedRoute, Router} from '@angular/router';
import {Overlay} from '@angular/cdk/overlay';
import {MatIcon} from '@angular/material/icon';
import {MatSlideToggle} from '@angular/material/slide-toggle';
import {TranslatePipe} from '@ngx-translate/core';
import {AutoUnsubscribe} from 'ngx-auto-unsubscribe';
import {Subscription, finalize, forkJoin} from 'rxjs';
import {dialogConfigHelper} from 'src/app/common/helpers';
import {AdhocRuleModel, AdhocRuleUpdateModel} from '../../../../models';
import {BackendConfigurationPnAdhocService, BackendConfigurationPnWorkerTagsService} from '../../../../services';
import {isAdhocAccessDenied} from '../store';
import {AdhocRuleEnableModalComponent, AdhocRuleEnableModalData} from '../adhoc-rule-enable-modal/adhoc-rule-enable-modal.component';

/** A "Gælder for" chip: a worker group, or (name null) a group of the rule that the groups list no longer has. */
export interface AdhocRuleGroupChip {
  id: number;
  name: string | null;
  selected: boolean;
}

/**
 * The Regler tab (spec §18 Web 6): the "Medarbejdere sender kun opgaver ind" rule with its switch and "Gælder for"
 * chips. Every change saves at once with the whole rule (no Gem button); the controls wait while a save runs, and a
 * refused or failed save reloads the server's state, so the page never shows a rule the server does not have.
 * "Gælder for" is never empty: "Alle medarbejdere" and the groups exclude each other (W33). A 403 here (the user
 * lost the right meanwhile) goes back to the list, which then shows what the user may see.
 */
@AutoUnsubscribe()
@Component({
  selector: 'app-adhoc-rules',
  imports: [NgIf, NgFor, TranslatePipe, MatIcon, MatSlideToggle],
  templateUrl: './adhoc-rules.component.html',
})
export class AdhocRulesComponent implements OnInit, OnDestroy {
  private adhocService = inject(BackendConfigurationPnAdhocService);
  private workerTagsService = inject(BackendConfigurationPnWorkerTagsService);
  private router = inject(Router);
  private route = inject(ActivatedRoute);
  private dialog = inject(MatDialog);
  private overlay = inject(Overlay);

  @ViewChild(MatSlideToggle) private toggle?: MatSlideToggle;

  rule: AdhocRuleModel | null = null;
  /** Installation-wide worker groups (P5: the rule is tenant-wide, so not one property's groups). */
  groups: {id: number; name: string}[] = [];
  loadError = false;
  saving = false;

  loadSub$: Subscription;
  saveSub$: Subscription;
  dialogSub$: Subscription;

  ngOnInit(): void {
    this.reload();
  }

  /** The subscriptions end through @AutoUnsubscribe. */
  ngOnDestroy(): void {
  }

  /** GET rules + the worker groups; the container's refresh button calls this too. */
  reload(): Subscription {
    this.loadSub$?.unsubscribe();
    this.loadSub$ = forkJoin([this.adhocService.getRules(), this.workerTagsService.getWorkerTags()]).subscribe({
      next: ([ruleRes, groupsRes]) => {
        this.groups = (groupsRes && groupsRes.success && groupsRes.model) || [];
        if (ruleRes && ruleRes.success && ruleRes.model) {
          this.loadError = false;
          this.setRule(ruleRes.model);
        } else {
          this.loadError = true;
        }
      },
      error: (err: unknown) => {
        if (isAdhocAccessDenied(err)) {
          this.backToList();
          return;
        }
        this.loadError = true;
        // After a failed save the switch may still show the user's click: show the last rule known again.
        this.syncToggle();
      },
    });
    return this.loadSub$;
  }

  /** The groups, then any group of the rule the list does not have (shown so it can be removed). */
  get groupChips(): AdhocRuleGroupChip[] {
    const selectedIds = this.rule && !this.rule.appliesToAll ? this.rule.groupIds : [];
    const chips: AdhocRuleGroupChip[] = this.groups.map((g) => ({id: g.id, name: g.name, selected: selectedIds.includes(g.id)}));
    for (const id of selectedIds) {
      if (!this.groups.some((g) => g.id === id)) {
        chips.push({id, name: null, selected: true});
      }
    }
    return chips;
  }

  trackChip(_: number, chip: AdhocRuleGroupChip): number {
    return chip.id;
  }

  /** Switching on asks first while old app versions are in use (R-2); switching off never asks. */
  onToggle(enabled: boolean): void {
    if (!this.rule) {
      return;
    }
    const needsWarning = enabled && !this.rule.enabled && this.rule.oldClientInstalls30d > 0;
    if (!needsWarning) {
      this.save({enabled, ...scopeOf(this.rule.appliesToAll, this.rule.groupIds)});
      return;
    }
    const data: AdhocRuleEnableModalData = {oldClientInstalls30d: this.rule.oldClientInstalls30d};
    this.dialogSub$ = this.dialog
      .open(AdhocRuleEnableModalComponent, {...dialogConfigHelper(this.overlay, data), minWidth: 400})
      .afterClosed()
      .subscribe((confirmed) => {
        if (confirmed) {
          this.save({enabled: true, ...scopeOf(this.rule.appliesToAll, this.rule.groupIds)});
        } else {
          this.syncToggle();
        }
      });
  }

  // The chips are not `disabled` while a save runs (a native disabled button loses its colours and contrast): they
  // are aria-disabled and ignore clicks until the server has answered.

  /** "Alle medarbejdere": clears the groups; clicking it while it is on does nothing. */
  onEveryone(): void {
    if (!this.rule || this.saving || this.rule.appliesToAll) {
      return;
    }
    this.save({enabled: this.rule.enabled, ...scopeOf(true, [])});
  }

  /** A group chip adds or removes that group; removing the last one falls back to "Alle medarbejdere". */
  onGroup(id: number): void {
    if (!this.rule || this.saving) {
      return;
    }
    const current = this.rule.appliesToAll ? [] : this.rule.groupIds;
    const groupIds = current.includes(id) ? current.filter((g) => g !== id) : [...current, id];
    this.save({enabled: this.rule.enabled, ...scopeOf(groupIds.length === 0, groupIds)});
  }

  private save(model: AdhocRuleUpdateModel): void {
    this.saving = true;
    this.saveSub$ = this.adhocService
      .updateSubmitOnlyRule(model)
      .pipe(finalize(() => (this.saving = false)))
      .subscribe({
        next: (res) => {
          if (res && res.success && res.model) {
            this.setRule(res.model);
          } else {
            this.reload();
          }
        },
        error: (err: unknown) => (isAdhocAccessDenied(err) ? this.backToList() : this.reload()),
      });
  }

  private backToList(): void {
    this.router.navigate(['..'], {relativeTo: this.route});
  }

  private setRule(rule: AdhocRuleModel): void {
    this.rule = rule;
    this.syncToggle();
  }

  /** The switch keeps the position the user clicked until told otherwise; put it back to the rule's state. */
  private syncToggle(): void {
    if (this.toggle && this.rule) {
      this.toggle.checked = this.rule.enabled;
    }
  }
}

/** The wire scope: everyone (no groups) or the given groups (W33: never both, never empty). */
function scopeOf(appliesToAll: boolean, groupIds: number[]): {appliesToAll: boolean; groupIds: number[]} {
  return appliesToAll ? {appliesToAll: true, groupIds: []} : {appliesToAll: false, groupIds: [...groupIds]};
}
