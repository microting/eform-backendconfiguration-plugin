import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {Router} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ComplianceTemplateListItemModel, ControlTemplateType} from '../../models/compliance-templates.models';
import {ComplianceFeatureFlagsStore} from '../../services/compliance-feature-flags.store';
import {ComplianceTemplatesService} from '../../services/compliance-templates.service';
import {ComplianceTemplateTypeDialogComponent} from '../template-type-dialog/template-type-dialog.component';
import {ComplianceTemplatesPageComponent} from './templates-page.component';

const ROWS: ComplianceTemplateListItemModel[] = [
  {id: 21, type: ControlTemplateType.ScheduledControl, name: 'Ugetjek stald', firstFieldLabels: ['Foder'],
    folderId: null, folderName: null, fieldCount: 1, isLocked: false},
];

/** Roadmap L1: "+ Ny tjekliste" and "Kopiér som …" while logbooks are on (the flag off is templates-page.component.spec.ts). */
describe('ComplianceTemplatesPageComponent with logbooks', () => {
  let fixture: ComponentFixture<ComplianceTemplatesPageComponent>;
  let service: Record<string, ReturnType<typeof vi.fn>>;
  let dialogOpen: ReturnType<typeof vi.fn>;
  let chosen: ControlTemplateType | undefined;

  function setUp(logbooks: boolean): void {
    service = {
      getTranslationStatus: vi.fn(() => of({success: true, message: '', model: {templateCount: 0, available: true}})),
      getFolders: vi.fn(() => of({success: true, message: '', model: []})),
      getTemplates: vi.fn(() => of({success: true, message: '', model: structuredClone(ROWS)})),
      createTemplate: vi.fn(() => of({success: true, message: '', model: 30})),
      copyTemplate: vi.fn(() => of({success: true, message: '', model: 31})),
    };
    dialogOpen = vi.fn(() => ({afterClosed: () => of(chosen)}));
    TestBed.configureTestingModule({
      imports: [ComplianceTemplatesPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceTemplatesService, useValue: service},
        {provide: Router, useValue: {navigate: vi.fn()}},
        {provide: MatDialog, useValue: {open: dialogOpen}},
      ],
    });
    TestBed.inject(ComplianceFeatureFlagsStore).logbooks.set(logbooks);
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceTemplatesPageComponent);
    detectChanges(fixture);
  }

  beforeEach(() => {
    chosen = undefined;
  });

  afterEach(() => fixture?.destroy());

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);

  function createNamed(name: string): void {
    const input = q<HTMLInputElement>('#complianceNewTemplateName')!;
    input.value = name;
    input.dispatchEvent(new Event('input'));
    detectChanges(fixture);
    q<HTMLButtonElement>('#complianceNewTemplateSaveBtn')!.click();
  }

  it('flag off: + Ny tjekliste opens the name bar at once, as before', () => {
    setUp(false);

    q<HTMLButtonElement>('#complianceNewTemplateBtn')!.click();
    detectChanges(fixture);

    expect(dialogOpen).not.toHaveBeenCalled();
    expect(q('#complianceNewTemplateBar')).not.toBeNull();
  });

  it('flag on: the type comes first, then the name bar creates that type', () => {
    chosen = ControlTemplateType.Logbook;
    setUp(true);

    q<HTMLButtonElement>('#complianceNewTemplateBtn')!.click();
    detectChanges(fixture);

    expect(dialogOpen).toHaveBeenCalledWith(ComplianceTemplateTypeDialogComponent,
      expect.objectContaining({data: {mode: 'create'}}));
    createNamed('Skadedyr');
    expect(service.createTemplate).toHaveBeenCalledWith({name: 'Skadedyr', type: ControlTemplateType.Logbook, folderId: null});
  });

  it('flag on: closing the type dialog opens nothing', () => {
    setUp(true);

    q<HTMLButtonElement>('#complianceNewTemplateBtn')!.click();
    detectChanges(fixture);

    expect(q('#complianceNewTemplateBar')).toBeNull();
  });

  it('flag on: Kopiér som … copies into the chosen type', () => {
    chosen = ControlTemplateType.Logbook;
    setUp(true);

    fixture.componentInstance.copyAs(ROWS[0]);

    expect(dialogOpen).toHaveBeenCalledWith(ComplianceTemplateTypeDialogComponent,
      expect.objectContaining({data: {mode: 'copy', name: 'Ugetjek stald', templateId: 21}}));
    expect(service.copyTemplate).toHaveBeenCalledWith(21, {folderId: null, targetType: ControlTemplateType.Logbook});
  });
});
