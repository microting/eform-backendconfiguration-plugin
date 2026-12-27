import {Component, OnInit, inject} from '@angular/core';
import {MatDialog} from '@angular/material/dialog';
import {TranslatePipe} from '@ngx-translate/core';
import {LogbookListItemModel} from '../../models/compliance-logbooks.models';
import {ComplianceLogbooksService} from '../../services/compliance-logbooks.service';
import {openLogbookPlacementsDialog} from '../logbook-placements-dialog/logbook-placements-dialog.component';

export const LOGBOOK_PROPERTY_COUNT_KEY = 'Compliance logbook: on {{count}} properties';
export const LOGBOOK_ONE_PROPERTY_KEY = 'Compliance logbook: on 1 property';

/**
 * Program's "Logbøger" block below "Sæt": the live Logbook templates, each with the number of properties it is
 * placed on. A logbook opens its placements dialog. Created by program-page only while logbooks are on, so nothing
 * here is injected or fetched for a tenant without them.
 */
@Component({
  selector: 'app-compliance-logbook-rail',
  imports: [TranslatePipe],
  templateUrl: './logbook-rail.component.html',
})
export class ComplianceLogbookRailComponent implements OnInit {
  private service = inject(ComplianceLogbooksService);
  private dialog = inject(MatDialog);

  logbooks: LogbookListItemModel[] = [];
  loaded = false;

  ngOnInit(): void {
    this.load();
  }

  load(): void {
    this.service.getLogbooks().subscribe(result => {
      if (!result?.success) {
        return;
      }
      this.logbooks = result.model ?? [];
      this.loaded = true;
    });
  }

  /** "på 1 ejendom" / "på N ejendomme". */
  propertyCountKey(logbook: LogbookListItemModel): string {
    return logbook.propertyCount === 1 ? LOGBOOK_ONE_PROPERTY_KEY : LOGBOOK_PROPERTY_COUNT_KEY;
  }

  open(logbook: LogbookListItemModel): void {
    openLogbookPlacementsDialog(this.dialog, {templateId: logbook.templateId, name: logbook.name})
      .subscribe(() => this.load());
  }
}
