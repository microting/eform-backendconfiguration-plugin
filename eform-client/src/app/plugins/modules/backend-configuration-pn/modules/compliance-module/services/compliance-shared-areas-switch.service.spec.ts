import {beforeEach, describe, expect, it, vi} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {of} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {ComplianceSharedAreasSwitchService} from './compliance-shared-areas-switch.service';

describe('ComplianceSharedAreasSwitchService', () => {
  const root = 'api/backend-configuration-pn/compliance-module/shared-areas';
  let service: ComplianceSharedAreasSwitchService;
  let api: Record<string, ReturnType<typeof vi.fn>>;

  beforeEach(() => {
    api = {
      get: vi.fn().mockReturnValue(of({success: true})),
      put: vi.fn().mockReturnValue(of({success: true})),
    };
    TestBed.configureTestingModule({providers: [{provide: ApiBaseService, useValue: api}]});
    service = TestBed.inject(ComplianceSharedAreasSwitchService);
  });

  it('get GETs shared-areas/switch', () => {
    service.get().subscribe();
    expect(api.get).toHaveBeenCalledWith(`${root}/switch`);
  });

  it('set PUTs {enabled} to shared-areas/switch', () => {
    service.set(true).subscribe();
    service.set(false).subscribe();
    expect(api.put.mock.calls).toEqual([[`${root}/switch`, {enabled: true}], [`${root}/switch`, {enabled: false}]]);
  });

  it('preview GETs shared-areas/switch/preview', () => {
    service.preview().subscribe();
    expect(api.get).toHaveBeenCalledWith(`${root}/switch/preview`);
  });

  it('runs GETs shared-areas/switch-runs', () => {
    service.runs().subscribe();
    expect(api.get).toHaveBeenCalledWith(`${root}/switch-runs`);
  });
});
