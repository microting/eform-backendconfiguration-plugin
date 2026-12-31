import {Component, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatIcon} from '@angular/material/icon';
import {MatTooltip} from '@angular/material/tooltip';
import {ActivatedRoute, Router} from '@angular/router';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {Observable, concat, of} from 'rxjs';
import {map, toArray} from 'rxjs/operators';
import {
  MiljoetilsynElement,
  MiljoetilsynPropertySections,
  MiljoetilsynSection,
  MiljoetilsynSectionsCreateModel,
  parsePropertyIds,
  sectionNames,
} from '../../models/compliance-miljoetilsyn.models';
import {complianceErrorText, requireSuccess} from '../../services/compliance-errors';
import {ComplianceMiljoetilsynService} from '../../services/compliance-miljoetilsyn.service';
import {MILJOETILSYN_URL} from '../miljoetilsyn-page/miljoetilsyn-page.component';
import {ComplianceMiljoetilsynStepsComponent, openMiljoetilsynStep} from '../miljoetilsyn-steps/miljoetilsyn-steps.component';

export const MILJOETILSYN_SECTIONS_LOAD_ERROR = 'Compliance miljoetilsyn: The stall sections could not be loaded';
export const MILJOETILSYN_SECTIONS_SAVE_ERROR = 'Compliance miljoetilsyn: The stall sections could not be saved';

/** Skallen's quick names under "Opret mange": click one and Navn, Fra and Til are filled. */
export interface QuickSectionName {
  name: string;
  from: number;
  to: number;
}

/**
 * Miljøtilsyn step 2, "Staldafsnit" (E4, spec section 6), with Skallen's tools: per property with the per-section task
 * (Gylleudslusning) ticked in step 1, its stall sections as chips (× each, "Slet alle", one added by name), and on the
 * marked properties "Opret mange" (Navn, Fra, Til, "Slet alle oprettede", quick names). Creating and deleting are
 * written at once; the ticks with "Næste". A property with the task but no sections builds no control, so the page
 * warns and "Næste" asks before going on.
 */
