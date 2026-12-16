import {
  Component,
  EventEmitter,
  OnDestroy,
  OnInit, Output,
  ViewChild,
  inject
} from '@angular/core';
import {AutoUnsubscribe} from 'ngx-auto-unsubscribe';
import {ReplaySubject, Subscription} from 'rxjs';
import {CommonDictionaryModel, LanguagesModel} from 'src/app/common/models';
import {PropertyAssignmentWorkerModel, DeviceUserModel} from '../../../../models';
import {
  BackendConfigurationPnContactVerificationService,
  BackendConfigurationPnPropertiesService,
  ContactUserStatusModel,
} from '../../../../services';
import {WorkerContactVerificationComponent} from '../worker-contact-verification/worker-contact-verification.component';
import {contactKey, normalizeContactKey, sameEmail, samePhone} from '../worker-contact-verification/contact-message';
import {
  isLeaderLoginLocked,
  leaderToSend,
  showLeaderToggle,
  workerTagsToSend,
} from '../../leader.helper';
import {AuthStateService} from 'src/app/common/store';
import {MAT_DIALOG_DATA, MatDialog, MatDialogRef, MatDialogTitle, MatDialogContent, MatDialogActions} from '@angular/material/dialog';
import {MtxGridColumn, MtxGrid} from '@ng-matero/extensions/grid';
import {MtxSelect, MtxSelectLabelTemplate, MtxSelectOptionTemplate, MtxSelectHeaderTemplate} from '@ng-matero/extensions/select';
import {TranslateService, TranslatePipe} from '@ngx-translate/core';
import {debounceTime, filter, first, startWith, switchMap, take, tap} from 'rxjs/operators';
import {AppSettingsStateService} from 'src/app/modules/application-settings/components/store';
import {TimePlanningPnSettingsService, TimePlanningPnPayRuleSetsService} from 'src/app/plugins/modules/time-planning-pn/services';
import {AbstractControl, FormBuilder, FormControl, FormGroup, ValidationErrors, ValidatorFn, Validators, ReactiveFormsModule} from '@angular/forms';
import validator from 'validator';
import {AssignedSiteModel, GlobalAutoBreakSettingsModel, PayRuleSetSimpleModel} from 'src/app/plugins/modules/time-planning-pn/models';
import {PayRuleSetsViewModalComponent} from 'src/app/plugins/modules/time-planning-pn/modules/pay-rule-sets/components/pay-rule-sets-view-modal/pay-rule-sets-view-modal.component';
import {NgIf, NgFor, AsyncPipe} from '@angular/common';
import {Store} from '@ngrx/store';
import {selectAuthIsAdmin} from 'src/app/state/auth/auth.selector';
import {MatIcon} from '@angular/material/icon';
import {MatIconButton, MatButton} from '@angular/material/button';
import {MatFormField, MatLabel, MatError, MatHint, MatSuffix} from '@angular/material/form-field';
import {MatInput} from '@angular/material/input';
import {MatTooltip} from '@angular/material/tooltip';
import {MatDatepicker, MatDatepickerInput, MatDatepickerToggle} from '@angular/material/datepicker';
import {MatCheckbox} from '@angular/material/checkbox';
import {MatSlideToggle} from '@angular/material/slide-toggle';
import {MatRadioGroup, MatRadioButton} from '@angular/material/radio';
import {MatTabGroup, MatTab} from '@angular/material/tabs';
import {NgxMaterialTimepickerModule} from 'ngx-material-timepicker';

// Invisible formatting and control characters (U+200E left-to-right mark,
// zero-width spaces, byte-order marks, ...) that copy-paste brings along. In an
// e-mail they break the login, which uses the address as its user name.
const INVISIBLE_CHARACTERS = /[\p{Cf}\p{Cc}]/gu;

export function cleanWorkerEmail(email: string | null | undefined): string {
  return (email ?? '').replace(INVISIBLE_CHARACTERS, '').trim();
}

/** A worker needs an e-mail or a phone (or both): without an e-mail the phone is the login. */
export const emailOrPhoneRequired: ValidatorFn = (group: AbstractControl): ValidationErrors | null => {
  const email = (group.get('workerEmail')?.value ?? '').trim();
  const phone = (group.get('phoneNumber')?.value ?? '').trim();
  return email || phone ? null : {emailOrPhoneRequired: true};
};

@AutoUnsubscribe()
@Component({
    selector: 'app-property-worker-create-edit-modal',
    imports: [NgIf, NgFor, AsyncPipe, ReactiveFormsModule, TranslatePipe, MatIcon, MatIconButton, MatButton, MatFormField, MatLabel, MatError, MatHint, MatSuffix, MatInput, MtxSelect, MtxSelectLabelTemplate, MtxSelectOptionTemplate, MtxGrid, MatTooltip, MatDialogTitle, MatDialogContent, MatDialogActions, MatDatepicker, MatDatepickerInput, MatDatepickerToggle, MatCheckbox, MatSlideToggle, MatRadioGroup, MatRadioButton, MatTabGroup, MatTab, NgxMaterialTimepickerModule, MtxSelectHeaderTemplate, WorkerContactVerificationComponent],
    templateUrl: './property-worker-create-edit-modal.component.html',
    styleUrls: ['./property-worker-create-edit-modal.component.scss'],
})
export class PropertyWorkerCreateEditModalComponent implements OnInit, OnDestroy {
  private fb = inject(FormBuilder);
  public propertiesService = inject(BackendConfigurationPnPropertiesService);
  public authStateService = inject(AuthStateService);
  private store = inject(Store);
  // Manager settings are only changed by administrators (checked on the server too),
  // so the section is shown to administrators only. For anyone else the form keeps the
  // stored values it was loaded with.
  public selectAuthIsAdmin$ = this.store.select(selectAuthIsAdmin);
  private translateService = inject(TranslateService);
  public dialogRef = inject(MatDialogRef<PropertyWorkerCreateEditModalComponent>);
  private appSettingsStateService = inject(AppSettingsStateService);
  private timePlanningPnSettingsService = inject(TimePlanningPnSettingsService);
  private dialog = inject(MatDialog);
  private payRuleSetsService = inject(TimePlanningPnPayRuleSetsService);
  private contactVerificationService = inject(BackendConfigurationPnContactVerificationService);
  private model = inject<{
    deviceUser: DeviceUserModel,
    assignments: PropertyAssignmentWorkerModel[],
    availableProperties: CommonDictionaryModel[],
    availableTags: CommonDictionaryModel[],
    alreadyUsedEmails: string[];
  }>(MAT_DIALOG_DATA);

