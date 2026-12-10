import {beforeAll, describe, expect, it} from 'vitest';
import {ADHOC_M6_KEYS, ADHOC_M6_LOCALES, AdhocM6Locale} from './adhoc-m6-keys';
import {da} from '../../i18n/da';
import {enUS} from '../../i18n/enUS';

/**
 * WS-Q (#1598): every Adhoc M6 text exists, translated, in each of the 24 other locale files the plugin ships,
 * with the {{tokens}} and the leading/trailing spaces of enUS. The locale files are loaded from ADHOC_M6_LOCALES.
 */
type Dict = Record<string, unknown>;

/** Keys whose translation may equal the English text, each with its reason. */
const SAME_AS_EN: Partial<Record<AdhocM6Locale, string[]>> = {
  nlNL: ['1 week'], // Dutch "week" is spelled as in English.
};

const en = enUS as Dict;
const tokens = (value: string): string[] => (value.match(/\{\{.*?\}\}/g) ?? []).sort();
const edges = (value: string): [boolean, boolean] => [/^\s/.test(value), /\s$/.test(value)];

describe('Adhoc M6 key list', () => {
  it('has unique keys, each in enUS and da', () => {
    expect(new Set(ADHOC_M6_KEYS).size).toBe(ADHOC_M6_KEYS.length);
    expect(ADHOC_M6_KEYS.filter(k => typeof en[k] !== 'string')).toEqual([]);
    expect(ADHOC_M6_KEYS.filter(k => typeof (da as Dict)[k] !== 'string')).toEqual([]);
  });
});

describe.each(ADHOC_M6_LOCALES)('Adhoc M6 texts in %s', (name) => {
  let value: (k: string) => string;
  let present: string[];

  beforeAll(async () => {
    const locale = (await import(`../../i18n/${name}.ts`))[name] as Dict;
    value = (k) => locale[k] as string;
    present = ADHOC_M6_KEYS.filter(k => typeof locale[k] === 'string' && value(k).trim() !== '');
  });

  it('has every key, non-empty', () => {
    expect(ADHOC_M6_KEYS.filter(k => !present.includes(k))).toEqual([]);
  });

  it('keeps the enUS {{tokens}}', () => {
    expect(present.filter(k => tokens(value(k)).join() !== tokens(en[k] as string).join())).toEqual([]);
  });

  it('keeps the enUS leading and trailing spaces', () => {
    expect(present.map(k => [k, edges(value(k))])).toEqual(present.map(k => [k, edges(en[k] as string)]));
  });

  it('is translated, not English', () => {
    const allowed = SAME_AS_EN[name] ?? [];
    expect(present.filter(k => value(k) === en[k] && !allowed.includes(k))).toEqual([]);
  });
});
