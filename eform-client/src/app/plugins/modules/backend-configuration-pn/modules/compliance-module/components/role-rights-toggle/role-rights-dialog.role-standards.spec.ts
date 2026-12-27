import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ComplianceRoleRightsDialogComponent, RoleRightsDialogData} from './role-rights-dialog.component';

/** R17b in the switch-on preview: the role standard's gains, what stays as it is, and who keeps an own right. */
describe('ComplianceRoleRightsDialogComponent, role standards (R17b)', () => {
  let fixture: ComponentFixture<ComplianceRoleRightsDialogComponent>;

  function render(data: RoleRightsDialogData): void {
    TestBed.configureTestingModule({
      imports: [ComplianceRoleRightsDialogComponent, TranslateModule.forRoot()],
      providers: [{provide: MatDialogRef, useValue: {close: vi.fn()}}, {provide: MAT_DIALOG_DATA, useValue: data}],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceRoleRightsDialogComponent);
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  const texts = (selector: string) => Array.from<Element>(fixture.nativeElement.querySelectorAll(selector))
    .map(x => x.textContent!.replace(/\s+/g, ' ').trim());
  const text = (selector: string) => texts(selector)[0] ?? null;

  it('lists the function gains with the leader gain, and the refused functions with their reason', () => {
    render({mode: 'on', keepCount: 2, workers: [
      {siteId: 4, firstName: 'Mette', lastName: 'Lund', roleName: 'Ejer', properties: ['Nordgården'],
        gains: ['appLeader', 'adhoc', 'chemical'], refused: [{fn: 'archive', message: 'Arkiv kræver et login'}]},
    ]});

    expect(texts('#complianceRoleRightsPreview-4 .role-rights-preview-gain')).toEqual([
      '+ bliver leder i appen', '+ får Adhoc (rollens standard)', '+ får Kemi (rollens standard)',
    ]);
    expect(text('#complianceRoleRightsPreview-4 .role-rights-preview-refused'))
      .toBe('Arkiv forbliver som nu: Arkiv kræver et login');
    expect(text('#complianceRoleRightsPreviewKeep')).toBe(
      '2 medarbejdere beholder en ret, som rollens standard ikke giver. Den gemmes som deres eget valg.');
  });

  it('no keep count, no keep line', () => {
    render({mode: 'on', workers: []});
    expect(fixture.nativeElement.querySelector('#complianceRoleRightsPreviewKeep')).toBeNull();
  });
});
