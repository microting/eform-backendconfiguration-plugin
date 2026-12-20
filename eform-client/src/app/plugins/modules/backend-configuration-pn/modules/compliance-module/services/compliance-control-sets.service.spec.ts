import {beforeEach, describe, expect, it, vi} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {of} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {ComplianceControlSetsService} from './compliance-control-sets.service';
import {ComplianceRolloutsService} from './compliance-rollouts.service';

const root = 'api/backend-configuration-pn/compliance-module';

function apiMock(): Record<string, ReturnType<typeof vi.fn>> {
  return {
    get: vi.fn().mockReturnValue(of({success: true})),
    post: vi.fn().mockReturnValue(of({success: true})),
    postNoToast: vi.fn().mockReturnValue(of({success: true})),
    put: vi.fn().mockReturnValue(of({success: true})),
    delete: vi.fn().mockReturnValue(of({success: true})),
  };
}

describe('ComplianceControlSetsService', () => {
  let api: Record<string, ReturnType<typeof vi.fn>>;
  let service: ComplianceControlSetsService;

  beforeEach(() => {
    api = apiMock();
    TestBed.configureTestingModule({providers: [ComplianceControlSetsService, {provide: ApiBaseService, useValue: api}]});
    service = TestBed.inject(ComplianceControlSetsService);
  });

  it('uses the routes of ComplianceControlSetsController and both draft controllers', () => {
    service.getSets().subscribe();
    service.getSet(2).subscribe();
    service.createSet({name: 'Egne', description: null}).subscribe();
    service.updateSet(2, {name: 'Egne 2', description: null}).subscribe();
    service.deleteSet(2).subscribe();
    service.copySet(1).subscribe();
    service.replaceTemplates(2, []).subscribe();
    service.getDraft(7).subscribe();
    service.saveDraft({id: 7} as any).subscribe();
    service.publish(7).subscribe();
    service.deleteDraft(7).subscribe();

    expect(api.get.mock.calls).toEqual([[`${root}/sets`], [`${root}/sets/2`], [`${root}/templates/7/draft`]]);
    expect(api.post.mock.calls).toEqual([
      [`${root}/sets`, {name: 'Egne', description: null}],
      [`${root}/sets/1/copy`, {}],
      [`${root}/templates/7/publish`, {}],
    ]);
    expect(api.put.mock.calls).toEqual([
      [`${root}/sets/2`, {name: 'Egne 2', description: null}],
      [`${root}/sets/2/templates`, []],
      [`${root}/templates/7/draft`, {id: 7}],
    ]);
    expect(api.delete.mock.calls).toEqual([[`${root}/sets/2`], [`${root}/templates/7/draft`]]);
  });
});

describe('ComplianceRolloutsService', () => {
  let api: Record<string, ReturnType<typeof vi.fn>>;
  let service: ComplianceRolloutsService;

  beforeEach(() => {
    api = apiMock();
    TestBed.configureTestingModule({providers: [ComplianceRolloutsService, {provide: ApiBaseService, useValue: api}]});
    service = TestBed.inject(ComplianceRolloutsService);
  });

  it('uses the routes of ComplianceRolloutsController, the group check as repeated keys', () => {
    service.getRollouts().subscribe();
    service.getRollout(4).subscribe();
    service.checkGroup(5, [1, 2]).subscribe();
    service.createRollout({id: 0} as any).subscribe();
    service.updateRollout({id: 4} as any).subscribe();
    service.preview(4).subscribe();
    service.startRun(4).subscribe();
    service.runProperty(4, 70, 101).subscribe();

    expect(api.get.mock.calls).toEqual([
      [`${root}/rollouts`],
      [`${root}/rollouts/4`],
      [`${root}/rollouts/group-check?workerTagId=5&propertyIds=1&propertyIds=2`],
    ]);
    expect(api.post.mock.calls).toEqual([
      [`${root}/rollouts`, {id: 0}],
      [`${root}/rollouts/4/preview`, {}],
      [`${root}/rollouts/4/runs`, {}],
    ]);
    expect(api.put.mock.calls).toEqual([[`${root}/rollouts/4`, {id: 4}]]);
    expect(api.postNoToast.mock.calls).toEqual([[`${root}/rollouts/4/runs/70/properties/101`, {}]]);
  });
});
