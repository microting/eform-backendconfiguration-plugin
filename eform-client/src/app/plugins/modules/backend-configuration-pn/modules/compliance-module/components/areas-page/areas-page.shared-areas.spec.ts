import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {ActivatedRoute, Router, convertToParamMap} from '@angular/router';
import {TranslateModule} from '@ngx-translate/core';
import {of, throwError} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {BackendConfigurationPnPropertiesService} from '../../../../services';
import {detectChanges} from '../../../../testing/detect-changes';
import {ComplianceLocationsService} from '../../services/compliance-locations.service';
import {ComplianceSharedAreasSwitchService} from '../../services/compliance-shared-areas-switch.service';
import {ComplianceLocationsTreeComponent} from '../locations-tree/locations-tree.component';
import {ComplianceAreasPageComponent} from './areas-page.component';

/** "Områder" reads the shared areas switch once and tells the tree, so a tank's rename asks only while it is on. */
describe('ComplianceAreasPageComponent and the shared areas switch', () => {
  let fixture: ComponentFixture<ComplianceAreasPageComponent>;
  let switchService: {get: ReturnType<typeof vi.fn>};

  beforeEach(() => {
    switchService = {get: vi.fn(() => of({success: true, message: '', model: {enabled: true, lastRun: null}}))};
    TestBed.configureTestingModule({
      imports: [ComplianceAreasPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceSharedAreasSwitchService, useValue: switchService},
        {provide: ComplianceLocationsService, useValue: {getTree: vi.fn(() => of({success: true, message: '', model: []}))}},
        {provide: ApiBaseService, useValue: {get: vi.fn(() => of({success: true, message: '', model: []}))}},
        {provide: BackendConfigurationPnPropertiesService, useValue: {
          getAllPropertiesDictionary: vi.fn(() => of({success: true, message: '', model: [{id: 11, name: 'Ejendom A'}]})),
        }},
        {provide: Router, useValue: {navigate: vi.fn()}},
        {provide: ActivatedRoute, useValue: {snapshot: {queryParamMap: convertToParamMap({tab: 'places'})}}},
      ],
    });
  });

  afterEach(() => fixture?.destroy());

  async function tree(): Promise<ComplianceLocationsTreeComponent> {
    fixture = TestBed.createComponent(ComplianceAreasPageComponent);
    detectChanges(fixture);
    await fixture.whenStable();
    detectChanges(fixture);
    const {componentInstance} = fixture.debugElement.query(d => d.componentInstance instanceof ComplianceLocationsTreeComponent);
    return componentInstance;
  }

  it('reads the switch once and passes "on" to the tree', async () => {
    expect((await tree()).sharedAreasOn).toBe(true);
    expect(switchService.get).toHaveBeenCalledTimes(1);
  });

  it('passes "off" when the switch is off, refused, or cannot be read', async () => {
    switchService.get.mockReturnValue(of({success: true, message: '', model: {enabled: false, lastRun: null}}));
    expect((await tree()).sharedAreasOn).toBe(false);
    fixture.destroy();

    switchService.get.mockReturnValue(of({success: false, message: 'Ikke fundet'}));
    expect((await tree()).sharedAreasOn).toBe(false);
    fixture.destroy();

    switchService.get.mockReturnValue(throwError(() => ({status: 404})));
    expect((await tree()).sharedAreasOn).toBe(false);
  });
});
