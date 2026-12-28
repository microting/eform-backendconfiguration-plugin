import {afterEach, describe, expect, it, vi} from 'vitest';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule, TranslateService} from '@ngx-translate/core';
import {Observable, of, throwError} from 'rxjs';
import {ApiBaseService} from 'src/app/common/services';
import {da} from '../../../../i18n/da';
import {detectChanges} from '../../../../testing/detect-changes';
import {ComplianceMiljoetilsynVersionBannerComponent} from './miljoetilsyn-version-banner.component';

const ROOT = 'api/backend-configuration-pn/compliance-module/miljoetilsyn/version';
const shown = {success: true, model: {show: true, version: 2, newTemplateNames: ['Luftrensning', 'Gyllebeholder']}};

describe('ComplianceMiljoetilsynVersionBannerComponent', () => {
  let fixture: ComponentFixture<ComplianceMiljoetilsynVersionBannerComponent>;
  let api: {get: ReturnType<typeof vi.fn>; post: ReturnType<typeof vi.fn>};

  function render(answer: Observable<unknown>): void {
    api = {get: vi.fn(() => answer), post: vi.fn(() => of({success: true}))};
    TestBed.configureTestingModule({
      imports: [ComplianceMiljoetilsynVersionBannerComponent, TranslateModule.forRoot()],
      providers: [{provide: ApiBaseService, useValue: api}],
    });
    const translate = TestBed.inject(TranslateService);
    translate.setTranslation('da', da);
    translate.use('da');
    fixture = TestBed.createComponent(ComplianceMiljoetilsynVersionBannerComponent);
    detectChanges(fixture);
  }

  afterEach(() => fixture?.destroy());

  const el = (selector: string): HTMLElement | null => fixture.nativeElement.querySelector(selector);
  const text = (selector: string) => el(selector)?.textContent?.trim().replace(/\s+/g, ' ') ?? null;

  it('a new version: the title, the text, the new checklists and both buttons, in Danish', () => {
    render(of(shown));

    expect(api.get).toHaveBeenCalledWith(ROOT);
    expect(text('#complianceMiljoetilsynVersionTitle')).toBe('Ny version 2 af Miljøtilsyn');
    expect(text('#complianceMiljoetilsynVersionBanner')).toContain(
      'Microting har opdateret Miljøtilsyns tjeklister. Kør Miljøtilsyn igen for at få ændringerne ud på ejendommene.');
    expect(text('#complianceMiljoetilsynVersionNames')).toBe('Nye tjeklister: Luftrensning, Gyllebeholder');
    expect(text('#complianceMiljoetilsynVersionRunBtn')).toBe('Kør Miljøtilsyn');
    expect(text('#complianceMiljoetilsynVersionDismissBtn')).toBe('Ikke relevant for os');
    expect(el('#complianceMiljoetilsynVersionBanner')!.classList).toContain('alert--info');
  });

  it('hidden by the server, a refusal or a failed request: nothing is shown', () => {
    render(of({success: true, model: {show: false, version: 2, newTemplateNames: []}}));
    expect(el('#complianceMiljoetilsynVersionBanner')).toBeNull();
    fixture.destroy();
    TestBed.resetTestingModule();

    render(of({success: false, message: 'x'}));
    expect(el('#complianceMiljoetilsynVersionBanner')).toBeNull();
    fixture.destroy();
    TestBed.resetTestingModule();

    render(throwError(() => new Error('404')));
    expect(el('#complianceMiljoetilsynVersionBanner')).toBeNull();
  });

  it('Kør Miljøtilsyn emits run and keeps the banner', () => {
    render(of(shown));
    const run = vi.fn();
    fixture.componentInstance.run.subscribe(run);

    el('#complianceMiljoetilsynVersionRunBtn')!.click();
    detectChanges(fixture);

    expect(run).toHaveBeenCalledTimes(1);
    expect(api.post).not.toHaveBeenCalled();
    expect(el('#complianceMiljoetilsynVersionBanner')).not.toBeNull();
  });

  it('Ikke relevant for os posts the dismissal and hides the banner', () => {
    render(of(shown));

    el('#complianceMiljoetilsynVersionDismissBtn')!.click();
    detectChanges(fixture);

    expect(api.post).toHaveBeenCalledWith(`${ROOT}/dismiss`, {});
    expect(el('#complianceMiljoetilsynVersionBanner')).toBeNull();
  });

  it('a failed dismissal keeps the banner and says so', () => {
    render(of(shown));
    api.post.mockReturnValue(of({success: false, message: 'x'}));

    el('#complianceMiljoetilsynVersionDismissBtn')!.click();
    detectChanges(fixture);

    expect(el('#complianceMiljoetilsynVersionBanner')).not.toBeNull();
    expect(text('#complianceMiljoetilsynVersionError')).toBe('Beskeden kunne ikke skjules. Prøv igen.');
    expect((el('#complianceMiljoetilsynVersionDismissBtn') as HTMLButtonElement).disabled).toBe(false);
  });
});
