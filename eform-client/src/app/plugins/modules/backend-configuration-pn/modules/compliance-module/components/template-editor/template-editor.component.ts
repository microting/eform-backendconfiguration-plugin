import {Component, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {ActivatedRoute, Router} from '@angular/router';
import {CdkDrag, CdkDragDrop, CdkDragHandle, CdkDropList, moveItemInArray} from '@angular/cdk/drag-drop';
import {MatCard} from '@angular/material/card';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe} from '@ngx-translate/core';
import {Subscription, forkJoin} from 'rxjs';
import {applicationLanguages} from 'src/app/common/const';
import {frequencyOptionOf} from '../../consts/frequency-options';
import {
  ComplianceFieldModel,
  ComplianceTemplateModel,
  ComplianceTextModel,
  CompliancePreviewFieldModel,
  ControlTemplateType,
} from '../../models/compliance-templates.models';
import {
  COMPLIANCE_GENERIC_ERROR,
  ComplianceTemplatesService,
  complianceErrorMessage,
} from '../../services/compliance-templates.service';
import {
  COMPLIANCE_FIELD_TYPES,
  ComplianceFieldEditorComponent,
  FIELD_TYPE_LABELS,
  fieldErrors,
  hasOptions,
  normalizeLimit,
} from '../field-editor/field-editor.component';
import {ComplianceFolderRow, flattenFolders} from '../folder-tree/folder-tree.component';
import {CompliancePreviewComponent} from '../template-preview/template-preview.component';
import {COMPLIANCE_TEMPLATES_URL, TEMPLATE_TYPE_LABELS} from '../templates-page/templates-page.component';

/**
 * Shown when the template could not be read. The host's interceptor turns a GET's 404 into an empty completion, so
 * there is no server message to show.
 */
export const TEMPLATE_NOT_FOUND = 'Compliance module: The template does not exist or cannot be opened';

export const TEMPLATE_NAME_REQUIRED = 'Compliance module: The template needs a name in Danish';

const DANISH_LOCALE = 'da';

/**
 * The model as the server takes it: fields in their order, limits with a decimal point ("2,5" is sent as "2.5"),
 * and the Number-only and select-only values cleared on the other types.
 */
export function toSaveModel(model: ComplianceTemplateModel): ComplianceTemplateModel {
  const copy: ComplianceTemplateModel = structuredClone(model);
  copy.fields.forEach((field, index) => {
    field.displayIndex = index;
    if (field.fieldType === 'Number') {
      field.minValue = normalizeLimit(field.minValue);
      field.maxValue = normalizeLimit(field.maxValue);
      field.unitName = field.unitName?.trim() || null;
    } else {
      field.unitName = null;
      field.minValue = null;
      field.maxValue = null;
      field.decimalCount = null;
    }
    if (!hasOptions(field.fieldType)) {
      field.options = [];
    }
  });
  return copy;
}

/**
 * "Redigér skabelon": name, type and folder, the fields with their editor, and beside them the saved form as the app
 * draws it. "Sprog" switches the language the texts are edited in (the others are translated from Danish on save).
 * The preview shows the saved state only: it reloads after "Gem", never on unsaved edits. A locked Microting template
 * opens read-only with the notice and "Kopiér til egen". Refusals the server would give are shown before sending.
 */
@Component({
  selector: 'app-compliance-template-editor',
  imports: [
    FormsModule, CdkDropList, CdkDrag, CdkDragHandle, MatCard, MatIcon, TranslatePipe,
    ComplianceFieldEditorComponent, CompliancePreviewComponent,
  ],
  templateUrl: './template-editor.component.html',
})
export class ComplianceTemplateEditorComponent implements OnInit, OnDestroy {
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private service = inject(ComplianceTemplatesService);

  readonly typeOptions = [ControlTemplateType.ScheduledControl, ControlTemplateType.Logbook, ControlTemplateType.BoardTask]
    .map(type => ({type, label: TEMPLATE_TYPE_LABELS[type]}));
  readonly templatesUrl = COMPLIANCE_TEMPLATES_URL;

  model: ComplianceTemplateModel | null = null;
  folderRows: ComplianceFolderRow[] = [];
  preview: CompliancePreviewFieldModel[] = [];
  languages: {id: number; name: string}[] = [];
  danishLanguageId = 0;
  selectedLanguageId = 0;
  /** The field whose editor is open. */
  expandedIndex: number | null = null;
  saving = false;
  /** The server's reason for a refused call. */
  error: string | null = null;
  /** What the server would refuse, found before sending. */
  validationErrors: string[] = [];

  private subscriptions = new Subscription();

  ngOnInit(): void {
    // A copy opens in this component under another id: follow the route, not only its first value.
    this.subscriptions.add(this.route.paramMap.subscribe(params => this.load(Number(params.get('id')))));
  }

  ngOnDestroy(): void {
    this.subscriptions.unsubscribe();
  }

  get readOnly(): boolean {
    return !!this.model?.isLocked;
  }

  private load(id: number): void {
    this.error = null;
    this.validationErrors = [];
    let answered = false;
    forkJoin([this.service.getTemplate(id), this.service.getFolders()]).subscribe({
      next: ([template, folders]) => {
        answered = true;
        if (folders?.success) {
          this.folderRows = flattenFolders(folders.model ?? []);
        }
        if (template?.success && template.model) {
          this.setModel(template.model);
        } else {
          this.showError(template);
        }
      },
      error: e => this.showError(e),
      complete: () => {
        if (!answered) {
          this.error = TEMPLATE_NOT_FOUND;
        }
      },
    });
  }

