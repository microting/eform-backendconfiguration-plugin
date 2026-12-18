import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {HttpErrorResponse} from '@angular/common/http';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ComplianceTemplateModel, ControlTemplateType} from '../../models/compliance-templates.models';
import {ComplianceControlSetsService} from '../../services/compliance-control-sets.service';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';
import {ComplianceTemplateEditorComponent} from './template-editor.component';

const DANISH = 1;

function template(name: string): ComplianceTemplateModel {
  return {
    id: 7, type: ControlTemplateType.ScheduledControl, folderId: null, isLocked: false, sourceVersion: null,
    texts: [{languageId: DANISH, name, description: ''}],
    fields: [{
      fieldId: 11, fieldKey: 'a', fieldType: 'CheckBox', required: false, displayIndex: 0,
      texts: [{languageId: DANISH, label: 'Drikkenipler virker', description: ''}], options: [], unitName: null,
      minValue: null, maxValue: null, decimalCount: null, frequencyUnit: null, frequencyEvery: null, retired: false,
      rules: [],
    }],
  };
}

const IN_USE = new HttpErrorResponse({status: 409, statusText: 'Conflict',
  error: {success: false, message: 'Skabelonen er i brug: gem som kladde'}});

/** Draft and publish in the editor (the draft service comes from the module's routes). */
describe('ComplianceTemplateEditorComponent draft and publish', () => {
  let fixture: ComponentFixture<ComplianceTemplateEditorComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let drafts: Record<string, ReturnType<typeof vi.fn>>;
  let storedDraft: ComplianceTemplateModel | null;
  /** What the server says of live controls on the template. */
  let inUse: boolean;

  function setUp(draft: ComplianceTemplateModel | null, used: boolean): void {
    storedDraft = draft;
    inUse = used;
    service = {
      getTemplate: vi.fn(() => of({success: true, message: '', model: template('Vandsystem')})),
      getFolders: vi.fn(() => of({success: true, message: '', model: []})),
      getPreview: vi.fn(() => of({success: true, message: '', model: []})),
      updateTemplate: vi.fn(() => of({success: true, message: ''})),
      copyTemplate: vi.fn(),
    };
    drafts = {
      getDraft: vi.fn(() => of({success: true, message: '',
        model: {inUse, draft: storedDraft ? structuredClone(storedDraft) : null}})),
      saveDraft: vi.fn((model: ComplianceTemplateModel) => {
        storedDraft = structuredClone(model);
        return of({success: true, message: ''});
      }),
      publish: vi.fn(() => {
        storedDraft = null;
        return of({success: true, message: ''});
      }),
      deleteDraft: vi.fn(() => {
        storedDraft = null;
        return of({success: true, message: ''});
      }),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceTemplateEditorComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceTemplatesService, useValue: service},
        {provide: ComplianceControlSetsService, useValue: drafts},
        {provide: Router, useValue: {navigate: vi.fn()}},
        {provide: ActivatedRoute, useValue: {paramMap: of(convertToParamMap({id: '7'}))}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  }

  async function render(): Promise<void> {
    fixture = TestBed.createComponent(ComplianceTemplateEditorComponent);
    await refresh();
  }

  async function refresh(): Promise<void> {
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string): string => q(selector)!.textContent!.trim();

  async function type(selector: string, value: string): Promise<void> {
    const input = q<HTMLInputElement>(selector)!;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    await refresh();
  }

  async function click(selector: string): Promise<void> {
    q<HTMLButtonElement>(selector)!.click();
    await refresh();
  }

  const name = (): string => q<HTMLInputElement>('#complianceEditorName')!.value;

  it('saves a template in use as Kladde and publishes with Udgiv', async () => {
    setUp(null, true);
    await render();
    expect(drafts.getDraft).toHaveBeenCalledWith(7);
    expect(q('#complianceEditorDraftBadge')).toBeNull();
    expect(q('#complianceEditorPublishBtn')).toBeNull();

    await type('#complianceEditorName', 'Vandsystem v2');
    await click('#complianceEditorSaveBtn');

    // The server said the template is in use: no save to the form, so no refused save and no error toast.
    expect(service.updateTemplate).not.toHaveBeenCalled();
    expect(drafts.saveDraft).toHaveBeenCalledTimes(1);
    expect(drafts.saveDraft.mock.calls[0][0].texts[0].name).toBe('Vandsystem v2');
    expect(text('#complianceEditorDraftBadge')).toBe('Kladde');
    expect(text('#complianceEditorNotice')).toContain('gemt som kladde');
    expect(q('#complianceEditorError')).toBeNull();
    expect(q('#complianceEditorStaleDraft')).toBeNull();

    expect(text('#complianceEditorPublishBtn')).toBe('Udgiv');
    await type('#complianceEditorName', 'Vandsystem v3');
    await click('#complianceEditorPublishBtn');
    expect(drafts.saveDraft.mock.calls[1][0].texts[0].name).toBe('Vandsystem v3');
    expect(drafts.publish).toHaveBeenCalledWith(7);
    expect(q('#complianceEditorDraftBadge')).toBeNull();
    expect(q('#complianceEditorPublishBtn')).toBeNull();
    expect(service.getTemplate).toHaveBeenCalledTimes(2);
  });

  it('falls back to the draft when a save to the form answers 409, and keeps "Gem" on the draft after it', async () => {
    setUp(null, false);
    service.updateTemplate.mockReturnValue(throwError(() => IN_USE));
    await render();

    await click('#complianceEditorSaveBtn');
    expect(service.updateTemplate).toHaveBeenCalledTimes(1);
    expect(drafts.saveDraft).toHaveBeenCalledTimes(1);
    expect(text('#complianceEditorDraftBadge')).toBe('Kladde');
    expect(q('#complianceEditorError')).toBeNull();

    await click('#complianceEditorSaveBtn');
    expect(service.updateTemplate).toHaveBeenCalledTimes(1);
    expect(drafts.saveDraft).toHaveBeenCalledTimes(2);
  });

  it('opens the draft of a template in use, as Kladde', async () => {
    setUp(template('Vandsystem (kladde)'), true);
    await render();

    expect(name()).toBe('Vandsystem (kladde)');
    expect(text('#complianceEditorDraftBadge')).toBe('Kladde');
    expect(text('#complianceEditorPublishBtn')).toBe('Udgiv');
    expect(q('#complianceEditorStaleDraft')).toBeNull();
  });

  it('offers to publish or discard a draft that nothing uses any more, and discards it without publishing', async () => {
    setUp(template('Vandsystem (kladde)'), false);
    await render();

    expect(name()).toBe('Vandsystem (kladde)');
    expect(text('#complianceEditorStaleDraft')).toContain('udgiv kladden, eller kassér den');
    expect(q('#complianceEditorPublishBtn')).toBeNull();

    await click('#complianceEditorDiscardDraftBtn');
    expect(drafts.deleteDraft).toHaveBeenCalledWith(7);
    expect(drafts.saveDraft).not.toHaveBeenCalled();
    expect(drafts.publish).not.toHaveBeenCalled();
    expect(q('#complianceEditorStaleDraft')).toBeNull();
    expect(q('#complianceEditorDraftBadge')).toBeNull();
    expect(name()).toBe('Vandsystem');
  });

  it('publishes an unneeded draft as edited', async () => {
    setUp(template('Vandsystem (kladde)'), false);
    await render();

    await type('#complianceEditorName', 'Vandsystem (kladde) rettet');
    await click('#complianceEditorPublishDraftBtn');
    expect(drafts.saveDraft.mock.calls[0][0].texts[0].name).toBe('Vandsystem (kladde) rettet');
    expect(drafts.publish).toHaveBeenCalledWith(7);
    expect(q('#complianceEditorStaleDraft')).toBeNull();
  });

  it('after a save straight to the form beside the draft, shows what was saved and offers discard or the old draft', async () => {
    setUp(template('Vandsystem (kladde)'), false);
    service.getTemplate.mockReturnValue(of({success: true, message: '', model: template('Vandsystem (kladde) rettet')}));
    await render();

    await type('#complianceEditorName', 'Vandsystem (kladde) rettet');
    await click('#complianceEditorSaveBtn');

    expect(service.updateTemplate).toHaveBeenCalledTimes(1);
    expect(drafts.saveDraft).not.toHaveBeenCalled();
    expect(text('#complianceEditorStaleDraft')).toContain('gemt direkte');
    expect(q('#complianceEditorDraftBadge')).toBeNull();
    expect(name()).toBe('Vandsystem (kladde) rettet');

    await click('#complianceEditorPublishDraftBtn');
    // The old draft as stored, not the edit.
    expect(drafts.saveDraft).not.toHaveBeenCalled();
    expect(drafts.publish).toHaveBeenCalledWith(7);
    expect(q('#complianceEditorStaleDraft')).toBeNull();
  });

  it('shows Kladde and Udgiv when "Gem" writes the draft after a direct save, once a control uses the template', async () => {
    setUp(template('Vandsystem (kladde)'), false);
    service.updateTemplate.mockImplementation(() => {
      // A control starts using the template while the direct save goes through: the reload says so.
      inUse = true;
      return of({success: true, message: ''});
    });
    await render();

    await click('#complianceEditorSaveBtn');
    expect(service.updateTemplate).toHaveBeenCalledTimes(1);

    await type('#complianceEditorName', 'Vandsystem v2');
    await click('#complianceEditorSaveBtn');
    expect(service.updateTemplate).toHaveBeenCalledTimes(1);
    expect(drafts.saveDraft).toHaveBeenCalledTimes(1);
    expect(text('#complianceEditorDraftBadge')).toBe('Kladde');
    expect(text('#complianceEditorPublishBtn')).toBe('Udgiv');
  });
});
