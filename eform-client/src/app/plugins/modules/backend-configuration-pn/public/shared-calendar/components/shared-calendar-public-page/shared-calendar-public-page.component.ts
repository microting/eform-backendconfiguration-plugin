import {Component, DOCUMENT, DestroyRef, OnDestroy, OnInit, inject, signal} from '@angular/core';
import {takeUntilDestroyed} from '@angular/core/rxjs-interop';
import {Meta} from '@angular/platform-browser';
import {TranslatePipe, TranslateService} from '@ngx-translate/core';
import {Subject, finalize, switchMap} from 'rxjs';
import {translates} from '../../../../i18n/translates';
import {SharedCalendarModel, SharedCalendarRange} from '../../shared-calendar.models';
import {SharedCalendarPublicResult, SharedCalendarPublicService} from '../../shared-calendar-public.service';
import {SharedCalendarViewComponent} from '../shared-calendar-view/shared-calendar-view.component';

/**
 * The server's code format (SharedCalendarService.IsWellFormedCode): exactly 43 characters of base64url, no
 * padding. JavaScript's `$` without the `m` flag matches only at the very end, so no newline slips in.
 */
const CODE_FORMAT = /^[A-Za-z0-9_-]{43}$/;

/** The code of a link's fragment ("#<code>"), or null when it is missing or not well-formed. */
export function readShareCode(hash: string): string | null {
  const code = hash.startsWith('#') ? hash.slice(1) : hash;
  return CODE_FORMAT.test(code) ? code : null;
}

/** Why the page shows no calendar or a warning: a dead link, the brake, or any other failure. */
type Failure = 'dead' | 'tooMany' | 'error';

/**
 * /p/kalender#<code>: a property's shared calendar without login. The code is read once from the fragment, which
 * no server sees, and sent only in a header; it is never logged. Without a well-formed code the page sends no
 * request. A 404 at any time replaces the calendar with "Linket virker ikke"; a 429 keeps it and says to wait.
 * /p renders in the host's SimpleLayoutComponent, not the plugin layout, so the page registers the plugin's da and
 * en-US texts itself. It starts in Danish and switches to the link's language with the first answer.
 */
@Component({
  selector: 'app-shared-calendar-public-page',
  imports: [TranslatePipe, SharedCalendarViewComponent],
  templateUrl: './shared-calendar-public-page.component.html',
})
export class SharedCalendarPublicPageComponent implements OnInit, OnDestroy {
  private service = inject(SharedCalendarPublicService);
  private translate = inject(TranslateService);
  private meta = inject(Meta);
  private document = inject(DOCUMENT);
  private destroyRef = inject(DestroyRef);

  readonly today = new Date();
  readonly calendar = signal<SharedCalendarModel | null>(null);
  readonly failure = signal<Failure | null>(null);
  readonly loading = signal(false);

  private tags: HTMLMetaElement[] = [];
  private languageSet = false;
  private ranges = new Subject<SharedCalendarRange>();

  ngOnInit(): void {
    for (const tag of [{name: 'robots', content: 'noindex'}, {name: 'referrer', content: 'no-referrer'}]) {
      const element = this.meta.addTag(tag, true);
      if (element) {
        this.tags.push(element);
      }
    }
    this.translate.setTranslation('da', translates['da'], true);
    this.translate.setTranslation('en-US', translates['en-US'], true);
    this.translate.use('da');

    const code = readShareCode(this.document.location.hash);
    if (code == null) {
      this.failure.set('dead');
      return;
    }
    this.ranges.pipe(
      switchMap(range => {
        this.loading.set(true);
        return this.service.get(code, range.from, range.to).pipe(finalize(() => this.loading.set(false)));
      }),
      takeUntilDestroyed(this.destroyRef),
    ).subscribe(result => this.apply(result));
  }

  ngOnDestroy(): void {
    this.tags.forEach(tag => this.meta.removeTagElement(tag));
    this.tags = [];
  }

  onRangeChange(range: SharedCalendarRange): void {
    // Without a code the view is never shown, so a dead page is the only state that must not ask.
    if (this.failure() !== 'dead') {
      this.ranges.next(range);
    }
  }

  private apply(result: SharedCalendarPublicResult): void {
    if ('calendar' in result) {
      if (!this.languageSet) {
        this.languageSet = true;
        this.translate.use(result.language);
      }
      this.calendar.set(result.calendar);
      this.failure.set(null);
    } else if (result.status === 404) {
      this.calendar.set(null);
      this.failure.set('dead');
    } else {
      this.failure.set(result.status === 429 ? 'tooMany' : 'error');
    }
  }
}
