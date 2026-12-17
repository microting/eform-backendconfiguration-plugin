import {beforeEach, describe, expect, it, vi} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {HttpErrorResponse} from '@angular/common/http';
import {of} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {ControlTemplateType} from '../models/compliance-templates.models';
import {ComplianceTemplatesService, complianceErrorMessage} from './compliance-templates.service';

describe('ComplianceTemplatesService', () => {
  const root = 'api/backend-configuration-pn/compliance-module';
  let service: ComplianceTemplatesService;
  let api: Record<string, ReturnType<typeof vi.fn>>;

  beforeEach(() => {
    api = {
      get: vi.fn().mockReturnValue(of({success: true})),
      post: vi.fn().mockReturnValue(of({success: true})),
      put: vi.fn().mockReturnValue(of({success: true})),
      delete: vi.fn().mockReturnValue(of({success: true})),
    };
    TestBed.configureTestingModule({providers: [{provide: ApiBaseService, useValue: api}]});
    service = TestBed.inject(ComplianceTemplatesService);
  });

  it('uses the routes of ComplianceFoldersController and ComplianceTemplatesController', () => {
    service.getFolders().subscribe();
    service.createFolder({name: 'Egne', parentId: null}).subscribe();
    service.getTemplates({folderId: 5, type: ControlTemplateType.ScheduledControl, search: 'vand'}).subscribe();
    service.getTemplate(7).subscribe();
    service.createTemplate({name: 'Vandsystem', type: ControlTemplateType.ScheduledControl, folderId: null}).subscribe();
    service.updateTemplate({id: 7} as any).subscribe();
    service.copyTemplate(7, {folderId: null}).subscribe();
    service.deleteTemplate(7).subscribe();
    service.getPreview(7, 1).subscribe();

    expect(api.get.mock.calls).toEqual([
      [`${root}/folders`],
      [`${root}/templates`, {folderId: 5, type: 1, search: 'vand'}],
      [`${root}/templates/7`],
      [`${root}/templates/7/preview`, {languageId: 1}],
    ]);
    expect(api.post.mock.calls).toEqual([
      [`${root}/folders`, {name: 'Egne', parentId: null}],
      [`${root}/templates`, {name: 'Vandsystem', type: 1, folderId: null}],
      [`${root}/templates/7/copy`, {folderId: null}],
    ]);
    expect(api.put).toHaveBeenCalledWith(`${root}/templates/7`, {id: 7});
    expect(api.delete).toHaveBeenCalledWith(`${root}/templates/7`);
  });

  it('reads the Danish reason of a refusal', () => {
    const conflict = new HttpErrorResponse({status: 409, error: {success: false, message: 'Skabelonen er låst'}});
    expect(complianceErrorMessage(conflict)).toBe('Skabelonen er låst');
    expect(complianceErrorMessage({success: false, message: 'Mappen findes ikke'})).toBe('Mappen findes ikke');
    // The host's interceptor rethrows a 400 as an empty string.
    expect(complianceErrorMessage('')).toBeUndefined();
    expect(complianceErrorMessage(null)).toBeUndefined();
  });
});
