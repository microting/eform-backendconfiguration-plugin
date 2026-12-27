import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ComplianceRoleRightsDialogComponent, RoleRightsDialogData} from './role-rights-dialog.component';

describe('ComplianceRoleRightsDialogComponent (R17a)', () => {
  let fixture: ComponentFixture<ComplianceRoleRightsDialogComponent>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};

  function render(data: RoleRightsDialogData): void {
    dialogRef = {close: vi.fn()};
    TestBed.configureTestingModule({
      imports: [ComplianceRoleRightsDialogComponent, TranslateModule.forRoot()],
      providers: [{provide: MatDialogRef, useValue: dialogRef}, {provide: MAT_DIALOG_DATA, useValue: data}],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceRoleRightsDialogComponent);
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  const text = (selector: string) => (fixture.nativeElement.querySelector(selector) as HTMLElement | null)
    ?.textContent?.replace(/\s+/g, ' ').trim() ?? null;

  it('lists who gains what, by name, role and property, worded as an app right', () => {
    render({mode: 'on', workers: [
      {siteId: 4, firstName: 'Mette', lastName: 'Lund', roleName: 'Afsnitsleder', properties: ['Nordgården', 'Sydgården'],
        gains: ['appLeader']},
      {siteId: 5, firstName: 'Ivan', lastName: 'Petrenko', roleName: 'Ejer', properties: [], gains: ['appLeader']},
    ]});

    expect(text('#complianceRoleRightsDialogTitle')).toBe('Slå rolle-rettigheder til?');
    expect(text('#complianceRoleRightsDialogLead')).toContain('Ingen mister noget, og på web ændres intet.');
    expect(text('#complianceRoleRightsPreview-4 .role-rights-preview-name')).toBe('Mette Lund');
    expect(text('#complianceRoleRightsPreview-4 .role-rights-preview-role')).toBe('Afsnitsleder');
    expect(text('#complianceRoleRightsPreview-4 .role-rights-preview-gain')).toBe('+ bliver leder i appen');
    expect(text('#complianceRoleRightsPreview-4 .role-rights-preview-properties')).toBe('Nordgården, Sydgården');
    expect(text('#complianceRoleRightsPreview-5 .role-rights-preview-properties')).toBe('Ingen ejendom');
    expect(text('#complianceRoleRightsConfirm')).toBe('Slå til');
    expect(text('#complianceRoleRightsCancel')).toBe('Annullér');
  });

  it('says so when nobody gains anything', () => {
    render({mode: 'on', workers: []});
    expect(text('#complianceRoleRightsPreviewEmpty')).toBe('Ingen får noget nyt.');
  });

  it('the off confirmation names what ends; Slå fra closes with true, Annullér with nothing', () => {
    render({mode: 'off', workers: []});
    expect(text('#complianceRoleRightsDialogTitle')).toBe('Slå rolle-rettigheder fra?');
    expect(text('#complianceRoleRightsDialogLead')).toContain('ikke længere leder i appen');
    expect(text('#complianceRoleRightsConfirm')).toBe('Slå fra');

    (fixture.nativeElement.querySelector('#complianceRoleRightsCancel') as HTMLButtonElement).click();
    expect(dialogRef.close).toHaveBeenLastCalledWith();
    (fixture.nativeElement.querySelector('#complianceRoleRightsConfirm') as HTMLButtonElement).click();
    expect(dialogRef.close).toHaveBeenLastCalledWith(true);
  });
});
