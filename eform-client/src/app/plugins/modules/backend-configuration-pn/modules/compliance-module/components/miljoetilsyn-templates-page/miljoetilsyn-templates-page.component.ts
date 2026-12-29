import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatIcon} from '@angular/material/icon';
import {ActivatedRoute, Router} from '@angular/router';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {map, switchMap} from 'rxjs/operators';
import {
  MiljoetilsynChoiceValue,
  MiljoetilsynPropertyTemplates,
  MiljoetilsynTankTemplate,
  MiljoetilsynTaskTemplate,
  MiljoetilsynTemplateOption,
  choiceOf,
  choiceValue,
  parsePropertyIds,
} from '../../models/compliance-miljoetilsyn.models';
import {ControlRolloutRunModel} from '../../models/compliance-rollouts.models';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {ComplianceMiljoetilsynService} from '../../services/compliance-miljoetilsyn.service';
import {ComplianceRolloutsService} from '../../services/compliance-rollouts.service';
import {COMPLIANCE_MODULE_URL} from '../module-tabs/module-tabs.component';
import {MILJOETILSYN_URL} from '../miljoetilsyn-page/miljoetilsyn-page.component';
import {ComplianceMiljoetilsynStepsComponent, openMiljoetilsynStep} from '../miljoetilsyn-steps/miljoetilsyn-steps.component';
import {ComplianceRolloutRunProgressComponent} from '../rollout-run-progress/rollout-run-progress.component';

export const MILJOETILSYN_TEMPLATES_LOAD_ERROR = 'Compliance miljoetilsyn: The checklists could not be loaded';

/** A task's choices as the page edits them: for all, and per property id. */
interface TaskDraft {
  task: MiljoetilsynTaskTemplate;
  forAll: MiljoetilsynChoiceValue;
  /** Per property where the task is on; "standard" is as for all. */
  perProperty: Map<number, MiljoetilsynChoiceValue>;
}

/**
 * Miljøtilsyn step 3, "Tjeklister" (E4, spec section 6): a checklist per task for all chosen properties (the set row's
 * own first, any scheduled checklist, or "Ingen skabelon"), and per property where it differs ("Afviger"). The tanks'
 * checklist follows their type and is only shown. "Gemmes som Miljøtilsyn" saves the choices, runs the setup and
 * then opens it in Planlægning.
 */
@Component({
  selector: 'app-compliance-miljoetilsyn-templates-page',
  imports: [FormsModule, MatIcon, TranslatePipe, ComplianceMiljoetilsynStepsComponent, ComplianceRolloutRunProgressComponent],
  // The page's route is a sibling of compliance-module, whose routes provide the rollouts service; this one does.
  providers: [ComplianceRolloutsService],
  templateUrl: './miljoetilsyn-templates-page.component.html',
})
export class ComplianceMiljoetilsynTemplatesPageComponent implements OnInit {
  private service = inject(ComplianceMiljoetilsynService);
  private rollouts = inject(ComplianceRolloutsService);
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private translate = inject(TranslateService);

  propertyIds: number[] = [];
  options: MiljoetilsynTemplateOption[] = [];
  tasks: TaskDraft[] = [];
  properties: MiljoetilsynPropertyTemplates[] = [];
  /** The property the "Denne ejendom" column shows. */
  shownId: number | null = null;
  loaded = false;
  busy = false;
  error: string | null = null;
  rolloutId: number | null = null;
  run: ControlRolloutRunModel | null = null;
  runFailed = false;

  ngOnInit(): void {
    this.propertyIds = parsePropertyIds(this.route.snapshot.queryParamMap.get('propertyIds'));
    if (!this.propertyIds.length) {
      this.router.navigate([MILJOETILSYN_URL]);
      return;
    }
    this.service.templates(this.propertyIds).pipe(requireSuccess()).subscribe({
      next: result => {
        const model = result.model;
        this.options = model?.options ?? [];
        this.properties = model?.properties ?? [];
        this.shownId = this.properties[0]?.propertyId ?? null;
        this.tasks = (model?.tasks ?? []).map(task => ({
          task,
          forAll: choiceValue(task, task.ownTemplateId),
          perProperty: new Map(this.properties.flatMap(p => {
            const choice = p.choices.find(c => c.setTemplateId === task.setTemplateId);
            return choice ? [[p.propertyId, choiceValue(choice, 'standard')] as [number, MiljoetilsynChoiceValue]] : [];
          })),
        }));
        this.loaded = true;
      },
      error: e => this.error = complianceErrorText(e, MILJOETILSYN_TEMPLATES_LOAD_ERROR),
    });
  }

