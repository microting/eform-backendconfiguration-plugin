import {Provider} from '@angular/core';
import {DateAdapter, MAT_DATE_LOCALE} from '@angular/material/core';
import {da} from 'date-fns/locale';
import {BehaviorSubject} from 'rxjs';
import {EformDateFnsDateAdapter} from 'src/app/common/modules/eform-date-adapter/eform-mat-datefns-date-adapter';

/** What the host gives every page and a spec has to give the dialog: "Ansættelsesdato" is a datepicker (MM-3). */
export const WORKER_DIALOG_DATE_PROVIDERS: Provider[] = [
  {provide: DateAdapter, useClass: EformDateFnsDateAdapter},
  {provide: MAT_DATE_LOCALE, useValue: new BehaviorSubject(da)},
];