  availableProperties: CommonDictionaryModel[] = [];
  edit: boolean = false;
  selectedDeviceUser: DeviceUserModel = new DeviceUserModel();
  selectedAssignedSite: AssignedSiteModel = new AssignedSiteModel();
  selectedDeviceUserCopy: DeviceUserModel = new DeviceUserModel();
  assignments: PropertyAssignmentWorkerModel[] = [];
  assignmentsCopy: PropertyAssignmentWorkerModel[] = [];
  taskManagementEnabled: boolean = false;
  timeRegistrationEnabled: boolean = false;
  // True while a create request (and the property assignment after it) runs, so a
  // second click on Create cannot send the same worker twice.
  saving: boolean = false;
  availableTags: CommonDictionaryModel[] = [];
  // ng-select's own search result while a search is typed (selected tags are
  // hidden from it), so "Select all" adds exactly what the list shows.
  managingTagSearch: {term: string; items: CommonDictionaryModel[]} | null = null;
  @ViewChild('managingTagSelect') managingTagSelect?: MtxSelect;
  alreadyUsedEmails: string[] = [];
  /** The row as the list sent it; the form overwrites selectedDeviceUser on save. */
  private storedRow: Partial<DeviceUserModel> = {};
  /** Outside `form`: the resigned rule re-enables every form control. Shown to admins, always enabled. */
  leaderControl = new FormControl<boolean>(false, {nonNullable: true});

  /** Non-admins editing a Leder: the e-mail (the login) is read-only (spec H2). */
  get leaderLoginLocked(): boolean {
    return isLeaderLoginLocked(this.storedRow);
  }

  /** Medarbejdergrupper is shown to admins and Leders only (D-L12). */
  get canEditWorkerTags(): boolean {
    return this.storedRow.canEditWorkerTags === true;
  }

  /** Admins only, on every worker. */
  get showLeaderToggle(): boolean {
    return showLeaderToggle(this.storedRow);
  }

  get showGenerateEmailButton(): boolean {
    return this.shouldShowGenerateEmailButton() && !this.leaderLoginLocked;
  }
  availablePayRuleSets: PayRuleSetSimpleModel[] = [];

  /**
   * Phone / e-mail confirmation (edit, admins, a worker with a my.microting.com account).
   * `savedEmail` is the e-mail the dialog opened with, not an unsaved edit. `contactKey` names the worker
   * to the host: the saved e-mail, or for a phone-only worker the saved number.
   */
  savedEmail = '';
  contactKey = '';
  /** Null: no confirmation block (create, non-admin, Local mode, no central account, no answer). */
  contactStatus: ContactUserStatusModel | null = null;
  /** The worker has a login but no my.microting.com link: a hint in place of the buttons. */
  contactNotLinked = false;
  /**
   * The portal holds an open code for the value in the field ("Send igen" and the code field at once). Only
   * when the field's value is the portal's: a code for another number or address is no use here.
   */
  smsPending = false;
  emailPending = false;
  /** The field values that are confirmed; editing a field away from its value clears the mark. */
  private confirmedPhone: string | null = null;
  private confirmedEmail: string | null = null;

  get phoneConfirmed(): boolean {
    return this.confirmedPhone !== null && this.fieldValue('phoneNumber') === this.confirmedPhone;
  }

  get emailConfirmed(): boolean {
    return this.confirmedEmail !== null && sameEmail(this.fieldValue('workerEmail'), this.confirmedEmail);
  }

  /** The portal confirms only the account's own address, which is the saved one. */
  get emailNeedsSave(): boolean {
    return !sameEmail(this.fieldValue('workerEmail'), this.savedEmail);
  }

  fieldValue(name: 'phoneNumber' | 'workerEmail'): string {
    return (this.form?.get(name)?.value ?? '').trim();
  }

  onPhoneConfirmed(target: string): void {
    this.confirmedPhone = target;
  }

  onEmailConfirmed(target: string): void {
    this.confirmedEmail = target;
  }

  private loadContactStatus(): void {
    if (!this.edit || !this.contactKey) {
      return;
    }
    this.selectAuthIsAdmin$.pipe(
      take(1),
      filter(isAdmin => !!isAdmin),
      switchMap(() => this.contactVerificationService.getStatus([this.contactKey])),
    ).subscribe({
      next: rows => {
        const key = normalizeContactKey(this.contactKey);
        const row = rows.find(r => normalizeContactKey(r.key) === key);
        if (row?.notLinked) {
          this.contactNotLinked = true;
          return;
        }
        if (!row?.available) {
          return;
        }
        const phone = this.fieldValue('phoneNumber');
        this.confirmedPhone = row.phoneConfirmed && samePhone(phone, row.phone) ? phone : null;
        // A phone-only worker has no e-mail to confirm.
        const emailIsPortals = !!this.savedEmail && sameEmail(this.savedEmail, row.email);
        this.confirmedEmail = row.emailConfirmed && this.savedEmail ? this.savedEmail : null;
        this.smsPending = row.smsPending && samePhone(phone, row.phone);
        this.emailPending = row.emailPending && emailIsPortals;
        this.contactStatus = row;
      },
      // No answer: no confirmation block; the rest of the dialog works as before.
      error: () => this.contactStatus = null,
    });
  }
  @Output() userUpdated: EventEmitter<void> = new EventEmitter<void>();
  tableHeaders: MtxGridColumn[] = [
    {
      header: this.translateService.stream('ID'),
      field: 'id',
    },
    {
      header: this.translateService.stream('Property name'),
      field: 'name',
      class: 'propertyName',
    },
    {
      header: this.translateService.stream('Select'),
      field: 'select',
    },
  ];

