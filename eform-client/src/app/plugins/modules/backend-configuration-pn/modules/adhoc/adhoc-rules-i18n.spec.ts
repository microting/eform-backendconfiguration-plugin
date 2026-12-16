import {describe, expect, it} from 'vitest';
import {da} from '../../i18n/da';
import {enUS} from '../../i18n/enUS';

/** WS-P (Adhoc M6 Regler and the Udførte/Arkiverede period filter): every new text exists in English and Danish. */
const NEW_KEYS = [
  'Rules',
  'adhocRulesIntro',
  'Employees only submit tasks',
  'adhocSubmitOnlyDescription',
  'Applies to',
  'What it means in the app',
  'adhocSubmitOnlyMeaning1',
  'adhocSubmitOnlyMeaning2',
  'adhocSubmitOnlyMeaning3',
  'adhocMoreRulesHint',
  'New Adhoc rule',
  'Could not load the rules.',
  'Group {{id}}',
  'Switch the rule on?',
  'adhocOldClientsWarning',
  'adhocOldClientsWarningOne',
  'Switch on',
  'Period by archive date',
];

/** Texts the new templates reuse; they must stay. */
const REUSED_KEYS = [
  'Period', '30 days', '60 days', '90 days', '6 months period', '12 months period', 'Custom period', 'Active period',
  '{{from}} to {{to}} inclusive of both days', 'All employees', 'Archive task', 'Cancel', 'From', 'To',
];

/** The templates WS-P adds or changes, relative to the plugin module folder (read from disk: specs run under Node). */
const TEMPLATE_DIRS = [
  'modules/adhoc/components/adhoc-rules',
  'modules/adhoc/components/adhoc-rule-enable-modal',
  'modules/adhoc/components/adhoc-period-filter',
  'modules/adhoc/components/adhoc-container',
  'modules/adhoc/components/adhoc-table',
];

async function readTemplates(): Promise<Record<string, string>> {
  // @ts-ignore - Node built-ins: the unit-test builder runs specs in Node, but the app tsconfig has no Node types.
  const fs = await import('node:fs');
  // @ts-ignore
  const path = await import('node:path');
  // @ts-ignore
  const root = path.join(process.cwd(), 'src/app/plugins/modules/backend-configuration-pn');
  const result: Record<string, string> = {};
  for (const dir of TEMPLATE_DIRS) {
    for (const name of fs.readdirSync(path.join(root, dir)).filter((n: string) => n.endsWith('.html'))) {
      result[`${dir}/${name}`] = fs.readFileSync(path.join(root, dir, name), 'utf8');
    }
  }
  return result;
}

describe('Adhoc M6 Regler and period texts (da + en)', () => {
  it('every new key has an English and a Danish text', () => {
    for (const key of [...NEW_KEYS, ...REUSED_KEYS]) {
      expect(enUS[key], `enUS['${key}']`).toBeTruthy();
      expect(da[key], `da['${key}']`).toBeTruthy();
    }
  });

  it('the Danish texts are the mockup wording', () => {
    expect(da['New Adhoc rule']).toBe('Ny regel');
    expect(enUS['New Adhoc rule']).toBe('New rule');
    expect(da['Rules']).toBe('Regler');
    expect(da['Applies to']).toBe('Gælder for');
    expect(da['Employees only submit tasks']).toBe('Medarbejdere sender kun opgaver ind');
    // The pre-existing 'New rule' key belongs to another screen and keeps its text.
    expect(da['New rule']).not.toBe('Ny regel');
  });

  it('the old-app warning names the count in both languages', () => {
    expect(enUS['adhocOldClientsWarning']).toContain('{{count}}');
    expect(da['adhocOldClientsWarning']).toContain('{{count}}');
    expect(da['Group {{id}}']).toBe('Gruppe {{id}}');
    expect(da['Period by archive date']).toBe('Periode efter arkiveringsdato');
  });

  it('no WS-P template uses a key missing from enUS', async () => {
    const files = Object.entries(await readTemplates());
    expect(files.length).toBe(5);
    const missing: string[] = [];
    for (const [file, html] of files) {
      for (const match of html.matchAll(/'((?:[^'\\]|\\.)+)'\s*\|\s*translate/g)) {
        if (!enUS[match[1]]) {
          missing.push(`${file}: ${match[1]}`);
        }
      }
    }
    expect(missing).toEqual([]);
  });
});
