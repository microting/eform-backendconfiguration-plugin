import {describe, expect, it} from 'vitest';
import {ADHOC_M6_KEYS, ADHOC_M6_LOCALES, AdhocM6Locale} from './adhoc-m6-keys';
import {da} from '../../i18n/da';
import {enUS} from '../../i18n/enUS';
import {bgBG} from '../../i18n/bgBG';
import {csCZ} from '../../i18n/csCZ';
import {deDE} from '../../i18n/deDE';
import {elGR} from '../../i18n/elGR';
import {esES} from '../../i18n/esES';
import {etET} from '../../i18n/etET';
import {fiFI} from '../../i18n/fiFI';
import {frFR} from '../../i18n/frFR';
import {hrHR} from '../../i18n/hrHR';
import {huHU} from '../../i18n/huHU';
import {isIS} from '../../i18n/isIS';
import {itIT} from '../../i18n/itIT';
import {ltLT} from '../../i18n/ltLT';
import {lvLV} from '../../i18n/lvLV';
import {nlNL} from '../../i18n/nlNL';
import {noNO} from '../../i18n/noNO';
import {plPL} from '../../i18n/plPL';
import {ptBR} from '../../i18n/ptBR';
import {ptPT} from '../../i18n/ptPT';
import {roRO} from '../../i18n/roRO';
import {skSK} from '../../i18n/skSK';
import {slSL} from '../../i18n/slSL';
import {svSE} from '../../i18n/svSE';
import {ukUA} from '../../i18n/ukUA';

/**
 * WS-Q (#1598): every Adhoc M6 text exists, translated, in each of the 24 other locale files the plugin ships,
 * with the {{tokens}} and the leading/trailing spaces of enUS.
 */
type Dict = Record<string, unknown>;

const LOCALES: Record<AdhocM6Locale, Dict> = {
  bgBG, csCZ, deDE, elGR, esES, etET, fiFI, frFR, hrHR, huHU, isIS, itIT,
  ltLT, lvLV, nlNL, noNO, plPL, ptBR, ptPT, roRO, skSK, slSL, svSE, ukUA,
};

/** Keys whose translation may equal the English text, each with its reason. */
const SAME_AS_EN: Partial<Record<AdhocM6Locale, string[]>> = {
  nlNL: ['1 week'], // Dutch "week" is spelled as in English.
};

const en = enUS as Dict;
const tokens = (value: string): string[] => (value.match(/\{\{.*?\}\}/g) ?? []).sort();

describe('Adhoc M6 key list', () => {
  it('has 109 unique keys, each in enUS and da', () => {
    expect(ADHOC_M6_KEYS.length).toBe(109);
    expect(new Set(ADHOC_M6_KEYS).size).toBe(109);
    expect(ADHOC_M6_KEYS.filter(k => typeof en[k] !== 'string')).toEqual([]);
    expect(ADHOC_M6_KEYS.filter(k => typeof (da as Dict)[k] !== 'string')).toEqual([]);
  });
});

describe.each(ADHOC_M6_LOCALES)('Adhoc M6 texts in %s', (name) => {
  const locale = LOCALES[name];
  const value = (k: string) => locale[k] as string;
  const present = ADHOC_M6_KEYS.filter(k => typeof locale[k] === 'string' && value(k).trim() !== '');

  it('has every key, non-empty', () => {
    expect(ADHOC_M6_KEYS.filter(k => !present.includes(k))).toEqual([]);
  });

  it('keeps the enUS {{tokens}}', () => {
    expect(present.filter(k => tokens(value(k)).join() !== tokens(en[k] as string).join())).toEqual([]);
  });

  it('keeps the enUS leading and trailing spaces', () => {
    const edges = (v: string) => `${/^\s/.test(v)}${/\s$/.test(v)}`;
    expect(present.filter(k => edges(value(k)) !== edges(en[k] as string))).toEqual([]);
  });

  it('is translated, not English', () => {
    const allowed = SAME_AS_EN[name] ?? [];
    expect(present.filter(k => value(k) === en[k] && !allowed.includes(k))).toEqual([]);
  });
});
