import {Component, Injector, OnDestroy, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {ActivatedRoute, Router} from '@angular/router';
import {CdkDrag, CdkDragDrop, CdkDragHandle, CdkDropList, moveItemInArray} from '@angular/cdk/drag-drop';
import {MatIconButton} from '@angular/material/button';
import {MatCard} from '@angular/material/card';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe} from '@ngx-translate/core';
import {Observable, Subscription, defaultIfEmpty, forkJoin, of} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {applicationLanguages} from 'src/app/common/const';
import {FrequencyLabel, frequencyLabelOf} from '../../consts/frequency-options';
import {
  ComplianceFieldModel,
  ComplianceOptionModel,
  ComplianceTemplateModel,
  ComplianceTextModel,
  CompliancePreviewFieldModel,
  ControlTemplateType,
} from '../../models/compliance-templates.models';
import {ComplianceTemplateDraftStateModel} from '../../models/compliance-control-sets.models';
import {ComplianceControlSetsService} from '../../services/compliance-control-sets.service';
import {complianceErrorText, httpStatus} from '../../services/compliance-errors';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';
import {
  COMPLIANCE_FIELD_TYPES,
  ComplianceFieldEditorComponent,
  FIELD_TYPE_LABELS,
  fieldErrors,
  hasOptions,
  hasPictureFieldShownAlways,
  normalizeLimit,
} from '../field-editor/field-editor.component';
import {WorkerTagOption} from '../field-rules/field-rules.component';
import {ComplianceFolderRow, flattenFolders, folderIndent, folderPathOf, foldersById} from '../folder-tree/folder-tree.component';
import {CompliancePreviewComponent} from '../template-preview/template-preview.component';
import {BackendConfigurationPnWorkerTagsService} from '../../../../services/backend-configuration-pn-worker-tags.service';
import {COMPLIANCE_TEMPLATES_URL, TEMPLATE_TYPE_LABELS} from '../templates-page/templates-page.component';
import {ComplianceFeatureFlagsStore} from '../../services/compliance-feature-flags.store';
import {
  TEMPLATE_TYPE_CARDS,
  TemplateTypeCard,
  openTemplateTypeDialog,
} from '../template-type-dialog/template-type-dialog.component';

/** The tile icon of each field type in the field list. */
const FIELD_TYPE_ICONS: Record<string, string> = {
  Text: 'text_fields',
  Number: '123',
  CheckBox: 'check_box',
  SingleSelect: 'radio_button_checked',
  MultiSelect: 'checklist',
  Date: 'calendar_today',
  Comment: 'notes',
  Picture: 'photo_camera',
  Signature: 'draw',
  ShowPdf: 'menu_book',
  None: 'info',
};

/** The editor's lock line once the template is in use (the server's ComplianceTemplateTypeLocked). */
export const TYPE_LOCKED_TEXT =
  'Compliance logbook: The type cannot be changed once the template is in use. Use Copy as another type.';
export const LOGBOOK_APP_TEXT = 'Compliance logbook: The worker finds it under + › Create logbook.';

/**
 * The answer presets of "+ OK / Ikke OK" and "+ Ja / Nej" (Skallen's okikke and janej): a single choice with two
 * Danish options, translated on save like any option. The options stay editable.
 */
export const FIELD_PRESETS = {
  okNotOk: {label: 'Compliance module: + OK / Not OK', options: ['OK', 'Ikke OK']},
  yesNo: {label: 'Compliance module: + Yes / No', options: ['Ja', 'Nej']},
} as const;

export type FieldPreset = keyof typeof FIELD_PRESETS;

/**
 * Shown when the template could not be read. The host's interceptor turns a GET's 404 into an empty completion, so
 * there is no server message to show.
 */
export const TEMPLATE_NOT_FOUND = 'Compliance module: The template does not exist or cannot be opened';

export const TEMPLATE_NAME_REQUIRED = 'Compliance module: The template needs a name in Danish';

const DANISH_LOCALE = 'da';

/** Shown after "Gem" wrote a draft because live controls use the template. */
export const SAVED_AS_DRAFT =
  'Compliance module: The template is in use, so the change is saved as a draft. Workers see it when you publish it';

/** Shown after "Gem" saved straight to the form while an older draft still exists. */
export const STALE_DRAFT =
  'Compliance module: The template is no longer in use, so the change is saved directly. The old draft still exists: discard it, or publish it instead';

/** Shown when a template with a draft opens and no live control uses it any more. */
export const DRAFT_NOT_IN_USE = 'Compliance module: The template is no longer in use: publish the draft, or discard it';

