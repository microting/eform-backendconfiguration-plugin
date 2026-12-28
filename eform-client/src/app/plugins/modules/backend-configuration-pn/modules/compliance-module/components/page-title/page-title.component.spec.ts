import {afterEach, describe, expect, it} from 'vitest';
import {Component} from '@angular/core';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {detectChanges} from '../../../../testing/detect-changes';
import {CompliancePageTitleComponent} from './page-title.component';

@Component({
  imports: [CompliancePageTitleComponent],
  template: '<h1 appCompliancePageTitle icon="verified"><span id="title">Egenkontrol</span></h1>',
})
class HostComponent {}

describe('CompliancePageTitleComponent', () => {
  let fixture: ComponentFixture<HostComponent>;

  afterEach(() => fixture?.destroy());

  it('is an h1 with the page icon before the projected text', () => {
    TestBed.configureTestingModule({imports: [HostComponent]});
    fixture = TestBed.createComponent(HostComponent);
    detectChanges(fixture);
    const h1 = fixture.nativeElement.querySelector('h1') as HTMLElement;
    expect(h1.classList).toContain('compliance-page-title');
    const icon = h1.firstElementChild as HTMLElement;
    expect(icon.tagName.toLowerCase()).toBe('mat-icon');
    expect(icon.textContent!.trim()).toBe('verified');
    expect(icon.getAttribute('aria-hidden')).toBe('true');
    expect(h1.querySelector('#title')!.textContent).toBe('Egenkontrol');
  });
});
