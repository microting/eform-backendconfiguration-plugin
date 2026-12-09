import {describe, expect, it, vi} from 'vitest';
import {adhocLeaveGuard} from './adhoc-leave.guard';

const run = (component: any) => (adhocLeaveGuard as any)(component, null, null, null);

describe('adhocLeaveGuard', () => {
  it('lets the route go when the panel has nothing unsaved', () => {
    expect(run({canLeave: () => true})).toBe(true);
    expect(run(null)).toBe(true);
  });

  it('waits for the panel answer: Kassér leaves, Annullér stays', async () => {
    let answer: (leave: boolean) => void = () => undefined;
    const component = {canLeave: vi.fn(() => new Promise<boolean>((resolve) => (answer = resolve)))};
    const pending = run(component);
    answer(false);
    await expect(pending).resolves.toBe(false);
  });
});
