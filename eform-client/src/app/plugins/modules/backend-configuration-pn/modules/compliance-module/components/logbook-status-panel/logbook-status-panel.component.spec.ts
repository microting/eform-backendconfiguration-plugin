import {afterEach, describe, expect, it, vi} from 'vitest';
import {Pipe, PipeTransform} from '@angular/core';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog, MatDialogRef} from '@angular/material/dialog';
import {provideRouter} from '@angular/router';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {of} from 'rxjs';
import {AuthImagePipe} from 'src/app/common/pipes';
import {CalendarImageLightboxComponent} from '../../../calendar/modals/calendar-image-lightbox/calendar-image-lightbox.component';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {LogbookStatusEntryModel, LogbookStatusRowModel} from '../../models/compliance-logbooks.models';
import {ComplianceLogbookStatusService} from '../../services/compliance-logbook-status.service';
import {ComplianceLogbookStatusPanelComponent, logbookEntryTime} from './logbook-status-panel.component';

const PACKS: LogbookStatusRowModel[] = [
  {templateId: 7, name: 'Skadedyr', propertyCount: 2, entryCount: 3, deviationCount: 1, openFollowUps: 1},
];

const ENTRIES: LogbookStatusEntryModel[] = [
  {
    entryId: 41, submittedAt: '2026-12-20T14:05:00', propertyId: 11, propertyName: 'Nordgården', workerInitials: 'JH',
    followUpTaskIds: [501], openFollowUpTaskIds: [501], status: 'followUpOpen', comment: 'Fælde 3 flyttet',
    answers: [
      {fieldId: 1, label: 'Fælder', value: '9', deviation: true},
      {fieldId: 2, label: 'Spor', value: '✔', deviation: false},
    ],
  },
  {
    entryId: 40, submittedAt: '2026-12-18T08:30:00', propertyId: 12, propertyName: 'Sydgården', workerInitials: 'AB',
    followUpTaskIds: [], openFollowUpTaskIds: [], status: 'registered', comment: null, answers: [],
  },
];

