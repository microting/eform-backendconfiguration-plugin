import {afterEach, beforeEach, describe, expect, it} from 'vitest';
import {NO_ERRORS_SCHEMA} from '@angular/core';
import {ComponentFixture, TestBed} from '@angular/core/testing';
import {TranslateModule} from '@ngx-translate/core';
import {AdhocCommentModel} from '../../../../models';
import {detectChanges} from '../../../../testing/detect-changes';
import {AdhocPanelCommentsComponent} from './adhoc-panel-comments.component';

const comment = (text: string): AdhocCommentModel => ({
  authorWorkerId: 0, authorName: 'Jane Doe', createdAt: '2026-12-09T13:05:00Z', text,
});

describe('AdhocPanelCommentsComponent', () => {
  let fixture: ComponentFixture<AdhocPanelCommentsComponent>;
  let component: AdhocPanelCommentsComponent;
  let sent: string[];

  function render(comments: AdhocCommentModel[], canComment = true): void {
    fixture = TestBed.createComponent(AdhocPanelCommentsComponent);
    component = fixture.componentInstance;
    fixture.componentRef.setInput('comments', comments);
    fixture.componentRef.setInput('timeZone', 'Europe/Copenhagen');
    fixture.componentRef.setInput('canComment', canComment);
    sent = [];
    component.send.subscribe((t) => sent.push(t));
    detectChanges(fixture);
  }

  const q = (sel: string): HTMLElement | null => fixture.nativeElement.querySelector(sel);
  const key = (k: string, shiftKey = false) => {
    const event = new KeyboardEvent('keydown', {key: k, shiftKey, cancelable: true});
    q('#adhocPanelCommentInput').dispatchEvent(event);
    return event;
  };

  beforeEach(() => {
    TestBed.configureTestingModule({imports: [TranslateModule.forRoot()], schemas: [NO_ERRORS_SCHEMA]});
  });

  afterEach(() => fixture?.destroy());

  it('enter_sendsTrimmedText', () => {
    render([]);
    component.text = '  Husk stigen  ';
    const event = key('Enter');
    expect(sent).toEqual(['Husk stigen']);
    expect(event.defaultPrevented).toBe(true);
  });

  it('shiftEnter_doesNotSend', () => {
    render([]);
    component.text = 'linje 1';
    const event = key('Enter', true);
    expect(sent).toEqual([]);
    expect(event.defaultPrevented).toBe(false);
  });

  it('emptyText_doesNotSend', () => {
    render([]);
    component.text = '   ';
    key('Enter');
    component.onSend();
    expect(sent).toEqual([]);
  });

  it('sending_doesNotSendTwice', () => {
    render([]);
    fixture.componentRef.setInput('sending', true);
    component.text = 'x';
    component.onSend();
    expect(sent).toEqual([]);
  });

  it('header_inC10Format', () => {
    render([comment('Første')]);
    expect(q('.adhoc-comment__head').textContent.trim()).toBe('[Jane Doe; 09.12.2026; kl: 14:05]');
    expect(q('.adhoc-comment__text').textContent).toContain('Første');
  });

  it('canCommentFalse_hidesInput', () => {
    render([comment('x')], false);
    expect(q('#adhocPanelCommentInput')).toBeNull();
    expect(q('#adhocPanelCommentSend')).toBeNull();
    expect(q('.adhoc-comment')).not.toBeNull();
  });

  it('inputClears_whenACommentArrives', () => {
    render([comment('a')]);
    component.text = 'b';
    fixture.componentRef.setInput('comments', [comment('a')]);
    detectChanges(fixture);
    expect(component.text).toBe('b');
    fixture.componentRef.setInput('comments', [comment('a'), comment('b')]);
    detectChanges(fixture);
    expect(component.text).toBe('');
  });
});
