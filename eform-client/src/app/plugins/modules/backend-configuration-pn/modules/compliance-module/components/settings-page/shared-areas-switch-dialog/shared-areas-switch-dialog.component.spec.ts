import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MAT_DIALOG_DATA, MatDialogRef} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {da} from '../../../../../i18n/da';
import {detectChanges} from '../../../../../testing/detect-changes';
import {
  ComplianceSharedAreasSwitchDialogComponent,
  SharedAreasSwitchDialogData,
} from './shared-areas-switch-dialog.component';

describe('ComplianceSharedAreasSwitchDialogComponent', () => {
  let fixture: ComponentFixture<ComplianceSharedAreasSwitchDialogComponent>;
  let dialogRef: {close: ReturnType<typeof vi.fn>};

  const text = (selector: string): string | null =>
    fixture.nativeElement.querySelector(selector)?.textContent?.replace(/\s+/g, ' ').trim() ?? null;

  beforeEach(() => {
    dialogRef = {close: vi.fn()};
  });

  afterEach(() => fixture?.destroy());

  function render(data: SharedAreasSwitchDialogData): void {
    TestBed.configureTestingModule({
      imports: [ComplianceSharedAreasSwitchDialogComponent, TranslateModule.forRoot()],
      providers: [{provide: MatDialogRef, useValue: dialogRef}, {provide: MAT_DIALOG_DATA, useValue: data}],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceSharedAreasSwitchDialogComponent);
    detectChanges(fixture);
  }

  it('on: lists per property what is linked and created, "Annullér" / "Slå til"', () => {
    render({enabled: true, properties: [
      {propertyId: 11, propertyName: 'Stensgård', linked: 3, created: 2},
      {propertyId: 12, propertyName: 'Bakkegård', linked: 0, created: 1},
    ]});

    expect(text('#sharedAreasSwitchDialogTitle')).toBe('Slå fælles områder til?');
    const rows = Array.from(fixture.nativeElement.querySelectorAll('#sharedAreasSwitchPreview li')) as HTMLElement[];
    expect(rows.map(r => r.textContent!.replace(/\s+/g, ' ').trim())).toEqual([
      'Stensgård: 3 områder knyttes til eksisterende, 2 oprettes',
      'Bakkegård: 0 områder knyttes til eksisterende, 1 oprettes',
    ]);
    expect(rows[0].getAttribute('data-property-id')).toBe('11');
    expect(text('#sharedAreasSwitchCancel')).toBe('Annullér');
    expect(text('#sharedAreasSwitchConfirm')).toBe('Slå til');

    (fixture.nativeElement.querySelector('#sharedAreasSwitchConfirm') as HTMLButtonElement).click();
    expect(dialogRef.close).toHaveBeenCalledWith(true);
  });

  it('on with nothing to link: says so', () => {
    render({enabled: true, properties: []});

    expect(fixture.nativeElement.querySelector('#sharedAreasSwitchPreview')).toBeNull();
    expect(text('#sharedAreasSwitchPreviewEmpty')).toBe('Der er ingen områder at knytte.');
  });

  it('off: "Områder og opgaver bliver, som de er.", "Annullér" closes with false', () => {
    render({enabled: false, properties: []});

    expect(text('#sharedAreasSwitchDialogTitle')).toBe('Slå fælles områder fra?');
    expect(text('#sharedAreasSwitchOffHint')).toBe('Områder og opgaver bliver, som de er.');
    expect(text('#sharedAreasSwitchConfirm')).toBe('Slå fra');

    (fixture.nativeElement.querySelector('#sharedAreasSwitchCancel') as HTMLButtonElement).click();
    expect(dialogRef.close).toHaveBeenCalledWith(false);
  });
});
