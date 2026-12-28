import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatIconButton} from '@angular/material/button';
import {MatIcon} from '@angular/material/icon';
import {MatTooltip} from '@angular/material/tooltip';
import {ActivatedRoute, Router} from '@angular/router';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {Observable} from 'rxjs';
import {
  MiljoetilsynElement,
  MiljoetilsynPropertySections,
  MiljoetilsynSection,
  MiljoetilsynSectionsCreateModel,
  parsePropertyIds,
} from '../../models/compliance-miljoetilsyn.models';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {ComplianceMiljoetilsynService} from '../../services/compliance-miljoetilsyn.service';
import {MILJOETILSYN_URL} from '../miljoetilsyn-page/miljoetilsyn-page.component';
import {ComplianceMiljoetilsynStepsComponent, openMiljoetilsynStep} from '../miljoetilsyn-steps/miljoetilsyn-steps.component';

export const MILJOETILSYN_SECTIONS_LOAD_ERROR = 'Compliance miljoetilsyn: The stall sections could not be loaded';
export const MILJOETILSYN_SECTIONS_SAVE_ERROR = 'Compliance miljoetilsyn: The stall sections could not be saved';

/**
 * Miljøtilsyn step 2, "Staldafsnit" (E4, spec section 6): per property with the per-section task (Gylleudslusning)
 * ticked in step 1, its stall sections, which of them get the task, "Opret flere" (Antal, Navn, Stald, Gylleudslusning)
 * and × per section. Creating and × are written at once; the ticks with "Næste: Tjeklister".
 */
@Component({
  selector: 'app-compliance-miljoetilsyn-sections-page',
  imports: [FormsModule, MatIcon, MatIconButton, MatTooltip, TranslatePipe, ComplianceMiljoetilsynStepsComponent],
  templateUrl: './miljoetilsyn-sections-page.component.html',
})
export class ComplianceMiljoetilsynSectionsPageComponent implements OnInit {
  private service = inject(ComplianceMiljoetilsynService);
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private translate = inject(TranslateService);

  propertyIds: number[] = [];
  sectionElements: MiljoetilsynElement[] = [];
  properties: MiljoetilsynPropertySections[] = [];
  without: string[] = [];
  /** "Opret flere" per property id. */
  drafts = new Map<number, MiljoetilsynSectionsCreateModel>();
  /** The title's name: from step 2's answer, so it also names properties that are not part of it. */
  names: string[] = [];
  loaded = false;
  busy = false;
  error: string | null = null;

  ngOnInit(): void {
    this.propertyIds = parsePropertyIds(this.route.snapshot.queryParamMap.get('propertyIds'));
    if (!this.propertyIds.length) {
      this.router.navigate([MILJOETILSYN_URL]);
      return;
    }
    this.load();
  }

  get subtitle(): string | null {
    if (!this.loaded) {
      return null;
    }
    return this.names.length === 1
      ? this.names[0]
      : this.translate.instant('Compliance miljoetilsyn: {{count}} properties', {count: this.propertyIds.length});
  }

  /** The column of the task: the element's name ("Gylleudslusning"). */
  get taskName(): string {
    return this.sectionElements.map(x => x.name).join(', ');
  }

  draftOf(property: MiljoetilsynPropertySections): MiljoetilsynSectionsCreateModel {
    let draft = this.drafts.get(property.propertyId);
    if (!draft) {
      draft = {count: 1, name: '', stableId: null, isOn: true};
      this.drafts.set(property.propertyId, draft);
    }
    return draft;
  }

  /** "Opret": the sections are made at once; the ticks not yet saved are kept. */
  create(property: MiljoetilsynPropertySections): void {
    const draft = this.draftOf(property);
    this.run(this.service.createSections(property.propertyId, {...draft, name: draft.name.trim()}), () => {
      draft.name = '';
      draft.count = 1;
      this.load();
    });
  }

  /** ×: deleted, or closed with its history when it has had a control. */
  remove(section: MiljoetilsynSection): void {
    this.run(this.service.deleteSection(section.id), () => this.load());
  }

  /** "Næste: Tjeklister": the ticks of every property, then step 3. */
  next(): void {
    this.run(this.service.saveSections({
      properties: this.properties.map(p => ({propertyId: p.propertyId, sectionIds: p.sections.filter(s => s.isOn).map(s => s.id)})),
    }), () => openMiljoetilsynStep(this.router, 3, this.propertyIds), MILJOETILSYN_SECTIONS_SAVE_ERROR);
  }

  back(): void {
    openMiljoetilsynStep(this.router, 1, this.propertyIds);
  }

  private load(): void {
    const ticks = new Map(this.properties.flatMap(p => p.sections).map(s => [s.id, s.isOn]));
    this.service.sections(this.propertyIds).pipe(requireSuccess()).subscribe({
      next: result => {
        const model = result.model;
        this.sectionElements = model?.sectionElements ?? [];
        this.without = model?.without ?? [];
        this.properties = (model?.properties ?? []).map(p => ({
          ...p,
          sections: p.sections.map(s => ({...s, isOn: ticks.get(s.id) ?? s.isOn})),
        }));
        this.names = [...this.properties.map(p => p.name), ...this.without];
        this.loaded = true;
      },
      error: e => this.error = complianceErrorText(e, MILJOETILSYN_SECTIONS_LOAD_ERROR),
    });
  }

  private run<T extends {success?: boolean}>(call: Observable<T>, done: () => void, fallback?: string): void {
    this.busy = true;
    this.error = null;
    call.pipe(requireSuccess()).subscribe({
      next: () => {
        this.busy = false;
        done();
      },
      error: e => {
        this.busy = false;
        this.error = complianceErrorText(e, fallback);
      },
    });
  }
}
