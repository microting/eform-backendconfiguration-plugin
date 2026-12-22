import {describe, it, expect} from 'vitest';
import {da} from '../../i18n/da';
import {deDE} from '../../i18n/deDE';
import {enUS} from '../../i18n/enUS';
import {ukUA} from '../../i18n/ukUA';

const NOTICE = 'Tail biting: The area is also used in {{modules}}. Rename or delete it under Compliance (ny) › Områder.';

describe('Halebid shared-area texts', () => {
  it('has the shared-area notice in da, enUS, deDE and ukUA with the {{modules}} placeholder', () => {
    const locales: Record<string, Record<string, unknown>> = {da, enUS, deDE, ukUA};
    for (const [name, locale] of Object.entries(locales)) {
      const text = locale[NOTICE];
      expect(typeof text, name).toBe('string');
      expect((text as string).match(/{{\w+}}/g), name).toEqual(['{{modules}}']);
    }
    expect(da[NOTICE as keyof typeof da]).toBe('Området bruges også i {{modules}}. Omdøb eller slet det under Compliance (ny) › Områder.');
  });
});
