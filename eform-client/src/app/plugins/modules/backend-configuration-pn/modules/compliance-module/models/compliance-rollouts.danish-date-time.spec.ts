import {describe, expect, it} from 'vitest';
import {danishDateTime} from './compliance-rollouts.models';

const pad = (n: number) => String(n).padStart(2, '0');
/** The text for a Date, built with the local getters (the function writes browser time). */
const expected = (d: Date, month: string) =>
  `${d.getDate()}. ${month} ${d.getFullYear()} kl. ${pad(d.getHours())}.${pad(d.getMinutes())}`;

describe('danishDateTime', () => {
  it('writes a Date and the zone-less string of the same instant alike (the string is UTC)', () => {
    const date = new Date(Date.UTC(2026, 11, 30, 17, 40));
    expect(danishDateTime(date)).toBe(expected(date, 'dec.'));
    expect(danishDateTime('2026-12-30T17:40:00')).toBe(danishDateTime(date));
    expect(danishDateTime('2026-12-30T17:40:00Z')).toBe(danishDateTime(date));
    expect(danishDateTime('2026-12-30T18:40:00+01:00')).toBe(danishDateTime(date));
  });

  it('writes May as "maj" without a period', () => {
    const date = new Date(Date.UTC(2026, 4, 15, 12, 0));
    expect(danishDateTime(date)).toBe(expected(date, 'maj'));
  });

  it('does not pad the day and pads the minutes', () => {
    const date = new Date(Date.UTC(2026, 0, 6, 9, 5));
    const text = danishDateTime(date);
    expect(text).toBe(expected(date, 'jan.'));
    expect(text).toMatch(/^\d{1,2}\. jan\. 2026 kl. \d{2}\.\d{2}$/);
    expect(text.startsWith('0')).toBe(false);
  });

  it('gives an empty text for nothing and for what cannot be read', () => {
    expect(danishDateTime(null)).toBe('');
    expect(danishDateTime(undefined)).toBe('');
    expect(danishDateTime('')).toBe('');
    expect(danishDateTime('not a date')).toBe('');
    expect(danishDateTime(new Date(NaN))).toBe('');
  });
});
