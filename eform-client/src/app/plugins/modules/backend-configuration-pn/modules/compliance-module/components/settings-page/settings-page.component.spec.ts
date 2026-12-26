import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {Router} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {NEVER, Observable, Subject, of, throwError} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {SharedAreasSwitchModel} from '../../models/compliance-shared-areas-switch.models';
import {ComplianceSharedAreasSwitchService} from '../../services/compliance-shared-areas-switch.service';
import {ComplianceSettingsPageComponent, formatRunDate} from './settings-page.component';
import {ComplianceSharedAreasSwitchDialogComponent} from './shared-areas-switch-dialog/shared-areas-switch-dialog.component';

const RUN = {
  id: 4, startedAt: '2026-12-20T13:04:00', finishedAt: '2026-12-20T13:05:00', startedByUserId: 1,
  linked: 3, created: 2, failed: 0, errorText: null,
};
const ok = <T>(model: T) => of({success: true, message: '', model});

describe('ComplianceSettingsPageComponent', () => {
  let fixture: ComponentFixture<ComplianceSettingsPageComponent>;
  let service: Record<'get' | 'set' | 'preview' | 'runs', ReturnType<typeof vi.fn>>;
  let dialog: {open: ReturnType<typeof vi.fn>};
  let closed: Subject<boolean | undefined>;

  const el = (): HTMLElement => fixture.nativeElement;
  const text = (selector: string): string | null =>
    el().querySelector(selector)?.textContent?.replace(/\s+/g, ' ').trim() ?? null;
  const toggle = (): HTMLButtonElement => el().querySelector('#sharedAreasSwitchToggle button[role="switch"]')!;

  beforeEach(() => {
    service = {
      get: vi.fn(() => ok<SharedAreasSwitchModel>({enabled: false, lastRun: null})),
      set: vi.fn((enabled: boolean) => ok<SharedAreasSwitchModel>({enabled, lastRun: enabled ? RUN : null})),
      preview: vi.fn(() => ok({properties: [{propertyId: 11, propertyName: 'Stensgård', linked: 3, created: 2}]})),
      runs: vi.fn(() => ok([])),
    };
    closed = new Subject();
    dialog = {open: vi.fn(() => ({afterClosed: () => closed}))};
    TestBed.configureTestingModule({
      imports: [ComplianceSettingsPageComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceSharedAreasSwitchService, useValue: service},
        {provide: MatDialog, useValue: dialog},
        {provide: Router, useValue: {navigate: vi.fn()}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
  });

  afterEach(() => fixture?.destroy());

  function render(): void {
    fixture = TestBed.createComponent(ComplianceSettingsPageComponent);
    detectChanges(fixture);
  }

  function click(): void {
    toggle().click();
    detectChanges(fixture);
  }

  function answer(confirmed: boolean | undefined): void {
    closed.next(confirmed);
    closed.complete();
    detectChanges(fixture);
  }

  it('shows the switch off, with its label and help text, under "Områder"', () => {
    render();

    expect(service.get).toHaveBeenCalledTimes(1);
    expect(text('#sharedAreasSettingsTitle')).toBe('Fælles områder');
    expect(text('#sharedAreasSwitchToggle')).toBe('Brug fælles områder i Adhoc og flydelag');
    expect(text('#sharedAreasSwitchHelp')).toBe(
      'Adhoc-områder og gyllebeholdere bliver til ejendommens fælles områder. Eksisterende opgaver beholder deres ' +
      'område og navn.');
    expect(toggle().getAttribute('aria-checked')).toBe('false');
    expect(el().querySelector('#complianceModuleTab-areas')!.classList.contains('tab--active')).toBe(true);
    expect(el().querySelector('#sharedAreasSwitchLastRun')).toBeNull();
    expect(el().querySelector('#sharedAreasSwitchError')).toBeNull();
  });

  it('turning on reads the preview, asks, and on "Slå til" PUTs enabled and shows the run', () => {
    render();
    click();

    expect(service.preview).toHaveBeenCalledTimes(1);
    expect(dialog.open).toHaveBeenCalledWith(ComplianceSharedAreasSwitchDialogComponent, expect.objectContaining({
      data: {enabled: true, properties: [{propertyId: 11, propertyName: 'Stensgård', linked: 3, created: 2}]},
    }));
    // Not on until the server says so.
    expect(toggle().getAttribute('aria-checked')).toBe('false');
    expect(service.set).not.toHaveBeenCalled();

    answer(true);

    expect(service.set).toHaveBeenCalledWith(true);
    expect(toggle().getAttribute('aria-checked')).toBe('true');
    expect(text('#sharedAreasSwitchLastRun')).toBe(`Senest slået til ${formatRunDate(RUN.finishedAt)}: 3 knyttet, 2 oprettet`);
  });

  it('"Annullér" puts the toggle back and writes nothing', () => {
    render();
    click();
    answer(false);

    expect(service.set).not.toHaveBeenCalled();
    expect(toggle().getAttribute('aria-checked')).toBe('false');
  });

  it('turning off asks without a preview, and "Slå fra" PUTs enabled false', () => {
    service.get.mockReturnValue(ok({enabled: true, lastRun: RUN}));
    render();
    expect(toggle().getAttribute('aria-checked')).toBe('true');

    click();
    expect(service.preview).not.toHaveBeenCalled();
    expect(dialog.open).toHaveBeenCalledWith(ComplianceSharedAreasSwitchDialogComponent,
      expect.objectContaining({data: {enabled: false, properties: []}}));
    expect(toggle().getAttribute('aria-checked')).toBe('true');

    answer(true);
    expect(service.set).toHaveBeenCalledWith(false);
    expect(toggle().getAttribute('aria-checked')).toBe('false');
  });

  it('shows the failed count of the last run when some failed', () => {
    service.get.mockReturnValue(ok({enabled: true, lastRun: {...RUN, failed: 1, errorText: 'Stensgård: nej'}}));
    render();

    expect(text('#sharedAreasSwitchLastRun')).toBe(
      `Senest slået til ${formatRunDate(RUN.finishedAt)}: 3 knyttet, 2 oprettet, 1 fejlede`);
    expect(el().querySelector('#sharedAreasSwitchLastRunFailed')!.getAttribute('title')).toBe('Stensgård: nej');
  });

  it('shows a refusal of the save as it comes, and keeps the toggle off', () => {
    service.set.mockReturnValue(of({success: false, message: 'Compliance-modulet er slået fra.'}));
    render();
    click();
    answer(true);

    expect(text('#sharedAreasSwitchError')).toBe('Compliance-modulet er slået fra.');
    expect(toggle().getAttribute('aria-checked')).toBe('false');
  });

  it('shows the generic texts when the read, the preview or the save fails without a reason', () => {
    service.get.mockReturnValue(throwError(() => ({status: 500, error: null})));
    render();
    expect(text('#sharedAreasSwitchError')).toBe('Indstillingen kunne ikke hentes.');
    fixture.destroy();

    service.get.mockReturnValue(ok({enabled: false, lastRun: null}));
    service.preview.mockReturnValue(of({success: false, message: ''}));
    render();
    click();
    expect(dialog.open).not.toHaveBeenCalled();
    expect(text('#sharedAreasSwitchError')).toBe('Indstillingen kunne ikke hentes.');
    fixture.destroy();

    // The host's interceptor completes a failed call without a value.
    service.preview.mockReturnValue(ok({properties: []}));
    service.set.mockReturnValue(new Observable(s => s.complete()));
    render();
    click();
    answer(true);
    expect(text('#sharedAreasSwitchError')).toBe('Indstillingen kunne ikke gemmes.');
  });

  it('disables the toggle and says it takes a while while turning on', () => {
    service.set.mockReturnValue(NEVER);
    render();
    click();
    answer(true);

    expect(toggle().disabled).toBe(true);
    expect(text('#sharedAreasSwitchRunning')).toBe('Slår til – det kan tage et stykke tid …');
  });

  it('formats a zoneless server time as UTC on the Copenhagen clock', () => {
    expect(formatRunDate('2026-12-20T13:05:00')).toBe('20-12-2026 14:05');
    expect(formatRunDate('2026-07-01T22:30:00Z')).toBe('02-07-2026 00:30');
  });
});