@Component({
  selector: 'app-compliance-miljoetilsyn-sections-page',
  imports: [FormsModule, MatIcon, MatTooltip, TranslatePipe, ComplianceMiljoetilsynStepsComponent],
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
  /** The properties "Opret mange" and "Slet alle oprettede" work on (all of them to begin with). */
  marked = new Set<number>();
  bulk: {name: string; from: number | null; to: number | null} = {name: '', from: null, to: null};
  readonly quickNames: QuickSectionName[] = [
    {name: 'Klima', from: 1, to: 10}, {name: 'Slagte', from: 1, to: 12}, {name: 'Fare', from: 1, to: 6},
    {name: 'Løbe', from: 1, to: 4}, {name: 'Smågrise', from: 1, to: 8},
  ];
  /** "Slet alle oprettede" waits for its "Ja, slet". */
  confirmDeleteAll = false;
  /** "Næste" with a property that has the task but no sections waits for "Fortsæt alligevel". */
  confirmEmpty = false;
  /** The single stall section typed per property id. */
  singles = new Map<number, string>();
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

  /** "Alle sektioner" is Skallen's start value: Fra and Til empty then names the section just that. */
  private get defaultName(): string {
    return this.translate.instant('Compliance miljoetilsyn: All sections');
  }

  get bulkNames(): string[] {
    return sectionNames(this.bulk.name, this.bulk.from, this.bulk.to);
  }

  /** "Klima 1, Klima 2 … Klima 10": all of up to two names, else the first two and the last. */
  private get shownNames(): string {
    const names = this.bulkNames;
    return names.length <= 2 ? names.join(', ') : `${names[0]}, ${names[1]} … ${names[names.length - 1]}`;
  }

  /** The sentence that Fra and Til empty puts the bare name on every property; else nothing. */
  private get emptyRangeNote(): string {
    if (this.bulk.from !== null || this.bulk.to !== null) {
      return '';
    }
    return this.translate.instant('Compliance miljoetilsyn: From and To are empty, so the name is set on every property') + '. ';
  }

  /** "Bliver til: Klima 1, Klima 2 … Klima 10." as Skallen words it. */
  get preview(): string {
    return `${this.translate.instant('Compliance miljoetilsyn: Will become')}: ${this.shownNames}. ${this.emptyRangeNote}`
      + `${this.translate.instant('Compliance miljoetilsyn: Names that already exist are skipped')}.`;
  }

  /** The properties "Opret mange" and "Slet alle oprettede" work on. */
  get markedProperties(): MiljoetilsynPropertySections[] {
    return this.properties.filter(p => this.marked.has(p.propertyId));
  }

  get markedSections(): MiljoetilsynSection[] {
    return this.markedProperties.flatMap(p => p.sections);
  }

  get markedSectionCount(): number {
    return this.markedSections.length;
  }

  /** The chosen properties that have the task but no section on it: no control is made there. */
  get emptyProperties(): MiljoetilsynPropertySections[] {
    return this.properties.filter(p => !this.onCount(p));
  }

  get emptyNames(): string {
    return this.emptyProperties.map(p => p.name).join(', ');
  }

  onCount(property: MiljoetilsynPropertySections): number {
    return property.sections.filter(s => s.isOn).length;
  }

  /** Replaces the marked properties; a pending "Ja, slet" no longer matches them. */
  private setMarked(ids: Iterable<number>): void {
    this.marked = new Set(ids);
    this.confirmDeleteAll = false;
  }

  mark(propertyId: number, on: boolean): void {
    const next = new Set(this.marked);
    if (on) {
      next.add(propertyId);
    } else {
      next.delete(propertyId);
    }
    this.setMarked(next);
  }

  markAll(on: boolean): void {
    this.setMarked(on ? this.properties.map(p => p.propertyId) : []);
  }

  useQuick(quick: QuickSectionName): void {
    this.bulk = {name: quick.name, from: quick.from, to: quick.to};
  }

  singleName(property: MiljoetilsynPropertySections): string {
    return this.singles.get(property.propertyId) ?? '';
  }

  /** "Opret N på M": the names on every marked property; a name it already has is skipped. */
  createBulk(): void {
    const names = this.bulkNames;
    this.runAll(this.markedProperties.map(p => this.service.createSections(p.propertyId, this.createModel(names))), () => this.load());
  }

  /** "Enkelt staldafsnit": one name as typed, on this property. */
  addOne(property: MiljoetilsynPropertySections): void {
    const name = this.singleName(property).trim();
    if (!name) {
      return;
    }
    this.runAll([this.service.createSections(property.propertyId, this.createModel([name]))], () => {
      this.singles.delete(property.propertyId);
      this.load();
    });
  }

  /** "Ja, slet N på M": every section of the marked properties. */
  deleteMarked(): void {
    const sections = this.markedSections;
    this.confirmDeleteAll = false;
    this.runAll(sections.map(s => this.service.deleteSection(s.id)), () => this.load());
  }

  /** "Slet alle" on one property. */
  deleteAllOf(property: MiljoetilsynPropertySections): void {
    this.runAll(property.sections.map(s => this.service.deleteSection(s.id)), () => this.load());
  }

  private createModel(names: string[]): MiljoetilsynSectionsCreateModel {
    return {count: names.length, name: names[0] ?? '', names, stableId: null, isOn: true};
  }

  /** ×: deleted, or closed with its history when it has had a control. */
  remove(section: MiljoetilsynSection): void {
    this.run(this.service.deleteSection(section.id), () => this.load());
  }

  /** "Næste": asks first when a property has the task but no stall sections, else saves and opens step 3. */
  next(): void {
    if (this.emptyProperties.length && !this.confirmEmpty) {
      this.confirmEmpty = true;
      return;
    }
    this.proceed();
  }

  /** The ticks of every property, then step 3. */
  proceed(): void {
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
        // First load: every property is marked and the name starts as "Alle sektioner"; later loads keep the marks.
        const first = !this.loaded;
        this.setMarked(this.properties.map(p => p.propertyId).filter(id => first || this.marked.has(id)));
        if (first) {
          this.bulk.name = this.defaultName;
        }
        this.confirmEmpty = false;
        this.loaded = true;
      },
      error: e => this.error = complianceErrorText(e, MILJOETILSYN_SECTIONS_LOAD_ERROR),
    });
  }

  /** Several calls one after the other (the sections of a property are numbered in turn), then <c>done</c>. */
  private runAll(calls: Observable<{success?: boolean}>[], done: () => void): void {
    const all = calls.length ? concat(...calls.map(c => c.pipe(requireSuccess()))) : of({success: true});
    this.run(all.pipe(toArray(), map(() => ({success: true}))), done);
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