  deviceUserCreate$: Subscription;
  deviceUserUpdate$: Subscription;
  deviceUserAssign$: Subscription;
  getLanguagesSub$: Subscription;
  appLanguages: LanguagesModel = new LanguagesModel();
  activeLanguages: Array<any> = [];
  form: FormGroup;
  // True only once (a) languages finished loading and (b) the form's
  // valueChanges cascades have settled (status is VALID or INVALID, not
  // PENDING, for at least 200ms). Exposed in the template as
  // `[attr.data-form-ready]` so e2e tests wait on a deterministic signal
  // instead of polling `#saveCreateBtn.disabled`.
  formReady: boolean = false;
  // ReplaySubject(1) so a late-subscribing watcher still receives the load
  // signal even if `getLanguages()` ever gets wrapped in a synchronous cache.
  private languagesLoaded$ = new ReplaySubject<void>(1);
  private formReadyWatcher$: Subscription;
  private globalAutoBreakSettings: GlobalAutoBreakSettingsModel;

  private updateDisabledFieldsBasedOnResigned() {
    const isResigned = this.form.get('resigned')?.value;
    Object.keys(this.form.controls).forEach(key => {
      if (key !== 'resigned' && key !== 'resignedAtDate') {
        if (isResigned) {
          this.form.get(key)?.disable({emitEvent: false});
        } else {
          this.form.get(key)?.enable({emitEvent: false});
        }
      }
    });
  }

  get languages() {
    return this.appLanguages.languages.filter((x) => x.isActive);
  }

  // Add this method to your component
  updateFormControlDisabledStates() {
    // userFirstName and userLastName
    // if (this.selectedDeviceUser.isBackendUser) {
    //   this.form.get('userFirstName')?.disable();
    //   this.form.get('userLastName')?.disable();
    // } else {
    //   this.form.get('userFirstName')?.enable();
    //   this.form.get('userLastName')?.enable();
    // }

    // languageCode
    const shouldDisableLanguage =
      this.selectedDeviceUser.resigned ||
      this.timeRegistrationEnabled ||
      this.taskManagementEnabled ||
      this.getAssignmentCount() > 0;
    if (shouldDisableLanguage) {
      this.form.get('languageCode')?.disable();
    } else {
      this.form.get('languageCode')?.enable();
    }

    // taskManagementEnabled (mat-slide-toggle)
    if (this.selectedDeviceUser.hasWorkOrdersAssigned) {
      this.form.get('taskManagementEnabled')?.disable();
      this.form.get('resigned').disable();
    } else {
      if (this.selectedDeviceUser.resigned) {
        this.form.get('taskManagementEnabled')?.disable();
      } else {
        this.form.get('taskManagementEnabled')?.enable();
      }
    }
  }

