import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {MatDialog} from '@angular/material/dialog';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Subject, of} from 'rxjs';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {LogbookListItemModel} from '../../models/compliance-logbooks.models';
import {ComplianceLogbooksService} from '../../services/compliance-logbooks.service';
import {ComplianceLogbookPlacementsDialogComponent} from '../logbook-placements-dialog/logbook-placements-dialog.component';
import {ComplianceLogbookRailComponent} from './logbook-rail.component';

const LOGBOOKS: LogbookListItemModel[] = [
  {templateId: 7, name: 'Skadedyr', propertyCount: 2, entryCount: 5},
  {templateId: 8, name: 'Døde dyr', propertyCount: 0, entryCount: 0},
];

/** Roadmap L3: Program's "Logbøger" block. */
describe('ComplianceLogbookRailComponent', () => {
  let fixture: ComponentFixture<ComplianceLogbookRailComponent>;
  let getLogbooks: ReturnType<typeof vi.fn>;
  let dialogOpen: ReturnType<typeof vi.fn>;
  let closed: Subject<boolean | undefined>;

  function render(logbooks: LogbookListItemModel[]): void {
    getLogbooks = vi.fn(() => of({success: true, message: '', model: structuredClone(logbooks)}));
    closed = new Subject();
    dialogOpen = vi.fn(() => ({afterClosed: () => closed}));
    TestBed.configureTestingModule({
      imports: [ComplianceLogbookRailComponent, TranslateModule.forRoot()],
      providers: [
        {provide: ComplianceLogbooksService, useValue: {getLogbooks}},
        {provide: MatDialog, useValue: {open: dialogOpen}},
      ],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceLogbookRailComponent);
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  const q = <T extends HTMLElement>(selector: string): T | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string): string => q(selector)!.textContent!.replace(/\s+/g, ' ').trim();

  it('lists the logbooks with the number of properties they are on', () => {
    render(LOGBOOKS);

    expect(getLogbooks).toHaveBeenCalledTimes(1);
    expect(text('#complianceLogbookRail .archive-rail__head')).toBe('Logbøger');
    expect(text('#complianceLogbook-7')).toBe('Skadedyr på 2 ejendomme');
    expect(text('#complianceLogbook-8')).toBe('Døde dyr på 0 ejendomme');
    expect(q('#complianceNoLogbooks')).toBeNull();
  });

  it('says how to make one when there is none', () => {
    render([]);

    expect(text('#complianceNoLogbooks')).toBe('Ingen logbøger endnu. Opret en i Tjeklister.');
  });

  it('opens the placements dialog and reads the list again only when it was saved', () => {
    render(LOGBOOKS);

    q<HTMLButtonElement>('#complianceLogbook-7')!.click();
    expect(dialogOpen).toHaveBeenCalledWith(ComplianceLogbookPlacementsDialogComponent,
      expect.objectContaining({data: {templateId: 7, name: 'Skadedyr'}}));

    closed.next(undefined);
    expect(getLogbooks).toHaveBeenCalledTimes(1);
    closed.next(true);
    expect(getLogbooks).toHaveBeenCalledTimes(2);
  });
});
