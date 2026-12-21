import {describe, it, expect, beforeEach, vi} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {provideNativeDateAdapter} from '@angular/material/core';
import {MatDialog} from '@angular/material/dialog';
import {provideNoopAnimations} from '@angular/platform-browser/animations';
import {ActivatedRoute, convertToParamMap} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {ToastrService} from 'ngx-toastr';
import {BehaviorSubject, of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {BackendConfigurationPnTailBiteService} from '../../../../services';
import {TailBiteLocationsPageComponent} from './tail-bite-locations-page.component';

/** The rendered page: on an area another module also uses, rename and move are off and say why. */
describe('TailBiteLocationsPageComponent (DOM)', () => {
  const tree = {propertyId: 3, treeVersion: 1, actionTypes: [], locations: [
    {id: 1, parentId: null, name: 'Ejendom', depth: 0, sortOrder: 0, qrCode: 'qa', removed: false},
    {id: 2, parentId: 1, name: 'Stald A', depth: 1, sortOrder: 0, qrCode: 'qb', removed: false, alsoUsedIn: [1]},
  ]};
  let el: HTMLElement;

  beforeEach(async () => {
    const ok = () => vi.fn().mockReturnValue(of({success: true, model: []}));
    TestBed.configureTestingModule({
      imports: [TranslateModule.forRoot(), TailBiteLocationsPageComponent],
      providers: [
        provideNoopAnimations(),
        provideNativeDateAdapter(),
        {provide: BackendConfigurationPnTailBiteService, useValue: {
          getTree: vi.fn().mockReturnValue(of({success: true, model: tree})), getRules: ok(), getOccupancy: ok(),
        }},
        {provide: ActivatedRoute, useValue: {queryParamMap: new BehaviorSubject(convertToParamMap({propertyId: '3'}))}},
        {provide: ToastrService, useValue: {error: vi.fn()}},
        {provide: MatDialog, useValue: {open: vi.fn()}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    const fixture = TestBed.createComponent(TailBiteLocationsPageComponent);
    fixture.detectChanges();
    // Select Stald A the way a user does: a click on its row.
    el = fixture.nativeElement;
    el.querySelector<HTMLElement>('#tailBiteLocationRow-2')!.click();
    fixture.detectChanges();
    // ngModel applies [disabled] a tick later.
    await fixture.whenStable();
    fixture.detectChanges();
    el = fixture.nativeElement;
  });

  it('disables rename and move on a shared area and gives both the notice as their title', () => {
    const notice = 'Området bruges også i Compliance. Omdøb eller slet det under Compliance (ny) › Områder.';
    const rename = el.querySelector<HTMLButtonElement>('#tailBiteRenameBtn')!;
    expect(rename.disabled).toBe(true);
    expect(rename.getAttribute('title')).toBe(notice);
    expect(el.querySelector('#tailBiteSharedNotice')!.textContent!.trim()).toBe(notice);
    const move = el.querySelector('#tailBiteMoveSelect')!;
    expect(move.getAttribute('title')).toBe(notice);
    expect(move.getAttribute('aria-disabled')).toBe('true');
    expect(el.querySelector<HTMLButtonElement>('#tailBiteAddChildBtn')!.disabled).toBe(false);
  });
});