  ngOnInit() {
    this.assignments = [...this.model.assignments];
    this.availableProperties = [...this.model.availableProperties];
    this.selectedDeviceUser = {...this.model.deviceUser ?? new DeviceUserModel()};
    this.selectedDeviceUserCopy = {...this.model.deviceUser};
    // Known synchronously from the injected dialog data, so every mode-dependent
    // rule below (and the title/save button in the template) can rely on it.
    this.edit = !!this.selectedDeviceUser.id;
    this.assignmentsCopy = [...this.model.assignments];
    this.taskManagementEnabled = this.selectedDeviceUserCopy.taskManagementEnabled;
    this.timeRegistrationEnabled = this.selectedDeviceUserCopy.timeRegistrationEnabled;
    this.availableTags = [...this.model.availableTags];
    this.alreadyUsedEmails = [...this.model.alreadyUsedEmails];
    this.storedRow = {...this.selectedDeviceUser, tags: [...(this.selectedDeviceUser.tags ?? [])]};
    this.leaderControl.setValue(this.storedRow.isLeader === true, {emitEvent: false});
    this.savedEmail = cleanWorkerEmail(this.selectedDeviceUser.workerEmail);
    this.contactKey = contactKey(this.savedEmail, this.selectedDeviceUser.phoneNumber);

    this.form = this.fb.group({
      userFirstName: [this.selectedDeviceUser.userFirstName || '', Validators.required],
      userLastName: [this.selectedDeviceUser.userLastName || '', Validators.required],
      // Not required on its own: emailOrPhoneRequired below wants an e-mail or a phone.
      workerEmail: [cleanWorkerEmail(this.selectedDeviceUser.workerEmail), [
        (control) => !control.value || validator.isEmail(control.value) ? null : {invalidEmail: true}
      ]],
      phoneNumber: [this.selectedDeviceUser.phoneNumber || '', [
        (control) => {
          const value = control.value;
          if (!value) {
            return null;
          }
          return validator.isMobilePhone(value) ? null : {invalidPhoneNumber: true};
        }
      ]],
      pinCode: [this.selectedDeviceUser.pinCode || ''],
      employeeNo: [this.selectedDeviceUser.employeeNo || ''],
      languageCode: [this.selectedDeviceUser.languageCode || ''],
      tags: [this.selectedDeviceUser.tags || []],
      timeRegistrationEnabled: [this.selectedDeviceUser.timeRegistrationEnabled || false],
      enableMobileAccess: [this.selectedDeviceUser.enableMobileAccess || false],
      taskManagementEnabled: [this.selectedDeviceUser.taskManagementEnabled || false],
      webAccessEnabled: [this.selectedDeviceUser.webAccessEnabled || false],
      archiveEnabled: [this.selectedDeviceUser.archiveEnabled || false],
      resigned: [this.selectedDeviceUser.resigned || false],
      resignedAtDate: [
        this.selectedDeviceUser.resigned ? new Date(this.selectedDeviceUser.resignedAtDate) : new Date(),
        this.selectedDeviceUser.resigned ? Validators.required : null
      ],
      // Time registration fields for each day of the week
      startMonday: [this.selectedDeviceUser.startMonday || null],
      endMonday: [this.selectedDeviceUser.endMonday || null],
      breakMonday: [this.selectedDeviceUser.breakMonday || null],
      startTuesday: [this.selectedDeviceUser.startTuesday || null],
      endTuesday: [this.selectedDeviceUser.endTuesday || null],
      breakTuesday: [this.selectedDeviceUser.breakTuesday || null],
      startWednesday: [this.selectedDeviceUser.startWednesday || null],
      endWednesday: [this.selectedDeviceUser.endWednesday || null],
      breakWednesday: [this.selectedDeviceUser.breakWednesday || null],
      startThursday: [this.selectedDeviceUser.startThursday || null],
      endThursday: [this.selectedDeviceUser.endThursday || null],
      breakThursday: [this.selectedDeviceUser.breakThursday || null],
      startFriday: [this.selectedDeviceUser.startFriday || null],
      endFriday: [this.selectedDeviceUser.endFriday || null],
      breakFriday: [this.selectedDeviceUser.breakFriday || null],
      startSaturday: [this.selectedDeviceUser.startSaturday || null],
      endSaturday: [this.selectedDeviceUser.endSaturday || null],
      breakSaturday: [this.selectedDeviceUser.breakSaturday || null],
      startSunday: [this.selectedDeviceUser.startSunday || null],
      endSunday: [this.selectedDeviceUser.endSunday || null],
      breakSunday: [this.selectedDeviceUser.breakSunday || null],
      // Time registration specific settings



      useGoogleSheetAsDefault: true,
      useOnlyPlanHours: false,
      autoBreakCalculationActive: false,
      allowPersonalTimeRegistration: false,
      allowEditOfRegistrations: false,
      usePunchClock: false,
      usePunchClockWithAllowRegisteringInHistory: false,
      overMidnight: false,
      allowAcceptOfPlannedHours: false,
      daysBackInTimeAllowedEditingEnabled: false,
      daysBackInTimeAllowedEditing: 2,
      thirdShiftActive: false,
      fourthShiftActive: false,
      fifthShiftActive: false,
      isManager: false,
      managingTagIds: [],
      payRuleSetId: [null as number | null],
    }, {validators: emailOrPhoneRequired});

    // Build autoBreakSettings form group
    const days = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday'];
    const autoBreakGroup = days.reduce((acc, day) => {
      acc[day] = this.fb.group({
        breakMinutesDivider: new FormControl(null),
        breakMinutesPrDivider: new FormControl(null),
        breakMinutesUpperLimit: new FormControl(null),
      });
      return acc;
    }, {} as { [key: string]: FormGroup });
    this.form.addControl('autoBreakSettings', this.fb.group(autoBreakGroup));

    // Kick off the languages fetch early so the dropdown is populated by the
    // time the user (or an automated test) interacts with it. Safe to call
    // here — the form is fully constructed, so even a synchronously-replayed
    // cached store value inside the tap callback can call `form.patchValue`.
    this.getEnabledLanguages();
    this.loadPayRuleSets();

    // Fetch global auto break calculation settings
    this.timePlanningPnSettingsService.getGlobalAutoBreakCalculationSettings().subscribe(result => {
      if (result && result.success) {
        this.globalAutoBreakSettings = result.model;
      }
    });

    this.timeRegistrationEnabled ? this.timePlanningPnSettingsService.getAssignedSite(this.selectedDeviceUser.id).pipe(
      tap((response) => {
        if (response && response.success && response.model) {
          this.selectedAssignedSite = response.model;
            this.form.patchValue({
              useGoogleSheetAsDefault: this.selectedAssignedSite.useGoogleSheetAsDefault || false,
              useOnlyPlanHours: this.selectedAssignedSite.useOnlyPlanHours || false,
              autoBreakCalculationActive: this.selectedAssignedSite.autoBreakCalculationActive || false,
              allowPersonalTimeRegistration: this.selectedAssignedSite.allowPersonalTimeRegistration || false,
              allowEditOfRegistrations: this.selectedAssignedSite.allowEditOfRegistrations || false,
              usePunchClock: this.selectedAssignedSite.usePunchClock || false,
              usePunchClockWithAllowRegisteringInHistory: this.selectedAssignedSite.usePunchClockWithAllowRegisteringInHistory || false,
              overMidnight: this.selectedAssignedSite.overMidnight || false,
              allowAcceptOfPlannedHours: this.selectedAssignedSite.allowAcceptOfPlannedHours || false,
              daysBackInTimeAllowedEditingEnabled: this.selectedAssignedSite.daysBackInTimeAllowedEditingEnabled || false,
              daysBackInTimeAllowedEditing: this.selectedAssignedSite.daysBackInTimeAllowedEditing || 2,
              thirdShiftActive: this.selectedAssignedSite.thirdShiftActive || false,
              fourthShiftActive: this.selectedAssignedSite.fourthShiftActive || false,
              fifthShiftActive: this.selectedAssignedSite.fifthShiftActive || false,
              isManager: this.selectedAssignedSite.isManager || false,
              managingTagIds: this.selectedAssignedSite.managingTagIds || [],
              payRuleSetId: this.selectedAssignedSite.payRuleSetId ?? null,
            });

            // Patch auto break settings from assigned site
            const autoBreakFg = this.form.get('autoBreakSettings') as FormGroup;
            const days = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday'];
            days.forEach(day => {
              const dayGroup = autoBreakFg.get(day) as FormGroup;
              if (dayGroup) {
                dayGroup.patchValue({
                  breakMinutesDivider: this.getConvertedValue(this.selectedAssignedSite[`${day}BreakMinutesDivider`]) ?? null,
                  breakMinutesPrDivider: this.getConvertedValue(this.selectedAssignedSite[`${day}BreakMinutesPrDivider`]) ?? null,
                  breakMinutesUpperLimit: this.getConvertedValue(this.selectedAssignedSite[`${day}BreakMinutesUpperLimit`]) ?? null,
                });
              }
            });

            // Normalize mutually-exclusive flag combinations that legacy data
            // might contain (e.g. both usePunchClock and allowAcceptOfPlannedHours
            // set to true). Derives the current radio values and writes them back
            // so the stored flags match the displayed selection exactly.
            // `emitEvent: false` so we don't trigger additional valueChanges
            // emissions — the patchValue above already fired one.
            this.onEntryMethodChange(this.entryMethod, { emitEvent: false });
            this.onEditingPolicyChange(this.editingPolicy, { emitEvent: false });
        }
      })
    ).subscribe() : null;

    if (this.selectedDeviceUser.resigned) {
      Object.keys(this.form.controls).forEach(key => {
        if (key !== 'resigned' && key !== 'resignedAtDate') {
          this.form.get(key)?.disable();
        }
      });
    }

    this.form.valueChanges.subscribe(formValue => {
      Object.assign(this.selectedDeviceUser, formValue);
    });

    // Strip invisible characters as soon as they are typed or pasted, so the field
    // shows, validates and saves exactly the visible address.
    const workerEmailControl = this.form.get('workerEmail');
    workerEmailControl?.valueChanges.subscribe(email => {
      const cleaned = cleanWorkerEmail(email);
      if (cleaned !== (email ?? '')) {
        workerEmailControl.setValue(cleaned);
      }
    });

    this.form.get('enableMobileAccess')?.valueChanges.pipe(debounceTime(50)).subscribe(enabled => {
      const emailControl = this.form.get('workerEmail');
      const currentEmail = emailControl?.value || '';

      if (enabled && currentEmail.includes('invalid')) {
        emailControl?.patchValue('');
        emailControl?.markAsTouched();
      }

      this.updateEmailValidation();
    });

    this.form.get('webAccessEnabled')?.valueChanges.pipe(debounceTime(50)).subscribe(enabled => {
      const emailControl = this.form.get('workerEmail');
      const currentEmail = emailControl?.value || '';

      if (enabled && currentEmail.includes('invalid')) {
        emailControl?.patchValue('');
        emailControl?.markAsTouched();
      }
      this.updateEmailValidation();
    });

    this.form.get('archiveEnabled')?.valueChanges.pipe(debounceTime(50)).subscribe(enabled => {
      const emailControl = this.form.get('workerEmail');
      const currentEmail = emailControl?.value || '';

      if (enabled && currentEmail.includes('invalid')) {
        emailControl?.patchValue('');
        emailControl?.markAsTouched();
      }
      this.updateEmailValidation();
    });

    this.updateEmailValidation();

    this.updateDisabledFieldsBasedOnResigned();

    this.form.get('resigned')?.valueChanges.subscribe(() => {
      this.updateDisabledFieldsBasedOnResigned();
    });

    this.updateFormControlDisabledStates();

    this.loadContactStatus();

    // Flip formReady only after languages load AND the form's status has
    // settled at a non-PENDING value for 200ms — meaning every init-time
    // valueChanges cascade (email validator re-runs, disable-state
    // updates) has finished firing.
    this.formReadyWatcher$ = this.languagesLoaded$
      .pipe(
        switchMap(() => this.form.statusChanges.pipe(
          startWith(this.form.status),
          debounceTime(200),
          filter(status => status !== 'PENDING'),
          first(),
        )),
      )
      .subscribe(() => {
        this.formReady = true;
      });
  }