  private setModel(model: ComplianceTemplateModel): void {
    const previousId = this.model?.id;
    this.model = model;
    const ids = [...new Set(model.texts.map(t => t.languageId))].sort((a, b) => a - b);
    const known = new Map(applicationLanguages.map(l => [l.id, l]));
    this.danishLanguageId = ids.find(id => known.get(id)?.locale === DANISH_LOCALE) ?? ids[0] ?? 0;
    this.languages = [this.danishLanguageId, ...ids.filter(id => id !== this.danishLanguageId)]
      .filter(id => id)
      .map(id => ({id, name: known.get(id)?.text ?? `#${id}`}));
    if (previousId !== model.id || !this.languages.some(l => l.id === this.selectedLanguageId)) {
      this.selectedLanguageId = this.danishLanguageId;
      this.expandedIndex = null;
    }
    this.loadPreview();
  }

  private loadPreview(): void {
    if (!this.model) {
      return;
    }
    this.service.getPreview(this.model.id, this.selectedLanguageId).subscribe(result => {
      if (result?.success) {
        this.preview = result.model ?? [];
      }
    });
  }

  /** The template's texts in the language being edited (a missing one is added empty). */
  get text(): ComplianceTextModel {
    const texts = this.model!.texts;
    let text = texts.find(t => t.languageId === this.selectedLanguageId);
    if (!text) {
      text = {languageId: this.selectedLanguageId, name: '', description: ''};
      texts.push(text);
    }
    return text;
  }

  get danishName(): string {
    return this.model?.texts.find(t => t.languageId === this.danishLanguageId)?.name ?? '';
  }

  /** Only a scheduled control can be created or chosen in part 2; a template keeps the type it has. */
  typeSelectable(type: ControlTemplateType): boolean {
    return type === ControlTemplateType.ScheduledControl || type === this.model?.type;
  }

  /** A template can not go into a locked Microting folder (it keeps the one it is in). */
  folderSelectable(row: ComplianceFolderRow): boolean {
    return !row.folder.isLocked || row.folder.id === this.model?.folderId;
  }

  folderIndent(row: ComplianceFolderRow): string {
    return '  '.repeat(row.depth);
  }

  onLanguageChange(languageId: number): void {
    this.selectedLanguageId = languageId;
    this.loadPreview();
  }

  fieldLabel(field: ComplianceFieldModel): string {
    const label = (id: number) => field.texts.find(t => t.languageId === id)?.label;
    return label(this.selectedLanguageId) || label(this.danishLanguageId) || '';
  }

  fieldTypeLabel(field: ComplianceFieldModel): string {
    return FIELD_TYPE_LABELS[field.fieldType] ?? field.fieldType;
  }

  frequencyLabel(field: ComplianceFieldModel): string {
    return frequencyOptionOf(field.frequencyUnit, field.frequencyEvery)?.label ?? '';
  }

  toggleField(index: number): void {
    this.expandedIndex = this.expandedIndex === index ? null : index;
  }

  addField(): void {
    const model = this.model!;
    model.fields.push({
      fieldId: null, fieldKey: null, fieldType: COMPLIANCE_FIELD_TYPES[0], required: false,
      displayIndex: model.fields.length, texts: [{languageId: this.selectedLanguageId, label: '', description: ''}],
      options: [], unitName: null, minValue: null, maxValue: null, decimalCount: null,
      frequencyUnit: null, frequencyEvery: null, retired: false, rules: [],
    });
    this.expandedIndex = model.fields.length - 1;
  }

  removeField(index: number): void {
    this.model!.fields.splice(index, 1);
    this.expandedIndex = null;
  }

  onFieldDrop(event: CdkDragDrop<ComplianceFieldModel[]>): void {
    moveItemInArray(this.model!.fields, event.previousIndex, event.currentIndex);
    this.expandedIndex = null;
  }

  save(): void {
    const model = this.model;
    if (!model || this.readOnly || this.saving) {
      return;
    }
    this.error = null;
    const errors = model.fields.flatMap(field => fieldErrors(field));
    if (!this.danishName.trim()) {
      errors.unshift(TEMPLATE_NAME_REQUIRED);
    }
    this.validationErrors = [...new Set(errors)];
    if (this.validationErrors.length) {
      return;
    }
    this.saving = true;
    this.service.updateTemplate(toSaveModel(model)).subscribe({
      next: result => {
        this.saving = false;
        if (result?.success) {
          this.load(model.id);
        } else {
          this.showError(result);
        }
      },
      error: e => {
        this.saving = false;
        this.showError(e);
      },
    });
  }

  cancel(): void {
    this.router.navigate([COMPLIANCE_TEMPLATES_URL]);
  }

  copyToOwn(): void {
    if (!this.model) {
      return;
    }
    this.error = null;
    this.service.copyTemplate(this.model.id, {folderId: null}).subscribe({
      next: result => result?.success
        ? this.router.navigate([COMPLIANCE_TEMPLATES_URL, result.model])
        : this.showError(result),
      error: e => this.showError(e),
    });
  }

  private showError(error: unknown): void {
    this.error = complianceErrorMessage(error) ?? COMPLIANCE_GENERIC_ERROR;
  }
}
