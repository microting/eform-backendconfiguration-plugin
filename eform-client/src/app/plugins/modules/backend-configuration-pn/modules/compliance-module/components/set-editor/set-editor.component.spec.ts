import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {HttpErrorResponse} from '@angular/common/http';
import {MatTooltip} from '@angular/material/tooltip';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ControlAppliesTo, ControlSetModel} from '../../models/compliance-control-sets.models';
import {ComplianceControlSetsService} from '../../services/compliance-control-sets.service';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';
import {ComplianceSetEditorComponent} from './set-editor.component';

const SET: ControlSetModel = {
  id: 2, name: 'Egne', description: null, isLocked: false,
  templates: [{controlTemplateId: 10, templateName: 'Vandsystem', sortOrder: 0, appliesTo: ControlAppliesTo.Property,
    fallbackRepeatType: null, fallbackRepeatEvery: null, rhythmText: 'Hver uge', fieldCount: 3}],
};

describe('ComplianceSetEditorComponent', () => {
  let fixture: ComponentFixture<ComplianceSetEditorComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;

  beforeEach(() => {
    service = {
      getSet: vi.fn(() => of({success: true, message: '', model: structuredClone(SET)})),
      replaceTemplates: vi.fn(() => throwError(() => new HttpErrorResponse({status: 409,
        error: {success: false, message: 'Sættet er låst'}}))),
      copySet: vi.fn(), deleteSet: vi.fn(() => of({success: true, message: ''})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceSetEditorComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceControlSetsService, useValue: service},
        {provide: ComplianceTemplatesService, useValue: {getTemplates: vi.fn(() => of({success: true, message: '', model: []}))}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    vi.spyOn(MatTooltip.prototype, 'show').mockImplementation(() => undefined);
    fixture = TestBed.createComponent(ComplianceSetEditorComponent);
    fixture.componentRef.setInput('set', {id: 2, name: 'Egne', isLocked: false, templateCount: 1, updatedSinceLastRun: false});
    detectChanges(fixture);
  });

  afterEach(() => {
    fixture?.destroy();
    vi.restoreAllMocks();
  });

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);

  it('shows the server\'s reason when a change is refused, and keeps the list', () => {
    q<HTMLButtonElement>('#complianceSetRemove-0')!.click();
    detectChanges(fixture);

    expect(service.replaceTemplates).toHaveBeenCalledWith(2, []);
    expect(q('#complianceSetError')!.textContent!.trim()).toBe('Sættet er låst');
    expect(q('#complianceSetRow-0')).not.toBeNull();
  });

  it('styles the row\'s "Gælder for" select like the other fields', () => {
    expect(q('#complianceSetAppliesTo-0')!.parentElement!.classList).toContain('field');
  });

  it('deletes an own set after confirmation', () => {
    q<HTMLButtonElement>('#complianceSetDeleteBtn')!.click();
    detectChanges(fixture);
    expect(service.deleteSet).not.toHaveBeenCalled();
    q<HTMLButtonElement>('#complianceSetDeleteConfirmBtn')!.click();
    detectChanges(fixture);
    expect(service.deleteSet).toHaveBeenCalledWith(2);
  });
});