  // Managing tags the open list shows: not yet chosen, and matching the search.
  get selectableManagingTags(): CommonDictionaryModel[] {
    const selected = new Set<number>(this.form.get('managingTagIds')?.value ?? []);
    const shown = this.managingTagSearch?.term ? this.managingTagSearch.items : this.availableTags;
    return shown.filter(tag => !selected.has(tag.id));
  }

  selectAllManagingTags() {
    const control = this.form.get('managingTagIds');
    control.setValue([...(control.value ?? []), ...this.selectableManagingTags.map(tag => tag.id)]);
    control.markAsDirty();
    // Closing clears ng-select's search text, which setValue leaves behind.
    this.managingTagSelect?.close();
  }

  /** isLeader only when an admin changed it (null = unchanged, always for non-admins); worker groups per D-L12. */
  private applyLeaderAndTags(formTags: number[] | undefined): void {
    this.selectedDeviceUser.isLeader = this.showLeaderToggle
      ? leaderToSend(this.storedRow.isLeader ?? null, this.leaderControl.value)
      : null;
    this.selectedDeviceUser.tags = workerTagsToSend(this.storedRow, formTags);
  }

  hide(result: boolean | number = false) {
    this.selectedDeviceUser = new DeviceUserModel();
    this.assignments = [];
    this.dialogRef.close(result);
  }

  addToArray(e: any, propertyId: number) {
    const assignmentObject = new PropertyAssignmentWorkerModel();
    if (e.checked) {
      assignmentObject.isChecked = true;
      assignmentObject.propertyId = propertyId;
      this.assignments = [...this.assignments, assignmentObject];
    } else {
      this.assignments = this.assignments.filter(
        (x) => x.propertyId !== propertyId
      );
    }
  }

  getAssignmentIsCheckedByPropertyId(propertyId: number): boolean {
    const assignment = this.assignments.find(
      (x) => x.propertyId === propertyId
    );
    return assignment ? assignment.isChecked : false;
  }

  getAssignmentIsLockedByPropertyId(propertyId: number): boolean {
    if (this.selectedDeviceUser.resigned) {
      return true;
    }
    const assignment = this.assignments.find(
      (x) => x.propertyId === propertyId
    );
    if (assignment) {
      if (assignment.isLocked) {
        this.form.get('resigned').disable();
      }
    }
    return assignment ? assignment.isLocked : false;
  }

