import {Component, EventEmitter, Input, OnChanges, Output, SimpleChanges} from '@angular/core';
import {FormsModule} from '@angular/forms';
import {NgFor, NgIf} from '@angular/common';
import {TranslatePipe} from '@ngx-translate/core';
import {MatIcon} from '@angular/material/icon';
import {MatIconButton} from '@angular/material/button';
import {AdhocCommentModel} from '../../../../models';
import {commentHeader} from '../adhoc-task-panel/adhoc-task-panel.util';

/**
 * Kommentarer in the side panel (C10): each comment under its '[navn; dd.MM.yyyy; kl: HH:mm]' header, and the input
 * (Enter sends, Shift+Enter a newline). The typed text is public so the panel's Udsend can post it with the dispatch.
 */
@Component({
  selector: 'app-adhoc-panel-comments',
  imports: [NgFor, NgIf, FormsModule, TranslatePipe, MatIcon, MatIconButton],
  templateUrl: './adhoc-panel-comments.component.html',
})
export class AdhocPanelCommentsComponent implements OnChanges {
  @Input() comments: AdhocCommentModel[] = [];
  @Input() timeZone?: string;
  @Input() canComment = true;
  @Input() sending = false;
  @Output() send = new EventEmitter<string>();

  /** The comment being typed. */
  text = '';

  ngOnChanges(changes: SimpleChanges): void {
    const change = changes['comments'];
    // The parent swaps in the task the server answered: more comments than before = the send succeeded.
    if (change && !change.firstChange && (change.currentValue?.length ?? 0) > (change.previousValue?.length ?? 0)) {
      this.text = '';
    }
  }

  header(comment: AdhocCommentModel): string {
    return commentHeader(comment, this.timeZone);
  }

  onKeydown(event: KeyboardEvent): void {
    if (event.key === 'Enter' && !event.shiftKey) {
      event.preventDefault();
      this.onSend();
    }
  }

  onSend(): void {
    const text = this.text.trim();
    if (!text || this.sending) {
      return;
    }
    this.send.emit(text);
  }
}
