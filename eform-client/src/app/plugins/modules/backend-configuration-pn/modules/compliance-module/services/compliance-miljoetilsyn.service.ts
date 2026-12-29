import {Injectable, inject} from '@angular/core';
import {Observable} from 'rxjs';
import {OperationDataResult, OperationResult} from 'src/app/common/models';
import {ApiBaseService} from 'src/app/common/services';
import {
  MiljoetilsynPropertyListModel,
  MiljoetilsynSectionsCreateModel,
  MiljoetilsynSectionsModel,
  MiljoetilsynSectionsSaveModel,
  MiljoetilsynSetupModel,
  MiljoetilsynSetupSaveModel,
  MiljoetilsynTankCreateModel,
  MiljoetilsynTankSave,
  MiljoetilsynTemplatesModel,
  MiljoetilsynTemplatesSaveModel,
} from '../models/compliance-miljoetilsyn.models';
import {COMPLIANCE_API_ROOT} from './compliance-templates.service';

/** Routes of ComplianceMiljoetilsynController.cs. */
export const ComplianceMiljoetilsynMethods = {
  Properties: `${COMPLIANCE_API_ROOT}/miljoetilsyn/properties`,
  Setup: `${COMPLIANCE_API_ROOT}/miljoetilsyn/setup`,
  PropertyRoot: `${COMPLIANCE_API_ROOT}/properties`,
  Tanks: `${COMPLIANCE_API_ROOT}/tanks`,
  Sections: `${COMPLIANCE_API_ROOT}/miljoetilsyn/sections`,
  SectionProperties: `${COMPLIANCE_API_ROOT}/miljoetilsyn/properties`,
  Templates: `${COMPLIANCE_API_ROOT}/miljoetilsyn/templates`,
};

/**
 * The Miljøtilsyn setup (E3; admin only, 404 while the module is off). A refusal answers 200 with success false and a
 * localised message.
 */
@Injectable({providedIn: 'root'})
export class ComplianceMiljoetilsynService {
  private apiBaseService = inject(ApiBaseService);

  properties(): Observable<OperationDataResult<MiljoetilsynPropertyListModel>> {
    return this.apiBaseService.get(ComplianceMiljoetilsynMethods.Properties);
  }

  setup(propertyIds: number[]): Observable<OperationDataResult<MiljoetilsynSetupModel>> {
    return this.apiBaseService.get(ComplianceMiljoetilsynMethods.Setup, {propertyIds: propertyIds.join(',')});
  }

  /** Step 1's "Gem": the ticks and the tank edits of every shown property. */
  save(model: MiljoetilsynSetupSaveModel): Observable<OperationResult> {
    return this.apiBaseService.put(ComplianceMiljoetilsynMethods.Setup, model);
  }

  /** "+ Tilføj beholder": answers the new tank's id. */
  createTank(propertyId: number, model: MiljoetilsynTankCreateModel): Observable<OperationDataResult<number>> {
    return this.apiBaseService.post(`${ComplianceMiljoetilsynMethods.PropertyRoot}/${propertyId}/tanks`, model);
  }

  updateTank(model: MiljoetilsynTankSave): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceMiljoetilsynMethods.Tanks}/${model.id}`, model);
  }

  /** "Nedlæg": the tank and its controls are closed; rounds and reports are kept. */
  closeTank(id: number, reason: string | null): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceMiljoetilsynMethods.Tanks}/${id}/close`, {reason});
  }

  /** "Genopret". */
  reopenTank(id: number): Observable<OperationResult> {
    return this.apiBaseService.put(`${ComplianceMiljoetilsynMethods.Tanks}/${id}/reopen`, {});
  }

  // ---------------------------------------------------------------- steps 2 and 3 (E4)

  sections(propertyIds: number[]): Observable<OperationDataResult<MiljoetilsynSectionsModel>> {
    return this.apiBaseService.get(ComplianceMiljoetilsynMethods.Sections, {propertyIds: propertyIds.join(',')});
  }

  /** "Opret flere": answers the new sections' ids. */
  createSections(propertyId: number, model: MiljoetilsynSectionsCreateModel): Observable<OperationDataResult<number[]>> {
    return this.apiBaseService.post(`${ComplianceMiljoetilsynMethods.SectionProperties}/${propertyId}/sections`, model);
  }

  /** "Næste: Tjeklister": the sections with the per-section task, per property. */
  saveSections(model: MiljoetilsynSectionsSaveModel): Observable<OperationResult> {
    return this.apiBaseService.put(ComplianceMiljoetilsynMethods.Sections, model);
  }

  /** × on a section: deleted, or closed with its history when it has had a control. */
  deleteSection(id: number): Observable<OperationResult> {
    return this.apiBaseService.delete(`${ComplianceMiljoetilsynMethods.Sections}/${id}`);
  }

  templates(propertyIds: number[]): Observable<OperationDataResult<MiljoetilsynTemplatesModel>> {
    return this.apiBaseService.get(ComplianceMiljoetilsynMethods.Templates, {propertyIds: propertyIds.join(',')});
  }

  /** "Gemmes som Miljøtilsyn": answers the setup's (rollout's) id, which the page then runs. */
  saveTemplates(model: MiljoetilsynTemplatesSaveModel): Observable<OperationDataResult<number>> {
    return this.apiBaseService.put(ComplianceMiljoetilsynMethods.Templates, model);
  }
}
