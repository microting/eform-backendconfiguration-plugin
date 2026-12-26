import {beforeEach, describe, expect, it, vi} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {of} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {WorkerResignReason, WorkerSaveModel} from '../models/compliance-workers.models';
import {ComplianceWorkersService} from './compliance-workers.service';

describe('ComplianceWorkersService', () => {
  const root = 'api/backend-configuration-pn/compliance-module';
  let service: ComplianceWorkersService;
  let api: Record<string, ReturnType<typeof vi.fn>>;

  const MODEL: WorkerSaveModel = {
    firstName: 'Mette', lastName: 'Lund', employeeNo: '1021', phoneNumber: '12345678', email: '',
    languageCode: 'da', roleId: 1, hireDate: '2026-12-01', referencePeriodMonths: 4, propertyIds: [3], tagIds: [],
  };

  beforeEach(() => {
    api = {
      get: vi.fn().mockReturnValue(of({success: true})),
      post: vi.fn().mockReturnValue(of({success: true})),
      put: vi.fn().mockReturnValue(of({success: true})),
    };
    TestBed.configureTestingModule({
      providers: [ComplianceWorkersService, {provide: ApiBaseService, useValue: api}],
    });
    service = TestBed.inject(ComplianceWorkersService);
  });

  it('list GETs compliance-module/workers with the tab and only the filters that are set', () => {
    service.list({tab: 'active', search: '  ', roleId: null, tagId: undefined, propertyId: null}).subscribe();
    expect(api.get).toHaveBeenLastCalledWith(`${root}/workers`, {tab: 'active'});

    service.list({tab: 'resigned', search: ' Mette ', roleId: 2, tagId: 7, propertyId: 3}).subscribe();
    expect(api.get).toHaveBeenLastCalledWith(`${root}/workers`,
      {tab: 'resigned', search: 'Mette', roleId: 2, tagId: 7, propertyId: 3});
  });

  it('roles GETs compliance-module/worker-roles', () => {
    service.roles().subscribe();
    expect(api.get).toHaveBeenCalledWith(`${root}/worker-roles`);
  });

  it('create POSTs and update PUTs the save model', () => {
    service.create(MODEL).subscribe();
    expect(api.post).toHaveBeenCalledWith(`${root}/workers`, MODEL);
    service.update(42, MODEL).subscribe();
    expect(api.put).toHaveBeenCalledWith(`${root}/workers/42`, MODEL);
  });

  it('resign and rehire POST to the worker', () => {
    const body = {resignedAt: '2026-12-31', reason: WorkerResignReason.Other, reasonText: 'Flytter'};
    service.resign(42, body).subscribe();
    expect(api.post).toHaveBeenLastCalledWith(`${root}/workers/42/resign`, body);
    service.rehire(42).subscribe();
    expect(api.post).toHaveBeenLastCalledWith(`${root}/workers/42/rehire`, {});
  });
});
