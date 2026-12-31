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

/** A group of tasks under its area heading (Kontrolplan, Miljøteknologi, ...), as Skallen shows step 3. */
interface TaskGroup {
  name: string;
  tasks: TaskDraft[];
}

/** An optgroup of a checklist select. */
export interface OptionGroup {
  label: string;
  options: MiljoetilsynTemplateOption[];
}

/**
 * Miljøtilsyn step 3, "Tjeklister" (E4, spec section 6), grouped per area like Skallen: a checklist per task for all
 * chosen properties (optgroups: the task's own first, then the folders; "N punkter: ..." under the choice, or "Ingen
 * skabelon"), and, in "Anden skabelon på enkelte ejendomme" under the task, per property where it differs ("N afviger").
 * The tanks' checklist follows their type and is only shown. "Gemmes som Miljøtilsyn" saves the choices, runs the setup and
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
  /** The tasks whose "Anden skabelon på enkelte ejendomme" is open. */
  expanded = new Set<number>();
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

  /** The tasks by their area, in set order. */
  get taskGroups(): TaskGroup[] {
    const groups: TaskGroup[] = [];
    for (const draft of this.tasks) {
      const name = draft.task.group || this.translate.instant('Compliance miljoetilsyn: Miljøtilsyn');
      let group = groups.find(g => g.name === name);
      if (!group) {
        group = {name, tasks: []};
        groups.push(group);
      }
      group.tasks.push(draft);
    }
    return groups;
  }

  /** The chosen properties that have an open tank. */
  get tankProperties(): MiljoetilsynPropertyTemplates[] {
    return this.properties.filter(p => p.tanks.length > 0);
  }

  /** Skallen's task name: "Kontrol af vandsystem", "Drift af gyllekøling", "Gylleudslusning pr. staldafsnit". */
  taskTitle(draft: TaskDraft): string {
    const name = draft.task.name;
    if (draft.task.perSection) {
      return this.translate.instant('Compliance miljoetilsyn: {{name}} per stall section', {name});
    }
    return this.translate.instant(
      draft.task.isTechnology ? 'Compliance miljoetilsyn: Operation of {{name}}' : 'Compliance miljoetilsyn: Check of {{name}}',
      {name: name.toLocaleLowerCase('da')});
  }

  /** The chosen properties the task is on for. */
  propertiesOf(draft: TaskDraft): MiljoetilsynPropertyTemplates[] {
    return this.properties.filter(p => draft.perProperty.has(p.propertyId));
  }

  /** The stall sections the per-section task has on the chosen properties, together. */
  sectionTotal(draft: TaskDraft): number {
    return this.propertiesOf(draft).reduce((sum, p) => sum + p.sectionCount, 0);
  }

  /** The properties with the per-section task and no section: it builds no control there. */
  sectionlessNames(draft: TaskDraft): string[] {
    return this.propertiesOf(draft).filter(p => p.sectionCount === 0).map(p => p.name);
  }

  /** The task's own checklist (the set row's, named after the task when the list lacks it) and the other checklists. */
  private ownAndRest(task: MiljoetilsynTaskTemplate): {own: MiljoetilsynTemplateOption; rest: MiljoetilsynTemplateOption[]} {
    return {
      own: this.options.find(o => o.id === task.ownTemplateId) ?? {id: task.ownTemplateId, name: task.name},
      rest: this.options.filter(o => o.id !== task.ownTemplateId),
    };
  }

  /** The checklists for a task as Skallen groups its select: "Til <opgave>" first, then the folders, then the rest. */
  optionGroups(task: MiljoetilsynTaskTemplate): OptionGroup[] {
    const {own, rest} = this.ownAndRest(task);
    const groups: OptionGroup[] = [{
      label: this.translate.instant('Compliance miljoetilsyn: For {{name}}', {name: task.name.toLocaleLowerCase('da')}),
      options: [own],
    }];
    for (const folder of [...new Set(rest.map(o => o.folder ?? ''))].filter(f => f).sort((a, b) => a.localeCompare(b, 'da'))) {
      groups.push({label: folder, options: rest.filter(o => o.folder === folder)});
    }
    const loose = rest.filter(o => !o.folder);
    if (loose.length) {
      groups.push({label: this.translate.instant('Compliance miljoetilsyn: No folder'), options: loose});
    }
    return groups;
  }

  /** "5 punkter: a · b · c …"; "Opgaven oprettes ikke" without a checklist; nothing when the checklist has no points. */
  pointsText(value: MiljoetilsynChoiceValue): string {
    if (typeof value !== 'number') {
      return this.translate.instant('Compliance miljoetilsyn: The task is not made');
    }
    return this.pointsPreview(this.options.find(o => o.id === value)?.points ?? []);
  }

  private pointsPreview(points: string[]): string {
    if (!points.length) {
      return '';
    }
    return this.translate.instant(points.length === 1
      ? 'Compliance miljoetilsyn: 1 point: {{list}}' : 'Compliance miljoetilsyn: {{count}} points: {{list}}',
      {count: points.length, list: points.slice(0, 3).join(' · ') + (points.length > 3 ? ' …' : '')});
  }

  /** The exceptions are offered for several properties, and for one that already has an override (to see or clear it). */
  canExpand(draft: TaskDraft): boolean {
    return this.propertiesOf(draft).length > 1 || this.differCount(draft) > 0;
  }

  isExpanded(draft: TaskDraft): boolean {
    return this.expanded.has(draft.task.setTemplateId);
  }

  toggleExpanded(draft: TaskDraft): void {
    const id = draft.task.setTemplateId;
    if (!this.expanded.delete(id)) {
      this.expanded.add(id);
    }
  }

  /** The properties that use another checklist than the one for all. */
  differCount(draft: TaskDraft): number {
    return this.propertiesOf(draft).filter(p => this.valueFor(draft, p) !== 'standard').length;
  }

  valueFor(draft: TaskDraft, property: MiljoetilsynPropertyTemplates): MiljoetilsynChoiceValue {
    return draft.perProperty.get(property.propertyId) ?? 'standard';
  }

  setFor(draft: TaskDraft, property: MiljoetilsynPropertyTemplates, value: MiljoetilsynChoiceValue): void {
    draft.perProperty.set(property.propertyId, value);
  }

  /** "Som alle (Vandsystem)" or "Som alle (ingen)". */
  asAll(draft: TaskDraft): string {
    const name = typeof draft.forAll === 'number'
      ? this.optionsFor(draft.task).find(o => o.id === draft.forAll)?.name
      : null;
    return this.translate.instant('Compliance miljoetilsyn: As all ({{name}})',
      {name: name ?? this.translate.instant('Compliance miljoetilsyn: none')});
  }

  /** The set row's own checklist first, then the others. */
  optionsFor(task: MiljoetilsynTaskTemplate): MiljoetilsynTemplateOption[] {
    const {own, rest} = this.ownAndRest(task);
    return [own, ...rest];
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