  updateSingle() {
    if (this.form.invalid) {
      return;
    }
    // A deep copy: the auto-break block below converts the day values in place, and after a refused save the
    // dialog stays open, so the next save must start again from the form's own "HH:mm" values.
    const formValue = structuredClone(this.form.value);
    Object.assign(this.selectedDeviceUser, formValue);
    Object.assign(this.selectedAssignedSite, formValue);
    this.applyLeaderAndTags(formValue.tags);

    // Map auto break settings from nested form group to flat model properties
    if (formValue.autoBreakSettings) {

      formValue.autoBreakSettings.monday.breakMinutesDivider =
        this.convertStringToMinutes(formValue.autoBreakSettings.monday.breakMinutesDivider as string);
      formValue.autoBreakSettings.monday.breakMinutesPrDivider =
        this.convertStringToMinutes(formValue.autoBreakSettings.monday.breakMinutesPrDivider as string);
      formValue.autoBreakSettings.monday.breakMinutesUpperLimit =
        this.convertStringToMinutes(formValue.autoBreakSettings.monday.breakMinutesUpperLimit as string);
      formValue.autoBreakSettings.tuesday.breakMinutesDivider =
        this.convertStringToMinutes(formValue.autoBreakSettings.tuesday.breakMinutesDivider as string);
      formValue.autoBreakSettings.tuesday.breakMinutesPrDivider =
        this.convertStringToMinutes(formValue.autoBreakSettings.tuesday.breakMinutesPrDivider as string);
      formValue.autoBreakSettings.tuesday.breakMinutesUpperLimit =
        this.convertStringToMinutes(formValue.autoBreakSettings.tuesday.breakMinutesUpperLimit as string);
      formValue.autoBreakSettings.wednesday.breakMinutesDivider =
        this.convertStringToMinutes(formValue.autoBreakSettings.wednesday.breakMinutesDivider as string);
      formValue.autoBreakSettings.wednesday.breakMinutesPrDivider =
        this.convertStringToMinutes(formValue.autoBreakSettings.wednesday.breakMinutesPrDivider as string);
      formValue.autoBreakSettings.wednesday.breakMinutesUpperLimit =
        this.convertStringToMinutes(formValue.autoBreakSettings.wednesday.breakMinutesUpperLimit as string);
      formValue.autoBreakSettings.thursday.breakMinutesDivider =
        this.convertStringToMinutes(formValue.autoBreakSettings.thursday.breakMinutesDivider as string);
      formValue.autoBreakSettings.thursday.breakMinutesPrDivider =
        this.convertStringToMinutes(formValue.autoBreakSettings.thursday.breakMinutesPrDivider as string);
      formValue.autoBreakSettings.thursday.breakMinutesUpperLimit =
        this.convertStringToMinutes(formValue.autoBreakSettings.thursday.breakMinutesUpperLimit as string);
      formValue.autoBreakSettings.friday.breakMinutesDivider =
        this.convertStringToMinutes(formValue.autoBreakSettings.friday.breakMinutesDivider as string);
      formValue.autoBreakSettings.friday.breakMinutesPrDivider =
        this.convertStringToMinutes(formValue.autoBreakSettings.friday.breakMinutesPrDivider as string);
      formValue.autoBreakSettings.friday.breakMinutesUpperLimit =
        this.convertStringToMinutes(formValue.autoBreakSettings.friday.breakMinutesUpperLimit as string);
      formValue.autoBreakSettings.saturday.breakMinutesDivider =
        this.convertStringToMinutes(formValue.autoBreakSettings.saturday.breakMinutesDivider as string);
      formValue.autoBreakSettings.saturday.breakMinutesPrDivider =
        this.convertStringToMinutes(formValue.autoBreakSettings.saturday.breakMinutesPrDivider as string);
      formValue.autoBreakSettings.saturday.breakMinutesUpperLimit =
        this.convertStringToMinutes(formValue.autoBreakSettings.saturday.breakMinutesUpperLimit as string);
      formValue.autoBreakSettings.sunday.breakMinutesDivider =
        this.convertStringToMinutes(formValue.autoBreakSettings.sunday.breakMinutesDivider as string);
      formValue.autoBreakSettings.sunday.breakMinutesPrDivider =
        this.convertStringToMinutes(formValue.autoBreakSettings.sunday.breakMinutesPrDivider as string);
      formValue.autoBreakSettings.sunday.breakMinutesUpperLimit =
        this.convertStringToMinutes(formValue.autoBreakSettings.sunday.breakMinutesUpperLimit as string);
      const days = ['monday', 'tuesday', 'wednesday', 'thursday', 'friday', 'saturday', 'sunday'];
      days.forEach(day => {
        const daySettings = formValue.autoBreakSettings[day];
        if (daySettings) {
          this.selectedAssignedSite[`${day}BreakMinutesDivider`] = this.timeToMinutes(daySettings.breakMinutesDivider) ?? 0;
          this.selectedAssignedSite[`${day}BreakMinutesPrDivider`] = this.timeToMinutes(daySettings.breakMinutesPrDivider) ?? 0;
          this.selectedAssignedSite[`${day}BreakMinutesUpperLimit`] = this.timeToMinutes(daySettings.breakMinutesUpperLimit) ?? 0;
        }
      });
    }
    this.selectedDeviceUser.siteUid = this.selectedDeviceUser.id;
    this.deviceUserCreate$ = this.propertiesService
      .updateSingleDeviceUser(this.selectedDeviceUser)
      .subscribe((operation) => {
        if (!operation?.success) {
          // A refusal (Leder rules, worker groups) is toasted by ApiBaseService with the API's localized message;
          // keep the dialog and the user's edits so they can see what was refused and correct it.
          return;
        }
        if (!this.assignments) {
          this.hide(this.selectedDeviceUser.normalId || true);
          return;
        }
        if (this.timeRegistrationEnabled) {
          this.timePlanningPnSettingsService.updateAssignedSite(this.selectedAssignedSite).subscribe(result => {
            if (result && result.success) {
              this.assignWorkerToPropertiesUpdate();
            }
          });
        } else {
          this.assignWorkerToPropertiesUpdate();
        }
      });
  }

  convertStringToMinutes(time: string): number {
    if (!time) {
      return 0;
    }
    const [hours, minutes] = time.split(':').map(Number);
    const result = hours * 60 + minutes;
    if (isNaN(result)) {
      return 0;
    }
    return result;
  }

