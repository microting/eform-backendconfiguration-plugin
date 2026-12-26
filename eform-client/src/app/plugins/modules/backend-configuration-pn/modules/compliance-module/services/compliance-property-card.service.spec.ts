import {beforeEach, describe, expect, it, vi} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {of} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {CompliancePropertyCardService} from './compliance-property-card.service';

describe('CompliancePropertyCardService', () => {
  const root = 'api/backend-configuration-pn/compliance-module';
  let service: CompliancePropertyCardService;
  let api: Record<string, ReturnType<typeof vi.fn>>;

  beforeEach(() => {
    api = {
      get: vi.fn().mockReturnValue(of({success: true})),
      put: vi.fn().mockReturnValue(of({success: true})),
    };
    TestBed.configureTestingModule({providers: [{provide: ApiBaseService, useValue: api}]});
    service = TestBed.inject(CompliancePropertyCardService);
  });

  it('reads the card, its closed areas and its controls under compliance-module/properties/11/card', () => {
    service.get(11).subscribe();
    service.closedAreas(11).subscribe();
    service.controls(11).subscribe();
    expect(api.get.mock.calls.map(c => c[0])).toEqual([
      `${root}/properties/11/card`, `${root}/properties/11/card/closed-areas`, `${root}/properties/11/card/controls`,
    ]);
  });

  it('close and reopen PUT R3\'s shared-locations routes', () => {
    service.close(5, true).subscribe();
    service.reopen(5).subscribe();
    expect(api.put).toHaveBeenNthCalledWith(1, `${root}/shared-locations/5/close`, {closeControls: true});
    expect(api.put).toHaveBeenNthCalledWith(2, `${root}/shared-locations/5/reopen`, {});
  });
});
