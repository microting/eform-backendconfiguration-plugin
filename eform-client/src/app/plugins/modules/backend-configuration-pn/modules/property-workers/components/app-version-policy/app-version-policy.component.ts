import {Component, OnInit, inject} from '@angular/core';
import {NgIf} from '@angular/common';
import {FormsModule} from '@angular/forms';
import {TranslateService, TranslatePipe} from '@ngx-translate/core';
import {ToastrService} from 'ngx-toastr';
import {MatCard} from '@angular/material/card';
import {MatFormField, MatLabel, MatHint} from '@angular/material/form-field';
import {MatInput} from '@angular/material/input';
import {BackendConfigurationPnAppVersionPolicyService} from '../../../../services';

/**
 * Minimum Compliance app version for this customer, one value per platform (empty = no minimum).
 * Shown to the tenant's first user only: the API says so with `canEdit`, and refuses the PUT for
 * everyone else. Invalid input comes back as success=false with a message, shown inline.
 */
@Component({
  selector: 'app-app-version-policy',
  imports: [NgIf, FormsModule, TranslatePipe, MatCard, MatFormField, MatLabel, MatHint, MatInput],
  templateUrl: './app-version-policy.component.html',
})
export class AppVersionPolicyComponent implements OnInit {
  private service = inject(BackendConfigurationPnAppVersionPolicyService);
  private toastr = inject(ToastrService);
  private translate = inject(TranslateService);

  canEdit = false;
  android = '';
  ios = '';
  busy = false;
  errorMessage: string | null = null;

  ngOnInit(): void {
    this.service.get().subscribe({
      next: res => {
        if (res?.success && res.model) {
          this.android = res.model.minAppVersionAndroid ?? '';
          this.ios = res.model.minAppVersionIos ?? '';
          this.canEdit = res.model.canEdit;
        }
      },
      // On a failed read the card simply stays hidden (canEdit is false until the API says otherwise).
      error: () => {},
    });
  }

  save(): void {
    this.busy = true;
    this.errorMessage = null;
    this.service.update({minAppVersionAndroid: this.android, minAppVersionIos: this.ios}).subscribe({
      next: res => {
        this.busy = false;
        if (res?.success) {
          // Mirror the server's trim so the fields show what was stored.
          this.android = this.android.trim();
          this.ios = this.ios.trim();
          this.toastr.success(this.translate.instant('Saved'));
        } else {
          this.errorMessage = res?.message ?? null;
        }
      },
      error: () => {
        this.busy = false;
      },
    });
  }
}