  createDeviceUser() {
    if (this.form.invalid || this.saving) {
      return;
    }
    this.saving = true;
    const formValue = this.form.value;
    Object.assign(this.selectedDeviceUser, formValue);
    this.applyLeaderAndTags(formValue.tags);
    this.deviceUserCreate$ = this.propertiesService
      .createSingleDeviceUser(this.selectedDeviceUser)
      .subscribe({
        next: (operation) => {
          if (operation && operation.success) {
            if (this.assignments && this.assignments.length > 0) {
              this.assignWorkerToProperties(operation.model);
            } else {
              this.hide(true);
            }
          } else {
            this.saving = false;
          }
        },
        error: () => {
          this.saving = false;
        },
      });
  }

  assignWorkerToProperties(siteId: number) {
    this.deviceUserAssign$ = this.propertiesService
      .assignPropertiesToWorker({
        siteId,
        assignments: this.assignments,
        // eslint-disable-next-line max-len
        timeRegistrationEnabled: this.form.value.timeRegistrationEnabled === undefined ? this.selectedDeviceUser.timeRegistrationEnabled : this.form.value.timeRegistrationEnabled,
        // eslint-disable-next-line max-len
        taskManagementEnabled: this.form.value.taskManagementEnabled === undefined ? this.selectedDeviceUser.taskManagementEnabled : this.form.value.taskManagementEnabled,
      })
      .subscribe({
        // The worker exists by now, so a second Create would only duplicate it: close and refresh
        // the list whatever the outcome. A failed assignment is toasted and is fixed by editing the worker.
        next: () => {
          this.hide(true);
        },
        error: () => {
          this.hide(true);
        },
      });
  }

  assignWorkerToPropertiesUpdate() {
    this.deviceUserAssign$ = this.propertiesService
      .updateAssignPropertiesToWorker({
        siteId: this.selectedDeviceUser.normalId,
        assignments: this.assignments,
        // eslint-disable-next-line max-len
        timeRegistrationEnabled: this.form.value.timeRegistrationEnabled === undefined ? this.selectedDeviceUser.timeRegistrationEnabled : this.form.value.timeRegistrationEnabled,
        // eslint-disable-next-line max-len
        taskManagementEnabled: this.form.value.taskManagementEnabled === undefined ? this.selectedDeviceUser.taskManagementEnabled : this.form.value.taskManagementEnabled,
      })
      .subscribe((operation) => {
        if (operation && operation.success) {
          this.hide(this.selectedDeviceUser.normalId);
        }
      });
  }

  getAssignmentByPropertyId(propertyId: number): PropertyAssignmentWorkerModel {
    return (
      this.assignments.find((x) => x.propertyId === propertyId) ?? {
        propertyId: propertyId,
        isChecked: false,
        isLocked: false,
      }
    );
  }

  getAssignmentCount(): number {
    return this.assignmentsCopy.filter((x) => x.isChecked).length;
  }

  ngOnDestroy(): void {
  }

  getEnabledLanguages() {
    this.getLanguagesSub$ = this.appSettingsStateService.getLanguages()
      .pipe(tap(data => {
        if (data && data.success && data.model) {
          this.appLanguages = data.model;
          this.activeLanguages = this.appLanguages.languages.filter((x) => x.isActive);
          if (!this.edit) {
            this.form.patchValue({languageCode: this.languages[0].languageCode});
            if (this.authStateService.checkClaim('task_management_enable')) {
              this.form.patchValue({taskManagementEnabled: false});
            }
          }
        }
        // Signal languages phase done regardless of API success — the
        // formReadyWatcher below gates the final formReady flag on the
        // form's statusChanges reaching steady state, so a broken backend
        // still surfaces as a clear field-level assertion rather than a
        // 30s readiness timeout.
        this.languagesLoaded$.next();
        this.languagesLoaded$.complete();
      }))
      .subscribe();
  }

  loadPayRuleSets(): void {
    // GET api/time-planning-pn/pay-rule-sets is readable by any authenticated
    // user, so non-admins can pick a pay rule set for an assigned site too.
    this.payRuleSetsService.getPayRuleSets({offset: 0, pageSize: 1000}).subscribe({
      next: (result) => {
        if (result && result.success) {
          this.availablePayRuleSets = result.model?.payRuleSets || [];
        }
      },
      error: () => {
        this.availablePayRuleSets = [];
      }
    });
  }

  openPayRuleSetView(): void {
    const payRuleSetId = this.form.get('payRuleSetId')?.value;
    if (!payRuleSetId) {
      return;
    }
    this.dialog.open(PayRuleSetsViewModalComponent, {
      data: { payRuleSetId },
      minWidth: 800,
      maxWidth: 1000,
    });
  }

  generateRandomEmail(): void {
    const firstName = this.form.get('userFirstName')?.value?.toLowerCase().trim() || 'user';
    const lastName = this.form.get('userLastName')?.value?.toLowerCase().trim() || 'name';
    let email: string;
    let randomNumber: number;

    do {
      randomNumber = Math.floor(Math.random() * (100000 - 1000 + 1)) + 1000;
      email = `${firstName}_${lastName}_${randomNumber}_invalid@microting.com`;
    } while (this.alreadyUsedEmails.includes(email));

    this.form.patchValue({
      workerEmail: email
    });
  }

  shouldShowGenerateEmailButton(): boolean {
    const enableMobileAccess = !this.form?.get('enableMobileAccess')?.value;
    const webAccessEnabled = !this.form?.get('webAccessEnabled')?.value;
    const archiveEnabled = !this.form?.get('archiveEnabled')?.value;
    return enableMobileAccess && webAccessEnabled && archiveEnabled;
  }

  private updateEmailValidation(): void {
    const emailControl = this.form.get('workerEmail');
    const enableMobileAccess = this.form.get('enableMobileAccess')?.value;
    const webAccessEnabled = this.form.get('webAccessEnabled')?.value;
    const archiveEnabled = this.form.get('archiveEnabled')?.value;

    // No Validators.required: an empty e-mail with a phone is a phone-only worker (emailOrPhoneRequired).
    const accessOn = enableMobileAccess || webAccessEnabled || archiveEnabled;
    emailControl?.setValidators([...(accessOn ? [Validators.email] : []), this.validEmailValidator()]);

    emailControl?.updateValueAndValidity();
  }

