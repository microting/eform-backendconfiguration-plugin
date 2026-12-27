import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {RoleRightsPreviewWorker} from '../../models/compliance-role-rights.models';
import {ComplianceRoleRightsService} from '../../services/compliance-role-rights.service';
import {ComplianceRoleRightsDialogComponent} from './role-rights-dialog.component';
import {ComplianceRoleRightsToggleComponent} from './role-rights-toggle.component';

const WORKER: RoleRightsPreviewWorker = {
  siteId: 4, firstName: 'Mette', lastName: 'Lund', roleName: 'Afsnitsleder', properties: ['Nordgården'],
  gains: ['appLeader'],
};

describe('ComplianceRoleRightsToggleComponent (R17a)', () => {
  let fixture: ComponentFixture<ComplianceRoleRightsToggleComponent>;
  let service: {preview: ReturnType<typeof vi.fn>; set: ReturnType<typeof vi.fn>};
  let dialog: {open: ReturnType<typeof vi.fn>};
  let closeWith: unknown;

  beforeEach(() => {
    service = {
      preview: vi.fn(() => of({success: true, message: '', model: {enabled: false, workers: [WORKER]}})),
      set: vi.fn(() => of({success: true, message: ''})),
    };
    closeWith = undefined;
    dialog = {open: vi.fn(() => ({afterClosed: () => of(closeWith)}))};
    TestBed.configureTestingModule({
      imports: [ComplianceRoleRightsToggleComponent, TranslateModule.forRoot()],
      providers: [{provide: MatDialog, useValue: dialog}],
    });
    TestBed.overrideComponent(ComplianceRoleRightsToggleComponent, {
      set: {providers: [{provide: ComplianceRoleRightsService, useValue: service}]},
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  function render(enabled: boolean): void {
    fixture = TestBed.createComponent(ComplianceRoleRightsToggleComponent);
    fixture.componentRef.setInput('enabled', enabled);
    detectChanges(fixture);
  }

  const toggleButton = () => fixture.nativeElement.querySelector('#complianceRoleRightsToggle button') as HTMLButtonElement;

  it('shows "Rolle-rettigheder" off by default, with the app-only hint', () => {
    render(false);
    expect(fixture.nativeElement.querySelector('#complianceRoleRightsToggle').textContent).toContain('Rolle-rettigheder');
    expect(toggleButton().getAttribute('aria-checked')).toBe('false');
    expect(fixture.nativeElement.querySelector('#complianceRoleRightsHint').textContent)
      .toContain('En rolle fra Afsnitsleder og op gør medarbejderen til leder i appen.');
  });

  it('turning on opens the preview first; Annullér writes nothing and the toggle stays off', () => {
    render(false);
    toggleButton().click();
    detectChanges(fixture);

    expect(service.preview).toHaveBeenCalledTimes(1);
    expect(dialog.open).toHaveBeenCalledWith(ComplianceRoleRightsDialogComponent,
      expect.objectContaining({data: {mode: 'on', workers: [WORKER]}}));
    expect(service.set).not.toHaveBeenCalled();
    expect(toggleButton().getAttribute('aria-checked')).toBe('false');
  });

  it('"Slå til" writes the switch on and asks the page to read again', () => {
    closeWith = true;
    render(false);
    const changed = vi.fn();
    fixture.componentInstance.changed.subscribe(changed);
    toggleButton().click();
    detectChanges(fixture);

    expect(service.set).toHaveBeenCalledWith(true);
    expect(changed).toHaveBeenCalledTimes(1);
    expect(toggleButton().getAttribute('aria-checked')).toBe('true');
  });

  it('turning off asks for a plain confirmation without a preview, then writes off', () => {
    closeWith = true;
    render(true);
    toggleButton().click();
    detectChanges(fixture);

    expect(service.preview).not.toHaveBeenCalled();
    expect(dialog.open).toHaveBeenCalledWith(ComplianceRoleRightsDialogComponent,
      expect.objectContaining({data: {mode: 'off', workers: []}}));
    expect(service.set).toHaveBeenCalledWith(false);
  });

  it('a refused write shows the error and leaves the toggle as it was', () => {
    closeWith = true;
    service.set.mockReturnValue(of({success: false, message: ''}));
    render(false);
    toggleButton().click();
    detectChanges(fixture);

    expect(fixture.nativeElement.querySelector('#complianceRoleRightsError').textContent)
      .toContain('Rolle-rettigheder kunne ikke ændres');
    expect(toggleButton().getAttribute('aria-checked')).toBe('false');
  });
});
