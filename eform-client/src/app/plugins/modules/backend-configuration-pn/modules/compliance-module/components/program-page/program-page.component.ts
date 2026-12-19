import {Component, Injector, OnInit, inject} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {MatCard} from '@angular/material/card';
import {MatDialog} from '@angular/material/dialog';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe} from '@ngx-translate/core';
import {ControlSetListItemModel, ControlSetModel} from '../../models/compliance-control-sets.models';
import {ComplianceControlSetsService} from '../../services/compliance-control-sets.service';
import {complianceErrorText} from '../../services/compliance-errors';
import {ComplianceModuleTabsComponent} from '../module-tabs/module-tabs.component';
import {ComplianceRolloutDialogComponent, RolloutDialogData} from '../rollout-dialog/rollout-dialog.component';
import {ComplianceSetEditorComponent} from '../set-editor/set-editor.component';

/**
 * "Program": the sets ("Sæt", a lock on Microting's) beside the selected set's templates, "+ Nyt sæt", and
 * "Udrul til ejendomme", which opens the rollout dialog for the set.
 */
@Component({
  selector: 'app-compliance-program-page',
  imports: [FormsModule, MatCard, MatIcon, TranslatePipe, ComplianceModuleTabsComponent, ComplianceSetEditorComponent],
  templateUrl: './program-page.component.html',
})
export class ComplianceProgramPageComponent implements OnInit {
  private service = inject(ComplianceControlSetsService);
  private dialog = inject(MatDialog);
  private injector = inject(Injector);

  sets: ControlSetListItemModel[] = [];
  selectedSetId: number | null = null;
  creating = false;
  newName = '';
  error: string | null = null;

  get selected(): ControlSetListItemModel | undefined {
    return this.sets.find(s => s.id === this.selectedSetId);
  }

  ngOnInit(): void {
    this.loadSets();
  }

  /** Reads the list again and keeps the selection (or selects the given set, else the first). */
  loadSets(select: number | null = this.selectedSetId): void {
    this.service.getSets().subscribe(result => {
      if (!result?.success) {
        return;
      }
      this.sets = result.model ?? [];
      this.selectedSetId = this.sets.some(s => s.id === select) ? select : this.sets[0]?.id ?? null;
    });
  }

  select(id: number): void {
    this.selectedSetId = id;
  }

  startCreate(): void {
    this.creating = true;
    this.newName = '';
    this.error = null;
  }

  cancelCreate(): void {
    this.creating = false;
    this.newName = '';
  }

  submitCreate(): void {
    const name = this.newName.trim();
    if (!name) {
      return;
    }
    this.service.createSet({name, description: null}).subscribe({
      next: result => {
        if (result?.success) {
          this.cancelCreate();
          this.loadSets(result.model);
        } else {
          this.showError(result);
        }
      },
      error: e => this.showError(e),
    });
  }

  openRollout(set: ControlSetModel): void {
    const data: RolloutDialogData = {setId: set.id, setName: set.name};
    // The page's injector: the rollout service is provided by the module's routes, which a dialog does not see.
    this.dialog.open(ComplianceRolloutDialogComponent, {data, injector: this.injector, width: '960px', maxWidth: '95vw'})
      .afterClosed().subscribe(() => this.loadSets());
  }

  private showError(error: unknown): void {
    this.error = complianceErrorText(error);
  }
}