  private validEmailValidator(): ValidatorFn {
    return (control: AbstractControl): ValidationErrors | null => {
      const email = control.value;
      const enableMobileAccess = this.form?.get('enableMobileAccess')?.value;
      const webAccessEnabled = this.form.get('webAccessEnabled')?.value;
      const archiveEnabled = this.form.get('archiveEnabled')?.value;

      if ((enableMobileAccess || webAccessEnabled || archiveEnabled) && email && email.includes('invalid')) {
        return {invalidEmail: true};
      }
      return null;
    };
  }

  // Helper methods for time registration - convert minutes from midnight to HH:mm format
  minutesToTime(minutes: number | null): string {
    if (minutes === null || minutes === undefined) {
      return '';
    }
    const hours = Math.floor(minutes / 60);
    const mins = minutes % 60;
    return `${hours.toString().padStart(2, '0')}:${mins.toString().padStart(2, '0')}`;
  }

  // Convert HH:mm format to minutes from midnight
  timeToMinutes(time: any): number | null {
    if (!time) {
      return null;
    }
    if (!isNaN(Number(time))) {
      return Number(time);
    }

    const [hours, minutes] = time.split(':').map(Number);
    return hours * 60 + minutes;
  }

  getConvertedValue(minutes: number, compareMinutes?: number): string {
    if (minutes === null || minutes === undefined) {
      return '';
    }
    const hours = Math.floor(minutes / 60);
    const mins = minutes % 60;
    let result = `${this.padZero(hours)}:${this.padZero(mins)}`;
    if (result === '00:00' && (compareMinutes === 0 || compareMinutes === undefined || compareMinutes === null)) {
      result = '';
    }
    return result;
  }

  padZero(num: number): string {
    return num < 10 ? `0${num}` : `${num}`;
  }

  setAutoBreakValue(day: string, control: string, value: string) {
    const fg = this.form.get('autoBreakSettings') as FormGroup;
    fg.get(day)?.get(control)?.setValue(value, {emitEvent: true});
  }

  getAutoBreakSettingsFormGroup(): FormGroup {
    return this.form.get('autoBreakSettings') as FormGroup;
  }

  /**
   * Axis 1 — how working time is captured on mobile.
   * Maps the two underlying flags (usePunchClock, allowAcceptOfPlannedHours)
   * onto a single 3-value radio control. These flags are mutually exclusive
   * in the UI by construction. The getter is pure (form read only) — do not
   * add side effects; it is called every change-detection cycle via template
   * bindings.
   */
  get entryMethod(): 'manual' | 'punchClock' | 'acceptPlanned' {
    if (this.form.get('usePunchClock')?.value) {
      return 'punchClock';
    }
    if (this.form.get('allowAcceptOfPlannedHours')?.value) {
      return 'acceptPlanned';
    }
    return 'manual';
  }

  /**
   * Apply a new entry-method selection. Uses `patchValue` so all affected
   * form controls emit a single `valueChanges` event (instead of one per
   * setValue), which keeps the `Object.assign(this.selectedDeviceUser,
   * formValue)` subscription from firing multiple times during legacy-flag
   * normalisation. Pass `{emitEvent: false}` from the normalisation path so
   * the initial patch from `getAssignedSite` does not trigger a spurious
   * overwrite of `this.selectedDeviceUser` with stale form state.
   *
   * Note: switching to `acceptPlanned` intentionally leaves
   * `allowEditOfRegistrations` / `daysBackInTimeAllowedEditingEnabled`
   * untouched — axis ② is hidden in that mode and the backend
   * `UpdateWorkingHour` guard makes any residual stored values moot.
   */
  onEntryMethodChange(
    value: 'manual' | 'punchClock' | 'acceptPlanned',
    opts: { emitEvent?: boolean } = {},
  ): void {
    const punch = value === 'punchClock';
    const accept = value === 'acceptPlanned';
    const patch: Record<string, unknown> = {
      usePunchClock: punch,
      allowAcceptOfPlannedHours: accept,
    };
    // The "allow entry of forgotten days" sub-option only makes sense under punch clock
    if (!punch) {
      patch.usePunchClockWithAllowRegisteringInHistory = false;
      patch.overMidnight = false;
    }
    this.form.patchValue(patch, { emitEvent: opts.emitEvent !== false });
  }

  /**
   * Axis 2 — editing policy for past registrations.
   * Maps two boolean flags (allowEditOfRegistrations, daysBackInTimeAllowedEditingEnabled)
   * onto a single 3-value radio control:
   *   locked          → both false
   *   untilPayroll    → allowEditOfRegistrations=true, daysBack=false
   *   twoDaysRolling  → both true
   */
  get editingPolicy(): 'locked' | 'untilPayroll' | 'twoDaysRolling' {
    if (this.form.get('daysBackInTimeAllowedEditingEnabled')?.value) {
      return 'twoDaysRolling';
    }
    if (this.form.get('allowEditOfRegistrations')?.value) {
      return 'untilPayroll';
    }
    return 'locked';
  }

  onEditingPolicyChange(
    value: 'locked' | 'untilPayroll' | 'twoDaysRolling',
    opts: { emitEvent?: boolean } = {},
  ): void {
    this.form.patchValue(
      {
        allowEditOfRegistrations: value !== 'locked',
        daysBackInTimeAllowedEditingEnabled: value === 'twoDaysRolling',
      },
      { emitEvent: opts.emitEvent !== false },
    );
  }

  copyBreakSettings(day: string) {
    if (!this.globalAutoBreakSettings) {
      return;
    }

    const fg = this.form.get('autoBreakSettings') as FormGroup;
    const dayGroup = fg.get(day) as FormGroup;

    dayGroup.patchValue({
      breakMinutesDivider: this.getConvertedValue(this.globalAutoBreakSettings[`${day}BreakMinutesDivider`]),
      breakMinutesPrDivider: this.getConvertedValue(this.globalAutoBreakSettings[`${day}BreakMinutesPrDivider`]),
      breakMinutesUpperLimit: this.getConvertedValue(this.globalAutoBreakSettings[`${day}BreakMinutesUpperLimit`]),
    });
  }
}
