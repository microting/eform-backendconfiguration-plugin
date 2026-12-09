import {CommonModule} from '@angular/common';
import {NgModule} from '@angular/core';
import {RouterModule} from '@angular/router';
import {TranslateModule} from '@ngx-translate/core';
import {FormsModule, ReactiveFormsModule} from '@angular/forms';
import {EformSharedModule} from 'src/app/common/modules/eform-shared/eform-shared.module';
import {MatButtonModule} from '@angular/material/button';
import {MatButtonToggleModule} from '@angular/material/button-toggle';
import {MatTooltipModule} from '@angular/material/tooltip';
import {MatIconModule} from '@angular/material/icon';
import {MatCardModule} from '@angular/material/card';
import {MatFormFieldModule} from '@angular/material/form-field';
import {MatInputModule} from '@angular/material/input';
import {MtxSelectModule} from '@ng-matero/extensions/select';
import {MtxGridModule} from '@ng-matero/extensions/grid';
import {MatDialogModule} from '@angular/material/dialog';
import {MatMenu, MatMenuItem, MatMenuTrigger} from '@angular/material/menu';
import {MatDatepickerModule} from '@angular/material/datepicker';
import {MatChip} from '@angular/material/chips';
import {MatCheckboxModule} from '@angular/material/checkbox';
import {AdhocRouting} from './adhoc.routing';
import {
  AdhocAreaAdminModalComponent,
  AdhocAreaCreateModalComponent,
  AdhocCompleteModalComponent,
  AdhocContainerComponent,
  AdhocCopyModalComponent,
  AdhocDeleteModalComponent,
  AdhocFiltersComponent,
  AdhocFolderDeleteModalComponent,
  AdhocPeriodFilterComponent,
  AdhocPhotoDeleteModalComponent,
  AdhocRuleEnableModalComponent,
  AdhocRulesComponent,
  AdhocTableComponent,
  AdhocTaskDrawerComponent,
  AdhocTaskPanelComponent,
} from './components';

/**
 * Adhoc dashboard module (M5/F4-F8) - import set copied from
 * task-management.module.ts. All of F4-F8's components are now declared;
 * the module is feature-complete for the dashboard's UI.
 */
@NgModule({
  imports: [
    CommonModule,
    TranslateModule,
    RouterModule,
    AdhocRouting,
    EformSharedModule,
    FormsModule,
    ReactiveFormsModule,
    MatButtonModule,
    // Tag-logic and execution-rule switchers (#1331).
    MatButtonToggleModule,
    MatTooltipModule,
    MatIconModule,
    MatCardModule,
    MatFormFieldModule,
    MatInputModule,
    MtxSelectModule,
    MtxGridModule,
    MatDialogModule,
    MatMenu,
    MatMenuItem,
    MatMenuTrigger,
    MatDatepickerModule,
    MatChip,
    MatCheckboxModule,
    AdhocContainerComponent,
    AdhocTableComponent,
    AdhocFiltersComponent,
    AdhocTaskDrawerComponent,
    AdhocDeleteModalComponent,
    AdhocPhotoDeleteModalComponent,
    AdhocCopyModalComponent,
    AdhocCompleteModalComponent,
    AdhocAreaCreateModalComponent,
    AdhocAreaAdminModalComponent,
    AdhocFolderDeleteModalComponent,
    AdhocRulesComponent,
    AdhocRuleEnableModalComponent,
    AdhocPeriodFilterComponent,
    AdhocTaskPanelComponent,
  ],
  providers: [],
})
export class AdhocModule {
}
