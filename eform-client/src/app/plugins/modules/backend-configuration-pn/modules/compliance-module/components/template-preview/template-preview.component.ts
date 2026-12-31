import {Component, Input} from '@angular/core';
import {MatIcon} from '@angular/material/icon';
import {TranslatePipe} from '@ngx-translate/core';
import {CompliancePreviewFieldModel} from '../../models/compliance-templates.models';

/**
 * "Sådan ser den ud i appen": the saved form drawn as a phone with the app's card per field type (flutter-eform
 * form_fields_block). Shows what the server sends, so unsaved edits appear after "Gem". Cards and texts reuse the
 * workspace classes; only the phone frame is styled here, as no host style draws one (its status bar and title bar
 * are in the host's compliance styles).
 */
@Component({
  selector: 'app-compliance-template-preview',
  imports: [MatIcon, TranslatePipe],
  templateUrl: './template-preview.component.html',
  styles: [`
    .compliance-preview-phone {
      width: 340px;
      max-width: 100%;
      min-height: 480px;
      padding: var(--spacing-lg, 12px);
      border: 8px solid var(--md-on-surface-variant);
      border-radius: 28px;
      background: var(--md-surface);
    }
  `],
})
export class CompliancePreviewComponent {
  @Input() fields: CompliancePreviewFieldModel[] = [];
  /** The checklist's name, shown in the phone's title bar under its status bar. */
  @Input() title = '';

  label(field: CompliancePreviewFieldModel): string {
    return field.displayLabel || field.label;
  }
}