/** The answer of a template save that live controls block: "Skabelonen er i brug: gem som kladde" (409). */
const IN_USE_STATUS = 409;

/**
 * The model as the server takes it: fields in their order, limits with a decimal point ("2,5" is sent as "2.5"),
 * and the Number-only and select-only values cleared on the other types.
 */
export function toSaveModel(model: ComplianceTemplateModel): ComplianceTemplateModel {
  const copy: ComplianceTemplateModel = structuredClone(model);
  // Read only: the server works it out on every read.
  delete copy.typeLocked;
  const logbook = copy.type === ControlTemplateType.Logbook;
  copy.fields.forEach((field, index) => {
    field.displayIndex = index;
    if (logbook) {
      // A Logbook has no frequency (the server clears it too).
      field.frequencyUnit = null;
      field.frequencyEvery = null;
    }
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
 *
 * Draft and publish: the draft read says whether live controls use the template. While they do, "Gem" writes the
 * edit as the template's draft ("Kladde") and "Udgiv" runs the template's save with it, so workers never see half an
 * edit; a 409 from a save to the form (the use began after the editor opened) leads to the same draft. A template
 * with a draft opens the draft. When a draft exists and nothing uses the template any more, the editor offers to
 * publish or discard the draft ("Kassér kladden" removes it), so a later "Udgiv" never silently overwrites a direct
 * edit. Without the draft service (it is provided by the module's routes) the editor saves as in part 2.
 */
@Component({
  selector: 'app-compliance-template-editor',
  imports: [
    FormsModule, CdkDropList, CdkDrag, CdkDragHandle, MatCard, MatIcon, MatIconButton, TranslatePipe,
    ComplianceFieldEditorComponent, CompliancePreviewComponent,
  ],
  templateUrl: './template-editor.component.html',
})
export class ComplianceTemplateEditorComponent implements OnInit, OnDestroy {
  private route = inject(ActivatedRoute);
  private router = inject(Router);
  private service = inject(ComplianceTemplatesService);
  private drafts = inject(ComplianceControlSetsService, {optional: true});
  private injector = inject(Injector);
  private dialog = inject(MatDialog);
  /** Logbooks on: the type select becomes a chip with its text, the lock line and "Skift type". */
  readonly flags = inject(ComplianceFeatureFlagsStore);
  readonly typeLockedText = TYPE_LOCKED_TEXT;
  readonly logbookAppText = LOGBOOK_APP_TEXT;

  /** The worker tags a follow-up rule can be given to. */
  workerTags: WorkerTagOption[] = [];
  private workerTagsRequested = false;

  readonly typeOptions = [ControlTemplateType.ScheduledControl, ControlTemplateType.Logbook, ControlTemplateType.BoardTask]
    .map(type => ({type, label: TEMPLATE_TYPE_LABELS[type]}));
  readonly typeLabels = TEMPLATE_TYPE_LABELS;
  readonly templatesUrl = COMPLIANCE_TEMPLATES_URL;
  readonly presets = Object.entries(FIELD_PRESETS).map(([id, preset]) => ({id: id as FieldPreset, label: preset.label}));
  readonly folderIndent = folderIndent;

  model: ComplianceTemplateModel | null = null;
  folderRows: ComplianceFolderRow[] = [];
  preview: CompliancePreviewFieldModel[] = [];
  languages: {id: number; name: string}[] = [];
  danishLanguageId = 0;
  selectedLanguageId = 0;
  /** "Skift sprog" opens the language select; it stays closed until asked for. */
  languageOpen = false;
  /** The field whose editor is open. */
  expandedIndex: number | null = null;
  saving = false;
  /** The server's reason for a refused call. */
  error: string | null = null;
  /** What the server would refuse, found before sending. */
  validationErrors: string[] = [];
  /** The template has a draft. */
  hasDraft = false;
  /** Live controls use the template (the draft read said so, or a save to the form answered 409): "Gem" writes the draft. */
  inUse = false;
  /** A save went straight to the form while the draft exists: the editor shows the saved form, not the draft. */
  staleDraft = false;
  /** What draft and publish did. */
  notice: string | null = null;

  /** The editor shows the draft: "Kladde". */
  get draftIsCurrent(): boolean {
    return this.hasDraft && !this.staleDraft;
  }

  /** A draft that nothing holds any more: publish it or discard it. */
  get draftNotNeeded(): boolean {
    return this.hasDraft && !this.inUse && !this.readOnly;
  }

  get draftNotNeededText(): string {
    return this.staleDraft ? STALE_DRAFT : DRAFT_NOT_IN_USE;
  }

  private subscriptions = new Subscription();

  ngOnInit(): void {
    // A copy opens in this component under another id: follow the route, not only its first value.
    this.subscriptions.add(this.route.paramMap.subscribe(params => this.load(Number(params.get('id')))));
  }

  /**
   * Once, for an editable template only ("Gruppe" is not shown in a locked one). Resolved lazily: without the
   * worker-tags provider the editor still works and the list stays empty.
   */
  private loadWorkerTags(): void {
    if (this.workerTagsRequested || this.readOnly) {
      return;
    }
    // Asked once: a failed lookup leaves the injector unable to retry (NG0200).
    this.workerTagsRequested = true;
    let tags: BackendConfigurationPnWorkerTagsService;
    try {
      tags = this.injector.get(BackendConfigurationPnWorkerTagsService);
    } catch (e) {
      // Angular reports a missing provider as NG0201 (named NullInjectorError, or ɵNotFound for a nested one).
      if (['NullInjectorError', 'ɵNotFound'].includes((e as {name?: string})?.name ?? '') || String(e).includes('NG0201')) {
        return;
      }
      throw e;
    }
    this.subscriptions.add(tags.getWorkerTags().subscribe({
      next: result => {
        this.workerTags = result.success && result.model ? result.model.map(t => ({id: t.id, name: t.name ?? `#${t.id}`})) : [];
      },
      error: () => {
        this.workerTags = [];
      },
    }));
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
    forkJoin([this.service.getTemplate(id), this.service.getFolders(), this.loadDraft(id)]).subscribe({
      next: ([template, folders, draft]) => {
        answered = true;
        if (folders?.success) {
          this.folderRows = flattenFolders(folders.model ?? []);
        }
        if (template?.success && template.model) {
          const state = draft?.success ? draft.model : null;
          const draftModel = state?.draft ?? null;
          this.hasDraft = !!draftModel;
          this.inUse = !!state?.inUse;
          if (!this.hasDraft) {
            this.staleDraft = false;
          }
          // After a direct save beside an old draft the editor shows what was saved, not the draft.
          this.setModel(draftModel && !this.staleDraft
            ? {...draftModel, id, isLocked: template.model.isLocked, sourceVersion: template.model.sourceVersion,
              typeLocked: template.model.typeLocked}
            : template.model);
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

  /** The template's draft state; none without the draft service, and none for a GET that completes empty. */
  private loadDraft(id: number): Observable<OperationDataResult<ComplianceTemplateDraftStateModel> | null> {
    return this.drafts ? this.drafts.getDraft(id).pipe(defaultIfEmpty(null)) : of(null);
  }

  private setModel(model: ComplianceTemplateModel): void {
    const previousId = this.model?.id;
    this.model = model;
    this.loadWorkerTags();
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

  /** A "Kræv foto" rule is met only by a live Picture field shown "Altid"; without one the rules warn (never block). */
  get photoFieldAlways(): boolean {
    return hasPictureFieldShownAlways(this.model?.fields ?? []);
  }

  loadPreview(): void {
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

  get isLogbook(): boolean {
    return this.model?.type === ControlTemplateType.Logbook;
  }

  /** The type card of the template's type (icon, label and what it is for). */
  get typeCard(): TemplateTypeCard | null {
    return TEMPLATE_TYPE_CARDS.find(card => card.type === this.model?.type) ?? null;
  }

  /** "Skift type" is offered while the type can change: an editable template that is not in use. */
  get typeChangeable(): boolean {
    return !this.readOnly && !this.model?.typeLocked;
  }

  /** "Skift type": the type dialog in switch mode; the new type is saved with "Gem". */
  changeType(): void {
    const model = this.model;
    if (!model || !this.typeChangeable) {
      return;
    }
    openTemplateTypeDialog(this.dialog, {mode: 'switch', currentType: model.type, fields: model.fields})
      .subscribe(type => {
        if (this.model === model) {
          model.type = type;
        }
      });
  }

  /** A template can not go into a locked Microting folder (it keeps the one it is in). */
  folderSelectable(row: ComplianceFolderRow): boolean {
    return !row.folder.isLocked || row.folder.id === this.model?.folderId;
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

  /** The tile icon of a field row, by field type (Skallen's `.tjr` rows). */
  fieldIcon(field: ComplianceFieldModel): string {
    return FIELD_TYPE_ICONS[field.fieldType] ?? 'edit_note';
  }

  /** "N betingelser": the field's rules, as a chip when it has any. */
  conditionCount(field: ComplianceFieldModel): number {
    return field.rules?.length ?? 0;
  }

  /** The chosen folder's whole path ("Miljøtilsyn › Kontrolplan › Foder og vand"), shown under the select. */
  get folderPath(): string {
    return folderPathOf(foldersById(this.folderRows.map(r => r.folder)), this.model?.folderId);
  }

  /** The up / down arrows of a field row: one place earlier or later. */
  moveField(index: number, delta: -1 | 1): void {
    const fields = this.model!.fields;
    const target = index + delta;
    if (target < 0 || target >= fields.length) {
      return;
    }
    moveItemInArray(fields, index, target);
    this.expandedIndex = null;
  }

  frequencyLabel(field: ComplianceFieldModel): FrequencyLabel {
    return frequencyLabelOf(field.frequencyUnit, field.frequencyEvery);
  }

  toggleField(index: number): void {
    this.expandedIndex = this.expandedIndex === index ? null : index;
  }

  addField(): void {
    this.pushField(COMPLIANCE_FIELD_TYPES[0], []);
  }

  /** A single choice with the preset's two answers, in Danish (the other languages are filled on save). */
  addPresetField(preset: FieldPreset): void {
    const languageId = this.danishLanguageId || this.selectedLanguageId;
    this.pushField('SingleSelect', FIELD_PRESETS[preset].options.map(text =>
      ({fieldOptionId: null, key: null, texts: [{languageId, text}]})));
  }

  private pushField(fieldType: string, options: ComplianceOptionModel[]): void {
    const model = this.model!;
    model.fields.push({
      fieldId: null, fieldKey: null, fieldType, required: false,
      displayIndex: model.fields.length, texts: [{languageId: this.selectedLanguageId, label: '', description: ''}],
      options, unitName: null, minValue: null, maxValue: null, decimalCount: null,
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
    this.notice = null;
    const body = toSaveModel(model);
    if (this.inUse && this.drafts) {
      this.staleDraft = false;
      this.writeDraft(body);
      return;
    }
    this.service.updateTemplate(body).subscribe({
      next: result => this.finish(result, () => {
        this.staleDraft = this.hasDraft;
        this.load(model.id);
      }),
      error: e => {
        // Fallback: a control started using the template after the editor read the draft state.
        if (httpStatus(e) === IN_USE_STATUS && this.drafts) {
          this.inUse = true;
          this.staleDraft = false;
          this.writeDraft(body);
          return;
        }
        this.stopWith(e);
      },
    });
  }

  private writeDraft(body: ComplianceTemplateModel): void {
    this.drafts!.saveDraft(body).subscribe({
      next: result => this.finish(result, () => {
        this.hasDraft = true;
        this.notice = SAVED_AS_DRAFT;
      }),
      error: e => this.stopWith(e),
    });
  }

  /** "Udgiv": the edit as it stands becomes the draft, and the draft is saved to the form. */
  publish(): void {
    const model = this.model;
    if (!model || this.readOnly || this.saving || !this.drafts) {
      return;
    }
    this.error = null;
    this.saving = true;
    this.drafts.saveDraft(toSaveModel(model)).subscribe({
      next: result => result?.success ? this.publishStored() : this.stopWith(result),
      error: e => this.stopWith(e),
    });
  }

  /** "Udgiv kladden" after a direct save: the stored draft replaces what is on the form. */
  publishStored(): void {
    const model = this.model;
    if (!model || !this.drafts) {
      return;
    }
    this.error = null;
    this.saving = true;
    this.drafts.publish(model.id).subscribe({
      next: result => this.finish(result, () => this.draftGone(model.id)),
      error: e => this.stopWith(e),
    });
  }

  /** "Udgiv kladden" in the warning: after a direct save the stored draft, else the draft as edited. */
  publishUnneededDraft(): void {
    if (this.staleDraft) {
      this.publishStored();
    } else {
      this.publish();
    }
  }

  /** "Kassér kladden": the draft is removed and the form stays as it is. */
  discardDraft(): void {
    const model = this.model;
    if (!model || !this.drafts || this.saving) {
      return;
    }
    this.error = null;
    this.saving = true;
    this.drafts.deleteDraft(model.id).subscribe({
      next: result => this.finish(result, () => this.draftGone(model.id)),
      error: e => this.stopWith(e),
    });
  }

  private draftGone(id: number): void {
    this.hasDraft = false;
    this.staleDraft = false;
    this.notice = null;
    this.load(id);
  }

  /** Ends a call: runs onSuccess, or shows the refusal. */
  private finish(result: OperationResult | null | undefined, onSuccess: () => void): void {
    this.saving = false;
    if (result?.success) {
      onSuccess();
    } else {
      this.showError(result);
    }
  }

  private stopWith(error: unknown): void {
    this.saving = false;
    this.showError(error);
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
    this.error = complianceErrorText(error);
  }
}
