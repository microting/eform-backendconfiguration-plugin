import {beforeEach, describe, expect, it, vi} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {of} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {LocationModule, PropertyLocationKind} from '../models/compliance-locations.models';
import {ComplianceLocationsService} from './compliance-locations.service';

describe('ComplianceLocationsService', () => {
  const root = 'api/backend-configuration-pn/compliance-module';
  let service: ComplianceLocationsService;
  let api: Record<string, ReturnType<typeof vi.fn>>;

  beforeEach(() => {
    api = {
      get: vi.fn().mockReturnValue(of({success: true})),
      post: vi.fn().mockReturnValue(of({success: true})),
      put: vi.fn().mockReturnValue(of({success: true})),
      delete: vi.fn().mockReturnValue(of({success: true})),
    };
    TestBed.configureTestingModule({providers: [{provide: ApiBaseService, useValue: api}]});
    service = TestBed.inject(ComplianceLocationsService);
  });

  it('getTree GETs compliance-module/properties/11/locations', () => {
    service.getTree(11).subscribe();
    expect(api.get).toHaveBeenCalledWith(`${root}/properties/11/locations`);
  });

  it('create POSTs the given body to compliance-module/properties/11/locations', () => {
    const body = {parentId: null, kind: PropertyLocationKind.Stable, name: 'Stald'};
    service.create(11, body).subscribe();
    expect(api.post).toHaveBeenCalledWith(`${root}/properties/11/locations`, body);
  });

  it('update PUTs compliance-module/locations/5', () => {
    const body = {parentId: null, name: 'Stald 2', sortOrder: 3};
    service.update(5, body).subscribe();
    expect(api.put).toHaveBeenCalledWith(`${root}/locations/5`, body);
  });

  it('delete DELETEs compliance-module/locations/5 with closeControls as a query parameter', () => {
    service.delete(5, true).subscribe();
    expect(api.delete).toHaveBeenCalledWith(`${root}/locations/5`, {closeControls: true});
  });

  it('setModules PUTs {modules: [1, 2]} to compliance-module/shared-locations/5/modules', () => {
    service.setModules(5, [LocationModule.Compliance, LocationModule.TailBite]).subscribe();
    expect(api.put).toHaveBeenCalledWith(`${root}/shared-locations/5/modules`, {modules: [1, 2]});
  });

  it('setModuleOnMany PUTs the body to compliance-module/properties/11/shared-locations/modules', () => {
    const body = {locationIds: [5, 6], module: LocationModule.TailBite, enabled: false};
    service.setModuleOnMany(11, body).subscribe();
    expect(api.put).toHaveBeenCalledWith(`${root}/properties/11/shared-locations/modules`, body);
  });
});