  get subtitle(): string | null {
    if (!this.loaded) {
      return null;
    }
    return this.properties.length === 1
      ? this.properties[0].name
      : this.translate.instant('Compliance miljoetilsyn: {{count}} properties', {count: this.properties.length});
  }

  get shown(): MiljoetilsynPropertyTemplates | undefined {
    return this.properties.find(p => p.propertyId === this.shownId);
  }

  /** The set row's own checklist first, then the others. */
  optionsFor(task: MiljoetilsynTaskTemplate): MiljoetilsynTemplateOption[] {
    const own = this.options.find(o => o.id === task.ownTemplateId) ?? {id: task.ownTemplateId, name: task.name};
    return [own, ...this.options.filter(o => o.id !== task.ownTemplateId)];
  }

  /** "Opgave": "Gylleudslusning (4 afsnit)" for the task per stall section. */
  taskLabel(draft: TaskDraft): string {
    if (!draft.task.perSection) {
      return draft.task.name;
    }
    const count = this.shown?.sectionCount ?? 0;
    return `${draft.task.name} (${this.translate.instant('Compliance miljoetilsyn: {{count}} sections', {count})})`;
  }

  /** The task is on for the shown property (ticked in step 1). */
  isOnShown(draft: TaskDraft): boolean {
    return this.shownId !== null && draft.perProperty.has(this.shownId);
  }

  shownValue(draft: TaskDraft): MiljoetilsynChoiceValue {
    return this.shownId === null ? 'standard' : draft.perProperty.get(this.shownId) ?? 'standard';
  }

  setShown(draft: TaskDraft, value: MiljoetilsynChoiceValue): void {
    if (this.shownId !== null) {
      draft.perProperty.set(this.shownId, value);
    }
  }

  tankLabel(tank: MiljoetilsynTankTemplate): string {
    const type = this.translate.instant(tank.isOpen ? 'Compliance miljoetilsyn: open' : 'Compliance miljoetilsyn: closed');
    const alarm = tank.hasAlarm ? `, ${this.translate.instant('Compliance miljoetilsyn: with alarm')}` : '';
    return `${tank.name} (${type}${alarm})`;
  }

  /** "Gemmes som Miljøtilsyn": the choices, then a run of the setup, property by property. */
  save(): void {
    this.busy = true;
    this.error = null;
    this.service.saveTemplates({
      propertyIds: this.propertyIds,
      forAll: this.tasks.map(t => choiceOf(t.task.setTemplateId, t.forAll)),
      properties: this.properties.map(p => ({
        propertyId: p.propertyId,
        choices: this.tasks.filter(t => t.perProperty.has(p.propertyId))
          .map(t => choiceOf(t.task.setTemplateId, t.perProperty.get(p.propertyId)!)),
      })),
    }).pipe(
      requireSuccess(),
      switchMap(saved => saved.model ? this.rollouts.startRun(saved.model).pipe(map(r => ({id: saved.model, r}))) : of(null)),
    ).subscribe({
      next: answer => {
        this.busy = false;
        if (!answer?.r?.success || !answer.r.model) {
          this.error = complianceErrorText(answer?.r);
          return;
        }
        this.rolloutId = answer.id;
        this.run = answer.r.model;
      },
      error: e => {
        this.busy = false;
        this.error = complianceErrorText(e);
      },
    });
  }

  /** Finished with nothing failed, the page opens Planlægning; otherwise it stays on the outcome. */
  onRunningChange(running: boolean, finished: boolean, failed: number): void {
    if (running) {
      return;
    }
    this.runFailed = !finished || failed > 0;
    if (!this.runFailed) {
      this.openPlanning();
    }
  }

  openPlanning(): void {
    void this.router.navigate([`${COMPLIANCE_MODULE_URL}/planning`], {
      queryParams: {propertyId: this.propertyIds[0] ?? null, rolloutId: this.rolloutId},
    });
  }

  back(): void {
    openMiljoetilsynStep(this.router, 2, this.propertyIds);
  }
}
