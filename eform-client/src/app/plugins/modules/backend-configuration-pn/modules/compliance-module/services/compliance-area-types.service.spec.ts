import {beforeEach, describe, expect, it, vi} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {of} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {LocationModule, PropertyLocationKind} from '../models/compliance-locations.models';
import {ComplianceAreaTypesService} from './compliance-area-types.service';

describe('ComplianceAreaTypesService', () => {
  const root = 'api/backend-configuration-pn/compliance-module';
  let service: ComplianceAreaTypesService;
  let api: Record<string, ReturnType<typeof vi.fn>>;

  beforeEach(() => {
    api = {
      get: vi.fn().mockReturnValue(of({success: true})),
      post: vi.fn().mockReturnValue(of({success: true})),
      put: vi.fn().mockReturnValue(of({success: true})),
      delete: vi.fn().mockReturnValue(of({success: true})),
    };
    // Not providedIn root: the page provides it.
    TestBed.configureTestingModule({
      providers: [ComplianceAreaTypesService, {provide: ApiBaseService, useValue: api}],
    });
    service = TestBed.inject(ComplianceAreaTypesService);
  });

  it('list GETs compliance-module/area-types', () => {
    service.list().subscribe();
    expect(api.get).toHaveBeenCalledWith(`${root}/area-types`);
  });

  it('usage GETs compliance-module/area-types/usage', () => {
    service.usage().subscribe();
    expect(api.get).toHaveBeenCalledWith(`${root}/area-types/usage`);
  });

  it('create POSTs the body to compliance-module/area-types', () => {
    const body = {name: 'Farestald', kind: PropertyLocationKind.Stable, color: '#d04d4d',
      modules: [LocationModule.Compliance, LocationModule.TailBite]};
    service.create(body).subscribe();
    expect(api.post).toHaveBeenCalledWith(`${root}/area-types`, body);
  });

  it('update PUTs compliance-module/area-types/7', () => {
    const body = {name: 'Farestald', color: null, modules: [LocationModule.Compliance], sortOrder: 2};
    service.update(7, body).subscribe();
    expect(api.put).toHaveBeenCalledWith(`${root}/area-types/7`, body);
  });

  it('close and reopen PUT compliance-module/area-types/7/close and /reopen', () => {
    service.close(7).subscribe();
    expect(api.put).toHaveBeenLastCalledWith(`${root}/area-types/7/close`, {});
    service.reopen(7).subscribe();
    expect(api.put).toHaveBeenLastCalledWith(`${root}/area-types/7/reopen`, {});
  });

  it('delete DELETEs compliance-module/area-types/7', () => {
    service.delete(7).subscribe();
    expect(api.delete).toHaveBeenCalledWith(`${root}/area-types/7`);
  });

  it('setLocationType PUTs {areaTypeId: 7} and {areaTypeId: null} to compliance-module/shared-locations/5/type', () => {
    service.setLocationType(5, 7).subscribe();
    expect(api.put).toHaveBeenLastCalledWith(`${root}/shared-locations/5/type`, {areaTypeId: 7});
    service.setLocationType(5, null).subscribe();
    expect(api.put).toHaveBeenLastCalledWith(`${root}/shared-locations/5/type`, {areaTypeId: null});
  });
});
