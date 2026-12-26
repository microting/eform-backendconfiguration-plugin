import {afterEach, beforeEach, describe, expect, it, vi} from 'vitest';
import type {Mock} from 'vitest';
import {TestBed} from '@angular/core/testing';
import {of, throwError} from 'rxjs';
import {ComplianceWorkersService} from '../../../services/compliance-workers.service';
import {ComplianceWorkerPhotoComponent} from './worker-photo.component';

describe('ComplianceWorkerPhotoComponent', () => {
  const blob = new Blob(['x'], {type: 'image/jpeg'});
  // jsdom has no object URLs; these stand in for the browser's and are put back after each test.
  const original = {create: (URL as any).createObjectURL, revoke: (URL as any).revokeObjectURL};
  let create: Mock;
  let revoke: Mock;
  let photo: Mock;
  let urls: number;

  function photoOf(siteId: number, photoKey: string | null): ComplianceWorkerPhotoComponent {
    const c = TestBed.runInInjectionContext(() => new ComplianceWorkerPhotoComponent());
    c.siteId = siteId;
    c.photoKey = photoKey;
    c.ngOnChanges();
    return c;
  }

  beforeEach(() => {
    urls = 0;
    create = vi.fn(() => `blob:test/${++urls}`);
    revoke = vi.fn();
    (URL as any).createObjectURL = create;
    (URL as any).revokeObjectURL = revoke;
    photo = vi.fn(() => of(blob));
    TestBed.configureTestingModule({providers: [{provide: ComplianceWorkersService, useValue: {photo}}]});
  });

  afterEach(() => {
    (URL as any).createObjectURL = original.create;
    (URL as any).revokeObjectURL = original.revoke;
    TestBed.resetTestingModule();
  });

  it('fetches nothing without a photo, so the initials stay', () => {
    const c = photoOf(42, null);
    expect(photo).not.toHaveBeenCalled();
    expect(c.url).toBeNull();
  });

  it('shows the photo through an object URL and revokes it on destroy', () => {
    const c = photoOf(42, 'worker-photo-42-a.jpg');
    expect(photo).toHaveBeenCalledWith(42);
    expect(c.url).toBe('blob:test/1');
    c.ngOnDestroy();
    expect(revoke).toHaveBeenCalledWith('blob:test/1');
    expect(c.url).toBeNull();
  });

  it('fetches each photo key once, and again after a new upload', () => {
    photoOf(42, 'worker-photo-42-a.jpg');
    photoOf(42, 'worker-photo-42-a.jpg');
    expect(photo).toHaveBeenCalledTimes(1);
    const c = photoOf(42, 'worker-photo-42-b.jpg');
    expect(photo).toHaveBeenCalledTimes(2);
    expect(c.url).not.toBeNull();
  });

  it('keeps the initials when the photo cannot be fetched', () => {
    photo.mockReturnValue(throwError(() => new Error('down')));
    const c = photoOf(43, 'worker-photo-43-a.jpg');
    expect(c.url).toBeNull();
  });

  it('drops a photo that is removed', () => {
    const c = photoOf(44, 'worker-photo-44-a.jpg');
    c.photoKey = null;
    c.ngOnChanges();
    expect(revoke).toHaveBeenCalledWith('blob:test/1');
    expect(c.url).toBeNull();
  });
});