/** Roadmap L5: Status's logbook packs. */
describe('ComplianceLogbookStatusPanelComponent', () => {
  let fixture: ComponentFixture<ComplianceLogbookStatusPanelComponent>;
  let service: {getLogbooks: ReturnType<typeof vi.fn>; getEntries: ReturnType<typeof vi.fn>};

  function render(packs: LogbookStatusRowModel[] = PACKS): void {
    service = {
      getLogbooks: vi.fn(() => of({success: true, message: '', model: structuredClone(packs)})),
      getEntries: vi.fn(() => of({success: true, message: '', model: structuredClone(ENTRIES)})),
    };
    TestBed.configureTestingModule({
      imports: [ComplianceLogbookStatusPanelComponent, TranslateModule.forRoot()],
      providers: [provideRouter([]), {provide: ComplianceLogbookStatusService, useValue: service}],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceLogbookStatusPanelComponent);
    fixture.componentRef.setInput('from', '2026-01-01');
    fixture.componentRef.setInput('to', '2026-12-20');
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const all = (selector: string): HTMLElement[] => Array.from(fixture.nativeElement.querySelectorAll(selector));
  const clean = (el: Element | null) => el?.textContent?.replace(/\s+/g, ' ').trim() ?? null;

  it('lists one pack per logbook with its key figures for the period', () => {
    render();

    expect(service.getLogbooks).toHaveBeenCalledWith('2026-01-01', '2026-12-20');
    expect(all('tr[data-logbook-id="7"][data-level="logbook"] td').map(clean))
      .toEqual(['Skadedyrmenu_book Logbog · udfyldes ved behov', '2', '2', '3 registreringer', '–', '–', '–', 'pending 1',
        'chevron_right']);
    expect(service.getEntries).not.toHaveBeenCalled();
  });

  it('opens a pack into one row per registration, and a row into its answers', () => {
    render();

    q<HTMLButtonElement>('#complianceLogbookStatusToggle-7')!.click();
    detectChanges(fixture);

    expect(service.getEntries).toHaveBeenCalledWith(7, '2026-01-01', '2026-12-20');
    const rows = all('#complianceLogbookStatusRows-7 tr.complianceLogbookEntry');
    expect(rows.map(r => Array.from(r.querySelectorAll('td')).map(clean))).toEqual([
      ['41', '20.12.2026 kl. 14:05', 'Nordgården', 'JH', '#501', 'Opfølgning åben'],
      ['40', '18.12.2026 kl. 08:30', 'Sydgården', 'AB', '–', 'Registreret'],
    ]);
    expect(q('#complianceLogbookEntryAdhoc-41-501')!.getAttribute('href')).toContain('task=501');

    q<HTMLButtonElement>('#complianceLogbookEntryToggle-41')!.click();
    detectChanges(fixture);
    expect(all('#complianceLogbookEntryAnswers-41 .complianceLogbookAnswer')
      .map(a => Array.from(a.children).map(clean))).toEqual([['Fælder', '9 (!)'], ['Spor', '✔']]);
    expect(clean(q('#complianceLogbookEntryAnswers-41'))).toContain('Fælde 3 flyttet');

    q<HTMLButtonElement>('#complianceLogbookStatusToggle-7')!.click();
    detectChanges(fixture);
    expect(q('#complianceLogbookStatusRows-7')).toBeNull();
  });

  it('a new period reads the packs again and closes the open one', () => {
    render();
    q<HTMLButtonElement>('#complianceLogbookStatusToggle-7')!.click();
    detectChanges(fixture);

    fixture.componentRef.setInput('to', '2026-12-31');
    detectChanges(fixture);

    expect(service.getLogbooks).toHaveBeenLastCalledWith('2026-01-01', '2026-12-31');
    expect(q('#complianceLogbookStatusRows-7')).toBeNull();
  });

  it('says how to make a logbook when there is none', () => {
    render([]);

    expect(clean(q('#complianceLogbookStatusEmpty'))).toBe('Ingen logbøger endnu. Opret en i Tjeklister.');
  });

  it('reads the entry time as the wall clock, text or the interceptor\'s Date', () => {
    expect(logbookEntryTime('2026-12-20T14:05:00')).toBe('20.12.2026 kl. 14:05');
    expect(logbookEntryTime(new Date(Date.UTC(2026, 11, 20, 14, 5)))).toBe('20.12.2026 kl. 14:05');
    expect(logbookEntryTime(null)).toBe('');
  });
});

/** LB-G5: an entry's free photos show as thumbnails under its comment and open the shared image lightbox. */
describe('ComplianceLogbookStatusPanelComponent free photos', () => {
  @Pipe({name: 'authImage'})
  class FakeAuthImagePipe implements PipeTransform {
    transform(url: string) {
      return of(url);
    }
  }

  const WITH_PHOTOS: LogbookStatusEntryModel[] = [{
    entryId: 41, submittedAt: '2026-12-20T14:05:00', propertyId: 11, propertyName: 'Nordgården', workerInitials: 'JH',
    followUpTaskIds: [], openFollowUpTaskIds: [], status: 'registered', comment: 'Se billedet', answers: [],
    photos: [
      {uploadedDataId: 9, fileName: '9_700_abc.png', thumbnailFileName: '9_300_abc.png'},
      {uploadedDataId: 10, fileName: null, thumbnailFileName: null},
      {uploadedDataId: 11, fileName: '11_700_def.jpg', thumbnailFileName: '11_300_def.jpg'},
    ],
  }, {
    entryId: 40, submittedAt: '2026-12-18T08:30:00', propertyId: 12, propertyName: 'Sydgården', workerInitials: 'AB',
    followUpTaskIds: [], openFollowUpTaskIds: [], status: 'registered', comment: null, answers: [], photos: [],
  }];

  let fixture: ComponentFixture<ComplianceLogbookStatusPanelComponent>;
  let dialog: MatDialog;

  function render(): void {
    TestBed.configureTestingModule({
      imports: [ComplianceLogbookStatusPanelComponent, TranslateModule.forRoot()],
      providers: [provideRouter([]), {
        provide: ComplianceLogbookStatusService, useValue: {
          getLogbooks: vi.fn(() => of({success: true, message: '', model: structuredClone(PACKS)})),
          getEntries: vi.fn(() => of({success: true, message: '', model: structuredClone(WITH_PHOTOS)})),
        },
      }],
    });
    TestBed.overrideComponent(ComplianceLogbookStatusPanelComponent,
      {remove: {imports: [AuthImagePipe]}, add: {imports: [FakeAuthImagePipe]}});
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    dialog = TestBed.inject(MatDialog);
    vi.spyOn(dialog, 'open').mockReturnValue({} as MatDialogRef<unknown>);
    fixture = TestBed.createComponent(ComplianceLogbookStatusPanelComponent);
    fixture.componentRef.setInput('from', '2026-01-01');
    fixture.componentRef.setInput('to', '2026-12-20');
    detectChanges(fixture);
    for (const id of ['#complianceLogbookStatusToggle-7', '#complianceLogbookEntryToggle-41',
      '#complianceLogbookEntryToggle-40']) {
      (fixture.nativeElement.querySelector(id) as HTMLButtonElement).click();
      detectChanges(fixture);
    }
  }

  afterEach(() => fixture?.destroy());

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);

  it('shows the thumbnails of the stored photos, and nothing for an entry without', () => {
    render();

    const photos = q('#complianceLogbookEntryPhotos-41')!;
    expect(photos.textContent).toContain('Billeder');
    expect(Array.from(photos.querySelectorAll('img')).map(img => img.getAttribute('src'))).toEqual([
      '/api/template-files/get-image/9_300_abc.png', '/api/template-files/get-image/11_300_def.jpg',
    ]);
    expect(q('#complianceLogbookEntryPhoto-41-1')!.getAttribute('aria-label')).toBe('Billede 2');
    expect(q('#complianceLogbookEntryPhotos-40')).toBeNull();
  });

  it('opens the lightbox on the clicked photo', () => {
    render();

    q<HTMLButtonElement>('#complianceLogbookEntryPhoto-41-1')!.click();

    expect(dialog.open).toHaveBeenCalledTimes(1);
    const [component, config] = vi.mocked(dialog.open).mock.calls[0];
    expect(component).toBe(CalendarImageLightboxComponent);
    expect(config?.data).toEqual({
      images: ['9_700_abc.png', '11_700_def.jpg'],
      thumbnails: ['9_300_abc.png', '11_300_def.jpg'],
      startIndex: 1,
    });
  });
});
